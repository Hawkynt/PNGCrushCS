using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>Reconstructs the signed 16-bit samples of a complete Kalisto CRH audio block.</summary>
/// <remarks>The result is interleaved by channel. Each delta byte carries its scale in its low bit:
/// odd steps by sixteen, even by 512, times the byte shifted right by one. Sums wrap at sixteen
/// bits, as na_game_tool reconstructs them; the original Dark Earth clips rely on that.</remarks>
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
      var step = (delta >> 1) * ((delta & 1) == 1 ? 16 : 512);
      samples[i] = unchecked((short)(samples[i - channels] + step));
    }
    return samples;
  }
}
