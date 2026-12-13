using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>VideoXL's shared seven-bit predictor domain and word layout.</summary>
internal static class VideoXLBitstream {

  internal static ReadOnlySpan<byte> Deltas => [
    0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 15, 20, 25, 34, 46,
    64, 82, 94, 103, 108, 113, 116, 119, 120, 121, 122, 123, 124, 125, 126, 127,
  ];

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("VIXL");
  internal static readonly CodecTag PinnacleTag = CodecTag.FromCharacters("PIXL");

  internal static int ValidateGeometry(MediaStreamInfo stream) {
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException($"VideoXL requires positive dimensions, not {stream.Width}x{stream.Height}.");
    if (stream.Width % 4 != 0)
      throw new NotSupportedException($"VideoXL requires a width divisible by four; received {stream.Width}.");
    var pixels = (long)stream.Width * stream.Height;
    if (pixels > Array.MaxLength / 3 * 2)
      throw new InvalidDataException("VideoXL picture is too large for a planar frame.");
    return (int)pixels;
  }

  internal static uint SwapWords(uint word) => (word << 16) | (word >> 16);

  internal static int Reconstruct(int index, int previous, bool seed)
    => seed ? index << 2 : (previous + Deltas[index]) & 127;
}
