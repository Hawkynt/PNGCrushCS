using System;

namespace FileFormat.GrubFont;

/// <summary>Rows of bits that follow each other without a gap, leftmost pixel in the top bit.</summary>
internal static class PackedRows {

  /// <summary>How many bytes a glyph takes.</summary>
  public static long Size(int width, int height) => ((long)width * height + 7) / 8;

  /// <summary>Takes the rows apart, so that each starts on a fresh byte.</summary>
  public static byte[] Unpack(ReadOnlySpan<byte> packed, int width, int height) {
    var stride = (width + 7) / 8;
    var rows = new byte[stride * height];
    for (var y = 0; y < height; ++y) {
      var start = (long)y * width;
      var (index, shift) = ((int)(start >> 3), (int)(start & 7));
      for (var x = 0; x < stride; ++x, ++index) {
        var next = index + 1 < packed.Length ? packed[index + 1] : 0;
        rows[y * stride + x] = (byte)((packed[index] << 8 | next) >> (8 - shift));
      }

      _ClearBehind(rows.AsSpan(y * stride, stride), width);
    }

    return rows;
  }

  /// <summary>Puts rows that start on fresh bytes together.</summary>
  public static byte[] Pack(ReadOnlySpan<byte> rows, int width, int height) {
    var stride = (width + 7) / 8;
    var packed = new byte[Size(width, height)];
    var row = new byte[stride];
    for (var y = 0; y < height; ++y) {
      rows.Slice(y * stride, stride).CopyTo(row);
      _ClearBehind(row, width);
      var start = (long)y * width;
      var (index, shift) = ((int)(start >> 3), (int)(start & 7));
      foreach (var value in row) {
        var shifted = value << (8 - shift);
        packed[index] |= (byte)(shifted >> 8);
        if (++index < packed.Length)
          packed[index] |= (byte)shifted;
      }
    }

    return packed;
  }

  private static void _ClearBehind(Span<byte> row, int width) {
    if ((width & 7) is > 0 and var used)
      row[^1] &= (byte)(0xFF00 >> used);
  }
}
