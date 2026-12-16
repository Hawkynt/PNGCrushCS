using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>Reconstructs the signed 16-bit samples of a complete Kalisto CRH audio block.</summary>
/// <remarks>The result is interleaved by channel. The published layout does not define
/// overflow behavior; an out-of-range reconstructed sample is refused.</remarks>
public static class CrhAudioDecoder {

  public static short[] Decode(ReadOnlySpan<byte> block, int channels) {
    if (channels is not (1 or 2))
      throw new ArgumentOutOfRangeException(nameof(channels));

    var seedBytes = channels * 2;
    if (block.Length < seedBytes || (block.Length - seedBytes) % channels != 0)
      throw new InvalidDataException("CRH audio block does not contain complete channel samples.");

    var samples = new short[block.Length - channels];
    for (var c = 0; c < channels; ++c)
      samples[c] = BinaryPrimitives.ReadInt16LittleEndian(block[(c * 2)..]);

    for (var i = channels; i < samples.Length; ++i) {
      var delta = unchecked((sbyte)block[i + channels]);
      var value = samples[i - channels] + delta * ((delta & 1) == 0 ? 16 : 512);
      if (value is < short.MinValue or > short.MaxValue)
        throw new InvalidDataException("CRH audio sample exceeds the documented signed 16-bit range.");
      samples[i] = (short)value;
    }
    return samples;
  }
}
