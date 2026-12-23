using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Mobiclip FastAudio, the LPC/pulse audio of DS MODS and 3DS MOFLEX files.</summary>
/// <remarks>
/// Converted from FFmpeg <c>libavcodec/fastaudio.c</c> (LGPL-2.1-or-later); see
/// <c>THIRD-PARTY-NOTICE.FastAudio.txt</c>. A block is 40 bytes per channel (ten little-endian
/// 32-bit words) and decodes to 256 samples; channels follow each other inside a block. The
/// lattice filter and de-emphasis state live on from block to block, so packets must be fed in
/// order. Arithmetic is single precision in FFmpeg's operation order, so the float samples are
/// FFmpeg's bit for bit. Format-specific because the video registry has no generic audio contract.
/// </remarks>
public sealed class FastAudioDecoder {

  /// <summary>Coded bytes of one channel's block.</summary>
  public const int BlockBytes = 40;

  /// <summary>Samples one block decodes to, per channel.</summary>
  public const int SamplesPerBlock = 256;

  private static ReadOnlySpan<byte> _Bits => [6, 6, 5, 5, 4, 0, 3, 3];

  private static readonly float[][] _Tables = _BuildTables();
  private readonly float[][] _filter;
  private readonly float[] _last;

  /// <summary>Creates a decoder for one stream; multi-language MODS files carry several stereo tracks side by side.</summary>
  public FastAudioDecoder(int channels) {
    if (channels is < 1 or > 32)
      throw new NotSupportedException($"FastAudio carries 1 to 32 channels, not {channels}.");
    this.Channels = channels;
    this._filter = new float[channels][];
    for (var c = 0; c < channels; ++c)
      this._filter[c] = new float[8];
    this._last = new float[channels];
  }

  /// <summary>Channels per block.</summary>
  public int Channels { get; }

  /// <summary>Whether the stream is FastAudio.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Audio
      && (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("FAST"))
        || string.Equals(stream.CodecId, "fastaudio", StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>Decodes whole blocks to planar float samples in [-1, 1).</summary>
  /// <exception cref="InvalidDataException">The packet does not hold one whole block.</exception>
  public float[][] Decode(ReadOnlySpan<byte> packet) {
    var blocks = packet.Length / (BlockBytes * this.Channels);
    if (blocks <= 0)
      throw new InvalidDataException("FastAudio packet holds no complete block.");

    var output = new float[this.Channels][];
    for (var c = 0; c < this.Channels; ++c)
      output[c] = new float[blocks * SamplesPerBlock];

    Span<uint> words = stackalloc uint[10];
    Span<float> result = stackalloc float[SamplesPerBlock];
    Span<float> m = stackalloc float[8];
    Span<int> indices = stackalloc int[4];
    Span<int> pads = stackalloc int[4];
    var at = 0;
    for (var block = 0; block < blocks; ++block)
      for (var channel = 0; channel < this.Channels; ++channel) {
        for (var i = 0; i < 10; ++i, at += 4)
          words[i] = BinaryPrimitives.ReadUInt32LittleEndian(packet[at..]);

        var pos = 0;
        result.Clear();
        for (var i = 0; i < 8; ++i)
          m[7 - i] = _Tables[i][_Read(_Bits[i], ref pos, words)];
        for (var i = 0; i < 4; ++i)
          indices[3 - i] = _Read(6, ref pos, words);
        for (var i = 0; i < 4; ++i)
          pads[3 - i] = _Read(2, ref pos, words);

        var index5 = 0;
        for (var i = 0; i < 4; ++i) {
          var value = BitConverter.Int32BitsToSingle((indices[i] + 1) << 20) * _TwoPow116;
          for (int j = 0, tmp = 0; j < 21; ++j) {
            var v = j == 20 ? tmp / 2 : _Read(3, ref pos, words);
            result[i * 64 + pads[i] + j * 3] = value * (2 * v - 7);
            if (j % 10 == 9)
              tmp = 4 * tmp + _Read(2, ref pos, words);
            if (j == 20)
              index5 = Math.Min(2 * index5 + tmp % 2, 63);
          }

          m[2] = _Tables[5][index5];
        }

        var f = this._filter[channel];
        var last = this._last[channel];
        for (var i = 0; i < SamplesPerBlock; ++i) {
          var x = result[i];
          for (var j = 0; j < 8; ++j) {
            x -= m[j] * f[j];
            f[j] += m[j] * x;
          }

          f.AsSpan(1, 7).CopyTo(f);
          f[7] = x;
          last = x + last * 0.86f;
          result[i] = last * 2f;
        }

        this._last[channel] = last;
        result.CopyTo(output[channel].AsSpan(block * SamplesPerBlock));
      }

    return output;
  }

  /// <summary>FFmpeg's float to 16-bit conversion: round half to even, saturate; out-of-range for <c>lrintf</c> reads as the minimum.</summary>
  public static short ToPcm16(float sample) {
    var scaled = sample * 32768f;
    if (!float.IsFinite(scaled) || Math.Abs(scaled) >= 9.223372E18f)
      return short.MinValue;
    return (short)Math.Clamp((long)MathF.Round(scaled, MidpointRounding.ToEven), short.MinValue, short.MaxValue);
  }

  private static readonly float _TwoPow116 = BitConverter.Int32BitsToSingle((127 + 116) << 23);

  // Fields that would straddle two words lose their high part, exactly as FFmpeg's reader does.
  private static int _Read(int bits, ref int pos, ReadOnlySpan<uint> words) {
    pos += bits;
    var r = (int)(words[(pos - 1) / 32] >> ((-pos) & 31));
    return r & ((1 << bits) - 1);
  }

  private static float[][] _BuildTables() {
    // Rows are 64 wide; entries never initialised stay zero and are reachable (FFmpeg reads them too).
    var t = new float[8][];
    for (var i = 0; i < 8; ++i)
      t[i] = new float[64];
    for (var i = 0; i < 8; ++i)
      t[0][i] = (i - 159.5f) / 160f;
    for (var i = 0; i < 11; ++i)
      t[0][i + 8] = (i - 37.5f) / 40f;
    for (var i = 0; i < 27; ++i)
      t[0][i + 8 + 11] = (i - 13f) / 20f;
    for (var i = 0; i < 11; ++i)
      t[0][i + 8 + 11 + 27] = (i + 27.5f) / 40f;
    for (var i = 0; i < 7; ++i)
      t[0][i + 8 + 11 + 27 + 11] = (i + 152.5f) / 160f;
    t[0].CopyTo(t[1], 0);
    for (var i = 0; i < 7; ++i)
      t[2][i] = (i - 33.5f) / 40f;
    for (var i = 0; i < 25; ++i)
      t[2][i + 7] = (i - 13f) / 20f;
    for (var i = 0; i < 32; ++i)
      t[3][i] = -t[2][31 - i];
    for (var i = 0; i < 16; ++i)
      t[4][i] = i * 0.22f / 3f - 0.6f;
    for (var i = 0; i < 16; ++i)
      t[5][i] = i * 0.20f / 3f - 0.3f;
    for (var i = 0; i < 8; ++i)
      t[6][i] = i * 0.36f / 3f - 0.4f;
    for (var i = 0; i < 8; ++i)
      t[7][i] = i * 0.34f / 3f - 0.2f;
    return t;
  }
}
