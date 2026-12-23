using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the IMA ADPCM audio of Nintendo DS(i) MODS files (FFmpeg-family name <c>adpcm_ima_nds</c>).</summary>
/// <remarks>
/// Converted from mobipeg <c>libavcodec/adpcm.c</c> (<c>ADPCM_IMA_NDS</c>, LGPL-2.1-or-later); see
/// <c>THIRD-PARTY-NOTICE.ModsAudio.txt</c>. A packet holds whole 256-sample blocks, 128 bytes per
/// channel, channels following each other inside a block, low nibble first. A packet whose size is
/// not a whole number of blocks starts with a four-byte key-frame word and, before each channel's
/// first block, a u16 step index and s16 predictor that re-prime that channel. The difference is the
/// reference IMA shift-and-add form, not FFmpeg's multiplying one. State carries across packets.
/// </remarks>
public sealed class ModsImaAdpcmDecoder {

  /// <summary>Coded bytes of one channel's block.</summary>
  public const int BlockBytes = 128;

  /// <summary>Samples one block decodes to, per channel.</summary>
  public const int SamplesPerBlock = 256;

  private static ReadOnlySpan<short> _Steps => [
    7, 8, 9, 10, 11, 12, 13, 14, 16, 17,
    19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
    50, 55, 60, 66, 73, 80, 88, 97, 107, 118,
    130, 143, 157, 173, 190, 209, 230, 253, 279, 307,
    337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
    876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066,
    2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358,
    5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
    15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
  ];

  private static ReadOnlySpan<sbyte> _IndexSteps => [-1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8];

  private readonly int[] _predictor;
  private readonly int[] _stepIndex;

  /// <summary>Creates a decoder for one or two channels, both starting from zero.</summary>
  public ModsImaAdpcmDecoder(int channels) {
    if (channels is < 1 or > 2)
      throw new NotSupportedException($"MODS IMA ADPCM carries one or two channels, not {channels}.");
    this.Channels = channels;
    this._predictor = new int[channels];
    this._stepIndex = new int[channels];
  }

  /// <summary>Channels per block.</summary>
  public int Channels { get; }

  /// <summary>Whether the stream is MODS IMA ADPCM.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Audio
      && (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("INDS"))
        || string.Equals(stream.CodecId, "adpcm_ima_nds", StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>Samples per channel a packet of this size decodes to.</summary>
  public int SampleCount(int packetBytes) {
    var header = packetBytes % (BlockBytes * this.Channels) == 0 ? 0 : 4 + 4 * this.Channels;
    return Math.Max(0, (packetBytes - header) * 2 / this.Channels) / SamplesPerBlock * SamplesPerBlock;
  }

  /// <summary>Decodes one packet to planar 16-bit samples.</summary>
  /// <exception cref="InvalidDataException">A re-prime header names a step index above 88, or no block is complete.</exception>
  public short[][] Decode(ReadOnlySpan<byte> packet) {
    var count = this.SampleCount(packet.Length);
    if (count == 0)
      throw new InvalidDataException("MODS IMA ADPCM packet holds no complete block.");
    var hasHeader = packet.Length % (BlockBytes * this.Channels) != 0;
    var output = new short[this.Channels][];
    for (var c = 0; c < this.Channels; ++c)
      output[c] = new short[count];

    var at = hasHeader ? 4 : 0;
    for (var block = 0; block < count / SamplesPerBlock; ++block)
      for (var channel = 0; channel < this.Channels; ++channel) {
        if (hasHeader && block == 0) {
          var step = BinaryPrimitives.ReadUInt16LittleEndian(packet[at..]);
          if (step > 88)
            throw new InvalidDataException($"MODS IMA ADPCM re-prime step index {step} exceeds 88.");
          this._stepIndex[channel] = step;
          this._predictor[channel] = BinaryPrimitives.ReadInt16LittleEndian(packet[(at + 2)..]);
          at += 4;
        }

        var samples = output[channel].AsSpan(block * SamplesPerBlock, SamplesPerBlock);
        for (var n = 0; n < SamplesPerBlock; n += 2) {
          var value = packet[at++];
          samples[n] = this._Expand(channel, value & 0x0F);
          samples[n + 1] = this._Expand(channel, value >> 4);
        }
      }

    return output;
  }

  private short _Expand(int channel, int nibble) {
    int step = _Steps[this._stepIndex[channel]];
    var difference = step >> 3;
    if ((nibble & 4) != 0)
      difference += step;
    if ((nibble & 2) != 0)
      difference += step >> 1;
    if ((nibble & 1) != 0)
      difference += step >> 2;
    if ((nibble & 8) != 0)
      difference = -difference;
    this._predictor[channel] = Math.Clamp(this._predictor[channel] + difference, short.MinValue, short.MaxValue);
    this._stepIndex[channel] = Math.Clamp(this._stepIndex[channel] + _IndexSteps[nibble], 0, 88);
    return (short)this._predictor[channel];
  }
}
