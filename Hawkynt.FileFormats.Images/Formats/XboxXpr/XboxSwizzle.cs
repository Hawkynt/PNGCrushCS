using System;

namespace FileFormat.XboxXpr;

/// <summary>The NV2A's swizzled (Z-order) texture layout: each pixel's bits of x and y interleaved, x in the lowest.</summary>
/// <remarks>
/// Converted from xemu's <c>hw/xbox/nv2a/pgraph/swizzle.c</c> (LGPL-2.1-or-later); see
/// THIRD-PARTY-NOTICE.XboxXpr.txt. Width and height must be powers of two; where one side is the
/// longer, its remaining bits follow the interleaved ones.
/// </remarks>
internal static class XboxSwizzle {

  /// <summary>Which bits of a swizzled offset belong to x and which to y.</summary>
  private static (uint X, uint Y) _Masks(int width, int height) {
    uint x = 0, y = 0, bit = 1, maskBit = 1;
    bool done;
    do {
      done = true;
      if (bit < width) { x |= maskBit; maskBit <<= 1; done = false; }
      if (bit < height) { y |= maskBit; maskBit <<= 1; done = false; }
      bit <<= 1;
    } while (!done);

    return (x, y);
  }

  public static byte[] Unswizzle(ReadOnlySpan<byte> source, int width, int height, int bytesPerPixel) {
    var result = new byte[width * height * bytesPerPixel];
    var (maskX, maskY) = _Masks(width, height);
    uint offY = 0;
    for (var y = 0; y < height; ++y) {
      uint offX = 0;
      for (var x = 0; x < width; ++x) {
        source.Slice((int)(offX + offY) * bytesPerPixel, bytesPerPixel).CopyTo(result.AsSpan((y * width + x) * bytesPerPixel));
        // Step x by one, letting the carry ripple through the bits that are not x's.
        offX = (offX - maskX) & maskX;
      }

      offY = (offY - maskY) & maskY;
    }

    return result;
  }

  public static byte[] Swizzle(ReadOnlySpan<byte> source, int width, int height, int bytesPerPixel) {
    var result = new byte[width * height * bytesPerPixel];
    var (maskX, maskY) = _Masks(width, height);
    uint offY = 0;
    for (var y = 0; y < height; ++y) {
      uint offX = 0;
      for (var x = 0; x < width; ++x) {
        source.Slice((y * width + x) * bytesPerPixel, bytesPerPixel).CopyTo(result.AsSpan((int)(offX + offY) * bytesPerPixel));
        offX = (offX - maskX) & maskX;
      }

      offY = (offY - maskY) & maskY;
    }

    return result;
  }
}
