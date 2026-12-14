using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace Crush.Viewer;

/// <summary>Area-averaging reduction straight into the toolkit's 0xAARRGGBB layout.</summary>
/// <remarks>
/// <para>
/// Every destination pixel is the average of the source rectangle it covers — a box filter, the
/// right tool for a heavy reduction: point sampling a photograph down by fifty throws away so much
/// that detailed pictures collapse to noise.
/// </para>
/// <para>
/// The common decoder outputs — 24-bit RGB from JPEG, 32-bit BGRA and RGBA — are read in place.
/// Anything else is normalised by <see cref="RawImage.ToBgra32"/> first, which for a big picture is a
/// full-size copy; the direct paths exist because that copy used to cost more than the reduction.
/// The sums run row by row into per-column accumulators, so the source is read once, in order.
/// </para>
/// </remarks>
internal static class PixelScaler {

  /// <summary>Reduces (or, for a smaller source, enlarges by repetition) a picture to the given size.</summary>
  internal static int[] BoxArgb(RawImage source, int width, int height) {
    var (pixels, stride, layout) = source.Format switch {
      PixelFormat.Rgb24 => (source.PixelData, source.Width * 3, _Layout.Rgb),
      PixelFormat.Bgra32 => (source.PixelData, source.Width * 4, _Layout.Bgra),
      PixelFormat.Rgba32 => (source.PixelData, source.Width * 4, _Layout.Rgba),
      _ => (source.ToBgra32(), source.Width * 4, _Layout.Bgra),
    };

    var result = new int[width * height];
    var sourceWidth = source.Width;
    var sourceHeight = source.Height;

    // Column spans are the same for every row; work them out once.
    var left = new int[width];
    var right = new int[width];
    for (var x = 0; x < width; ++x) {
      left[x] = (int)((long)x * sourceWidth / width);
      right[x] = Math.Max(left[x] + 1, (int)((long)(x + 1) * sourceWidth / width));
    }

    var sums = new long[width * 4];
    var bytesPerPixel = layout == _Layout.Rgb ? 3 : 4;
    for (var y = 0; y < height; ++y) {
      var top = (int)((long)y * sourceHeight / height);
      var bottom = Math.Max(top + 1, (int)((long)(y + 1) * sourceHeight / height));
      Array.Clear(sums);

      for (var sy = top; sy < bottom; ++sy) {
        var row = pixels.AsSpan(sy * stride, sourceWidth * bytesPerPixel);
        for (var x = 0; x < width; ++x) {
          long c0 = 0, c1 = 0, c2 = 0, c3 = 0;
          var end = right[x] * bytesPerPixel;
          if (bytesPerPixel == 3) {
            for (var o = left[x] * 3; o < end; o += 3) {
              c0 += row[o];
              c1 += row[o + 1];
              c2 += row[o + 2];
            }

            c3 = 255L * (right[x] - left[x]);
          } else {
            for (var o = left[x] * 4; o < end; o += 4) {
              c0 += row[o];
              c1 += row[o + 1];
              c2 += row[o + 2];
              c3 += row[o + 3];
            }
          }

          var s = x * 4;
          sums[s] += c0;
          sums[s + 1] += c1;
          sums[s + 2] += c2;
          sums[s + 3] += c3;
        }
      }

      var rows = bottom - top;
      for (var x = 0; x < width; ++x) {
        var count = (long)rows * (right[x] - left[x]);
        var s = x * 4;
        var a = (int)(sums[s + 3] / count);
        int r, g, b;
        if (layout == _Layout.Bgra) {
          b = (int)(sums[s] / count);
          g = (int)(sums[s + 1] / count);
          r = (int)(sums[s + 2] / count);
        } else {
          r = (int)(sums[s] / count);
          g = (int)(sums[s + 1] / count);
          b = (int)(sums[s + 2] / count);
        }

        result[y * width + x] = b | g << 8 | r << 16 | a << 24;
      }
    }

    return result;
  }

  /// <summary>Cuts the middle out of a picture so it has the given width-to-height ratio.</summary>
  internal static RawImage CropToAspect(RawImage source, double aspect) {
    var width = source.Width;
    var height = source.Height;
    if (width / (double)height > aspect)
      width = Math.Max(1, (int)Math.Round(height * aspect));
    else
      height = Math.Max(1, (int)Math.Round(width / aspect));

    if (width == source.Width && height == source.Height)
      return source;

    var bgra = source.ToBgra32();
    var left = (source.Width - width) / 2;
    var top = (source.Height - height) / 2;
    var pixels = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      Array.Copy(bgra, ((top + y) * source.Width + left) * 4, pixels, y * width * 4, width * 4);

    return new() { Width = width, Height = height, Format = PixelFormat.Bgra32, PixelData = pixels };
  }

  private enum _Layout { Rgb, Bgra, Rgba }
}

/// <summary>Finds a JPEG's frame size in the bytes in front of its first scan.</summary>
internal static class JpegFrameSize {

  internal static (int Width, int Height)? Read(ReadOnlySpan<byte> jpeg) {
    var position = 2;
    while (position + 4 <= jpeg.Length) {
      if (jpeg[position] != 0xFF)
        return null;

      var marker = jpeg[position + 1];
      if (marker == 0xFF) {
        ++position;
        continue;
      }

      if (marker == 0xDA)
        return null;

      var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(position + 2)..]);
      if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC) {
        if (position + 9 > jpeg.Length)
          return null;

        var height = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(position + 5)..]);
        var width = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(position + 7)..]);
        return width > 0 && height > 0 ? (width, height) : null;
      }

      position += 2 + length;
    }

    return null;
  }
}
