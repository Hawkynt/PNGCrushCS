using System;
using System.IO;

namespace FileFormat.EaSsh;

/// <summary>PlayStation 2 GS memory layouts: the texel swizzle of PSMT8 and PSMT4 and the CSM1 palette order.</summary>
/// <remarks>
/// The texel addressing is converted from PuyoTools' <c>DataSwizzler.cs</c> (MIT) and the palette
/// reorder from Scarlet's <c>PS2.ReadPaletteData</c> (MIT); see THIRD-PARTY-NOTICE.EaSsh.txt. The
/// format's own flag says whether a texture is swizzled, so PuyoTools' size thresholds, which
/// belong to its own format, do not apply.
/// </remarks>
internal static class Ps2Swizzle {

  /// <summary>Unswizzles 8-bit indices.</summary>
  public static byte[] Unswizzle8(ReadOnlySpan<byte> source, int width, int height) {
    var result = new byte[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        result[y * width + x] = source[_Checked(_Position8(x, y, width), source.Length)];

    return result;
  }

  /// <summary>Swizzles 8-bit indices.</summary>
  public static byte[] Swizzle8(ReadOnlySpan<byte> source, int width, int height) {
    var result = new byte[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        result[_Checked(_Position8(x, y, width), result.Length)] = source[y * width + x];

    return result;
  }

  /// <summary>Unswizzles 4-bit indices, two to a byte, the first pixel in the low nibble.</summary>
  public static byte[] Unswizzle4(ReadOnlySpan<byte> source, int width, int height) {
    var result = new byte[(width * height + 1) / 2];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var stored = source[_Checked(_Position4(x, y, width), source.Length)];
        var pixel = (stored >> ((y >> 1) & 1) * 4) & 0x0F;
        result[(y * width + x) / 2] |= (byte)(pixel << (x & 1) * 4);
      }

    return result;
  }

  /// <summary>Swaps entries 8–15 with 16–23 in each group of 32: CSM1 order to linear, or back.</summary>
  public static void ReorderPalette<T>(Span<T> entries) {
    for (var group = 0; group + 32 <= entries.Length; group += 32)
      for (var i = 0; i < 8; ++i)
        (entries[group + 8 + i], entries[group + 16 + i]) = (entries[group + 16 + i], entries[group + 8 + i]);
  }

  private static int _Checked(int position, int length)
    => (uint)position < (uint)length ? position : throw new InvalidDataException("Swizzled PS2 texture is smaller than its block layout.");

  private static int _Position8(int x, int y, int width) {
    var blockPos = (y & ~0xF) * width + (x & ~0xF) * 2;
    var swapSel = (((y + 2) >> 2) & 0x1) * 4;
    var yPos = (((y & ~3) >> 1) + (y & 1)) & 0x7;
    var columnPos = yPos * width * 2 + ((x + swapSel) & 0x7) * 4;
    var byteNum = ((y >> 1) & 1) + ((x >> 2) & 2);
    return blockPos + columnPos + byteNum;
  }

  private static int _Position4(int x, int y, int width) {
    var pageX = x & ~0x7F;
    var pageY = y & ~0x7F;
    var pagesH = (width + 127) / 128;
    var pagesV = (width + 127) / 128;
    var pageNum = pageY / 128 * pagesH + pageX / 128;
    var page32Y = pageNum / pagesV * 32;
    var page32X = pageNum % pagesV * 64;
    var pagePos = page32Y * width * 2 + page32X * 4;
    var locX = x & 0x7F;
    var locY = y & 0x7F;
    var blockPos = ((locX & ~0x1F) >> 1) * width + (locY & ~0xF) * 2;
    var swapSel = (((y + 2) >> 2) & 0x1) * 4;
    var yPos = (((y & ~3) >> 1) + (y & 1)) & 0x7;
    var columnPos = yPos * width * 2 + ((x + swapSel) & 0x7) * 4;
    var byteNum = (x >> 3) & 3;
    return pagePos + blockPos + columnPos + byteNum;
  }
}
