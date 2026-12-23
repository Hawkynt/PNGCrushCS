using System;

namespace FileFormat.Zpng;

/// <summary>Zpng's reversible pixel filters, chosen by the bytes per pixel as zpng.cpp does.</summary>
/// <remarks>
/// Every row restarts its prediction at nought. Three and four bytes a pixel — whatever the channel
/// count and sample size that adds up to, so a two-byte grey+alpha pixel too — take the
/// horizontal delta followed by BCIF's GB-RG colour transform (Y = B, U = G − B, V = G − R, alpha
/// as its own delta), each written as a separate plane. Every other size, one to eight bytes,
/// takes a per-byte horizontal delta and stays interleaved. All arithmetic wraps at eight bits.
/// </remarks>
internal static class ZpngFilter {

  public static void Filter(ReadOnlySpan<byte> pixels, Span<byte> packed, int width, int height, int pixelBytes) {
    var planeBytes = width * height;
    var at = 0;
    var plane = 0;
    Span<byte> previous = stackalloc byte[8];
    for (var y = 0; y < height; ++y) {
      previous.Clear();
      for (var x = 0; x < width; ++x, at += pixelBytes) {
        if (pixelBytes is 3 or 4) {
          var r = (byte)(pixels[at] - previous[0]);
          var g = (byte)(pixels[at + 1] - previous[1]);
          var b = (byte)(pixels[at + 2] - previous[2]);
          packed[plane] = b;
          packed[planeBytes + plane] = (byte)(g - b);
          packed[planeBytes * 2 + plane] = (byte)(g - r);
          if (pixelBytes == 4)
            packed[planeBytes * 3 + plane] = (byte)(pixels[at + 3] - previous[3]);
          ++plane;
        } else
          for (var i = 0; i < pixelBytes; ++i)
            packed[at + i] = (byte)(pixels[at + i] - previous[i]);

        pixels.Slice(at, pixelBytes).CopyTo(previous);
      }
    }
  }

  public static void Unfilter(ReadOnlySpan<byte> packed, Span<byte> pixels, int width, int height, int pixelBytes) {
    var planeBytes = width * height;
    var at = 0;
    var plane = 0;
    Span<byte> previous = stackalloc byte[8];
    for (var y = 0; y < height; ++y) {
      previous.Clear();
      for (var x = 0; x < width; ++x, at += pixelBytes) {
        if (pixelBytes is 3 or 4) {
          var b = packed[plane];
          var g = (byte)(packed[planeBytes + plane] + b);
          var r = (byte)(g - packed[planeBytes * 2 + plane]);
          pixels[at] = (byte)(r + previous[0]);
          pixels[at + 1] = (byte)(g + previous[1]);
          pixels[at + 2] = (byte)(b + previous[2]);
          if (pixelBytes == 4)
            pixels[at + 3] = (byte)(packed[planeBytes * 3 + plane] + previous[3]);
          ++plane;
        } else
          for (var i = 0; i < pixelBytes; ++i)
            pixels[at + i] = (byte)(packed[at + i] + previous[i]);

        pixels.Slice(at, pixelBytes).CopyTo(previous);
      }
    }
  }
}
