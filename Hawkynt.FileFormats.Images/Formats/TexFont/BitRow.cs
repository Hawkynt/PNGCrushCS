using System;
using System.Numerics;

namespace FileFormat.TexFont;

/// <summary>Runs of equal pixels in a row of bits, leftmost pixel in the top bit.</summary>
internal static class BitRow {

  /// <summary>Where the run of lit or dark pixels that holds at <paramref name="x"/> ends, at most at <paramref name="width"/>.</summary>
  public static int NextChange(ReadOnlySpan<byte> row, int x, int width, bool lit) {
    while (x < width) {
      // The pixels from x on that differ from the run, in the top bits.
      var others = (byte)((lit ? ~row[x >> 3] : row[x >> 3]) << (x & 7));
      if (others != 0)
        return Math.Min(width, x + BitOperations.LeadingZeroCount((uint)others) - 24);

      x = (x | 7) + 1;
    }

    return width;
  }

  /// <summary>Lights a run of pixels.</summary>
  public static void Fill(Span<byte> row, int x, int count) {
    for (; count > 0 && (x & 7) != 0; ++x, --count)
      row[x >> 3] |= (byte)(0x80 >> (x & 7));

    row.Slice(x >> 3, count >> 3).Fill(0xFF);
    x += count & ~7;
    if ((count & 7) is > 0 and var rest)
      row[x >> 3] |= (byte)(0xFF00 >> rest);
  }
}
