using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes SX, the codebook LPC/pulse audio of retail DS MODS files (ActImagine VX audio).</summary>
/// <remarks>
/// Converted from mobipeg <c>libavcodec/vx_audio.c</c> (LGPL-2.1-or-later, MODS framing: no video bits
/// in front); see <c>THIRD-PARTY-NOTICE.ModsAudio.txt</c>. Each channel has its own 3124-byte codec
/// information block (three 64x8 signed LPC codebooks, eight scale modifiers, eight LPC base values
/// and an initial scale). A packet is a u32 count of 128-sample frames followed by a bit stream of
/// 16-bit little-endian words read most significant bit first; frames alternate between the
/// channels. Filter, scale and the two previous frames' pulses carry across packets.
/// </remarks>
public sealed class SxAudioDecoder {

  /// <summary>Bytes of one channel's codec information block.</summary>
  public const int CodebookBytes = 3124;

  /// <summary>Samples per channel in one frame.</summary>
  public const int SamplesPerFrame = 128;

  private static ReadOnlySpan<byte> _PulseDataWords => [8, 5, 4, 3];
  private static ReadOnlySpan<byte> _PulseDistance => [3, 3, 4, 5];

  private readonly ChannelState[] _channels;

  /// <summary>Creates a decoder from one codec information block per channel, laid out back to back.</summary>
  public SxAudioDecoder(int channels, ReadOnlySpan<byte> codebooks) {
    if (channels is < 1 or > 2)
      throw new NotSupportedException($"SX carries one or two channels, not {channels}.");
    if (codebooks.Length < channels * CodebookBytes)
      throw new InvalidDataException($"SX needs {channels * CodebookBytes} codebook bytes, not {codebooks.Length}.");
    this._channels = new ChannelState[channels];
    for (var c = 0; c < channels; ++c)
      this._channels[c] = new(codebooks.Slice(c * CodebookBytes, CodebookBytes));
  }

  /// <summary>Channels the frames alternate between.</summary>
  public int Channels => this._channels.Length;

  /// <summary>Whether the stream is SX audio.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Audio
      && (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("VXAU"))
        || string.Equals(stream.CodecId, "vx_audio", StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>Decodes one packet to interleaved 16-bit samples; a packet announcing no frames yields none.</summary>
  public short[] Decode(ReadOnlySpan<byte> packet) {
    if (packet.Length < 4)
      throw new InvalidDataException("SX packet has no frame count.");
    var frames = BinaryPrimitives.ReadUInt32LittleEndian(packet);
    if (frames == 0)
      return [];
    if (frames > (uint)(packet.Length - 4) / 4)
      throw new InvalidDataException("SX packet announces more frames than it has bits for.");
    if (frames % this.Channels != 0)
      throw new InvalidDataException("SX packet does not hold the same number of frames for every channel.");

    var bits = new BitReader(packet[4..]);
    var output = new short[frames / this.Channels * SamplesPerFrame * this.Channels];
    for (var i = 0; i < frames; ++i) {
      var channel = (int)(i % this.Channels);
      var block = (int)(i / this.Channels);
      this._channels[channel].DecodeFrame(bits, output.AsSpan(block * SamplesPerFrame * this.Channels + channel), this.Channels);
    }

    return output;
  }

  private sealed class ChannelState {
    private readonly short[][][] _codebooks = new short[3][][];
    private readonly ushort[] _scaleModifiers = new ushort[8];
    private readonly int[] _lpcBase = new int[8];
    private readonly int _scaleInitial;

    private bool _havePrevious;
    private bool _havePrevious2;
    private int[] _pulsesPrevious = new int[SamplesPerFrame];
    private int[] _pulsesPrevious2 = new int[SamplesPerFrame];
    private readonly int[] _samplesPrevious = new int[8];
    private int _scalePrevious;
    private readonly int[] _lpcFilterPrevious = new int[8];
    private readonly int[] _influencePrevious = new int[8];

    public ChannelState(ReadOnlySpan<byte> block) {
      var at = 0;
      for (var i = 0; i < 3; ++i) {
        this._codebooks[i] = new short[64][];
        for (var j = 0; j < 64; ++j) {
          this._codebooks[i][j] = new short[8];
          for (var k = 0; k < 8; ++k, at += 2)
            this._codebooks[i][j][k] = BinaryPrimitives.ReadInt16LittleEndian(block[at..]);
        }
      }

      for (var i = 0; i < 8; ++i, at += 2)
        this._scaleModifiers[i] = BinaryPrimitives.ReadUInt16LittleEndian(block[at..]);
      for (var i = 0; i < 8; ++i, at += 4)
        this._lpcBase[i] = BinaryPrimitives.ReadInt32LittleEndian(block[at..]);
      // Stored unsigned, used as an int (FFmpeg's cast).
      this._scaleInitial = (int)BinaryPrimitives.ReadUInt32LittleEndian(block[at..]);
    }

    public void DecodeFrame(BitReader bits, Span<short> output, int stride) {
      if (bits.Left < 32)
        throw new InvalidDataException("SX frame header is truncated.");
      var word1 = bits.Read(16);
      var word2 = bits.Read(16);
      var previousOffset = (word1 >> 9) & 0x7F;
      var scaleModifier = (word1 >> 6) & 0x7;
      var pulseStart = (word2 >> 14) & 0x3;
      var packing = (word2 >> 12) & 0x3;
      Span<int> lpcIndex = [word1 & 0x3F, (word2 >> 6) & 0x3F, word2 & 0x3F];

      var dataWords = _PulseDataWords[packing];
      if (bits.Left < 16 * dataWords)
        throw new InvalidDataException("SX pulse data is truncated.");
      Span<int> pulseData = stackalloc int[8];
      for (var i = 0; i < dataWords; ++i)
        pulseData[i] = bits.Read(16);
      Span<int> pulseValues = stackalloc int[42];
      var pulseCount = _UnpackPulses(packing, pulseData, pulseValues);

      if (previousOffset != 0x7F && !this._havePrevious)
        throw new InvalidDataException("SX frame continues a frame that was never decoded.");

      var scale = this._havePrevious ? this._scalePrevious : this._scaleInitial;
      if (previousOffset == 0x7F)
        scale = this._scaleInitial;
      scale = (int)Math.Clamp(((long)scale * this._scaleModifiers[scaleModifier]) >> 13, -(int.MaxValue / 16), int.MaxValue / 16);

      Span<int> lpcFilter = stackalloc int[8];
      (previousOffset == 0x7F ? this._lpcBase : this._lpcFilterPrevious).CopyTo(lpcFilter);
      for (var k = 0; k < 8; ++k) {
        long v = lpcFilter[k];
        for (var i = 0; i < 3; ++i)
          v += this._codebooks[i][lpcIndex[i]][k];
        if (v is < int.MinValue or > int.MaxValue)
          throw new InvalidDataException("SX LPC filter leaves 32-bit range.");
        lpcFilter[k] = (int)v;
      }

      var distance = _PulseDistance[packing];
      var pulses = new int[SamplesPerFrame];
      if (previousOffset < 0x7E) {
        Span<int> concat = stackalloc int[SamplesPerFrame * 2];
        for (var i = 0; i < SamplesPerFrame; ++i) {
          concat[i] = this._havePrevious2 ? this._pulsesPrevious2[i] : 0;
          concat[SamplesPerFrame + i] = this._havePrevious ? this._pulsesPrevious[i] : 0;
        }

        for (var i = 0; i < SamplesPerFrame; ++i) {
          var volume = Math.Min(Math.Min(8, i + 1), SamplesPerFrame - i);
          pulses[i] = (concat[i + 0x7F - previousOffset] * volume) >> 4;
        }
      }

      for (var i = 0; i < SamplesPerFrame; ++i) {
        var diff = i - pulseStart;
        if (diff >= 0 && diff % distance == 0 && diff / distance < pulseCount)
          pulses[i] += pulseValues[diff / distance] * scale;
      }

      // Reflection coefficients to direct-form predictor, then halved and negated.
      Span<int> psi = stackalloc int[8];
      Span<int> old = stackalloc int[8];
      for (var i = 0; i < 8; ++i) {
        var coefficient = lpcFilter[i];
        psi[..i].CopyTo(old);
        for (var j = 0; j < i; ++j) {
          var v = old[j] + (((long)old[i - j - 1] * coefficient) >> 15);
          if (v is < int.MinValue or > int.MaxValue)
            throw new InvalidDataException("SX predictor leaves 32-bit range.");
          psi[j] = (int)v;
        }

        psi[i] = coefficient;
      }

      var influence = new int[8];
      for (var i = 0; i < 8; ++i)
        influence[i] = -(psi[i] >> 1);

      var quarters = new int[4][];
      if (previousOffset != 0x7F) {
        quarters[3] = influence;
        quarters[1] = new int[8];
        quarters[0] = new int[8];
        quarters[2] = new int[8];
        for (var j = 0; j < 8; ++j)
          quarters[1][j] = (this._influencePrevious[j] + quarters[3][j]) >> 1;
        for (var j = 0; j < 8; ++j)
          quarters[0][j] = (this._influencePrevious[j] + quarters[1][j]) >> 1;
        for (var j = 0; j < 8; ++j)
          quarters[2][j] = (quarters[1][j] + quarters[3][j]) >> 1;
      } else
        quarters[0] = quarters[1] = quarters[2] = quarters[3] = influence;

      var samples = new int[SamplesPerFrame];
      for (var i = 0; i < SamplesPerFrame; ++i) {
        var weights = quarters[i * 4 / SamplesPerFrame];
        var sample = (long)pulses[i] * 0x4000;
        for (var j = 0; j < 8; ++j) {
          var si = i - 1 - j;
          sample += (long)(si < 0 ? this._samplesPrevious[8 + si] : samples[si]) * weights[j];
        }

        sample >>= 14;
        if (sample is < int.MinValue or > int.MaxValue)
          throw new InvalidDataException("SX sample leaves 32-bit range.");
        samples[i] = (int)sample;
      }

      for (var i = 0; i < SamplesPerFrame; ++i)
        output[i * stride] = (short)Math.Clamp(samples[i], short.MinValue, short.MaxValue);

      (this._pulsesPrevious2, this._pulsesPrevious) = (this._pulsesPrevious, pulses);
      this._havePrevious2 = this._havePrevious;
      samples.AsSpan(SamplesPerFrame - 8).CopyTo(this._samplesPrevious);
      this._scalePrevious = scale;
      lpcFilter.CopyTo(this._lpcFilterPrevious);
      influence.CopyTo(this._influencePrevious, 0);
      this._havePrevious = true;
    }

    private static int _UnpackPulses(int mode, ReadOnlySpan<int> data, Span<int> output) {
      var n = 0;
      if (mode == 0) {
        for (var i = 0; i < 8; ++i)
          for (var j = 16 - 3; j >= 0; j -= 3)
            output[n++] = (data[i] >> j) & 0x7;
        output[n++] = ((data[0] & 1) << 2) | ((data[1] & 1) << 1) | (data[2] & 1);
        output[n++] = ((data[3] & 1) << 2) | ((data[4] & 1) << 1) | (data[5] & 1);
        for (var i = 0; i < n; ++i)
          output[i] = output[i] * 2 - 7;
      } else {
        for (var i = 0; i < _PulseDataWords[mode]; ++i)
          for (var j = 16 - 2; j >= 0; j -= 2)
            output[n++] = (data[i] >> j) & 0x3;
        for (var i = 0; i < n; ++i)
          output[i] = output[i] * 2 - 3;
      }

      return n;
    }
  }

  /// <summary>16-bit little-endian words, most significant bit first.</summary>
  private sealed class BitReader(ReadOnlySpan<byte> data) {
    private readonly byte[] _swapped = _Swap(data);
    private long _position;

    public long Left => this._swapped.Length * 8L - this._position;

    private static byte[] _Swap(ReadOnlySpan<byte> data) {
      var swapped = new byte[(data.Length + 1) & ~1];
      for (var i = 0; i < data.Length; ++i)
        swapped[i ^ 1] = data[i];
      return swapped;
    }

    public int Read(int count) {
      var value = 0;
      for (var i = 0; i < count; ++i, ++this._position) {
        var bit = this._position >> 3 < this._swapped.Length ? (this._swapped[this._position >> 3] >> (7 - (int)(this._position & 7))) & 1 : 0;
        value = (value << 1) | bit;
      }

      return value;
    }
  }
}
