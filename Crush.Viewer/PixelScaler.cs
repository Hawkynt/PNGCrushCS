using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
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
/// The source rows an output row covers are summed a vector at a time into one row of sums, which
/// is then summed across per output pixel; the source is read once, in order.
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
    var bytesPerPixel = layout == _Layout.Rgb ? 3 : 4;
    var rowBytes = sourceWidth * bytesPerPixel;

    // Column spans are the same for every row; work them out once.
    var left = new int[width];
    var right = new int[width];
    for (var x = 0; x < width; ++x) {
      left[x] = (int)((long)x * sourceWidth / width);
      right[x] = Math.Max(left[x] + 1, (int)((long)(x + 1) * sourceWidth / width));
    }

    // Two passes per output row. First the source rows it covers are added up byte by byte into one
    // row of sums — the same operation on every byte, so it runs a vector at a time, and it is the
    // only pass that touches every source byte. Then each output pixel adds up its span of that one
    // row. The sums are exact either way, so the result is the same as adding each rectangle up.
    var sums = ArrayPool<uint>.Shared.Rent(rowBytes);
    var partial = ArrayPool<ushort>.Shared.Rent(rowBytes);
    try {
      for (var y = 0; y < height; ++y) {
        var top = (int)((long)y * sourceHeight / height);
        var bottom = Math.Max(top + 1, (int)((long)(y + 1) * sourceHeight / height));
        _SumRows(pixels, stride, rowBytes, top, bottom, sums.AsSpan(0, rowBytes), partial.AsSpan(0, rowBytes));

        var rows = bottom - top;
        var output = result.AsSpan(y * width, width);
        for (var x = 0; x < width; ++x) {
          ulong c0 = 0, c1 = 0, c2 = 0, c3;
          var span = right[x] - left[x];
          var end = right[x] * bytesPerPixel;
          if (bytesPerPixel == 3) {
            for (var o = left[x] * 3; o < end; o += 3) {
              c0 += sums[o];
              c1 += sums[o + 1];
              c2 += sums[o + 2];
            }

            c3 = 255UL * (ulong)rows * (ulong)span;
          } else {
            c3 = 0;
            for (var o = left[x] * 4; o < end; o += 4) {
              c0 += sums[o];
              c1 += sums[o + 1];
              c2 += sums[o + 2];
              c3 += sums[o + 3];
            }
          }

          var count = (ulong)rows * (ulong)span;
          var a = (int)(c3 / count);
          int r, g, b;
          if (layout == _Layout.Bgra) {
            b = (int)(c0 / count);
            g = (int)(c1 / count);
            r = (int)(c2 / count);
          } else {
            r = (int)(c0 / count);
            g = (int)(c1 / count);
            b = (int)(c2 / count);
          }

          output[x] = b | g << 8 | r << 16 | a << 24;
        }
      }
    } finally {
      ArrayPool<ushort>.Shared.Return(partial);
      ArrayPool<uint>.Shared.Return(sums);
    }

    return result;
  }

  /// <summary>Adds rows <paramref name="top"/> to <paramref name="bottom"/> of the source together, byte by byte.</summary>
  /// <remarks>
  /// Bytes are widened to 16 bits and added a vector at a time; 16 bits hold 257 rows of 255 without
  /// overflowing, so every 256 rows the 16-bit sums are carried into the 32-bit ones.
  /// </remarks>
  private static void _SumRows(byte[] pixels, int stride, int rowBytes, int top, int bottom, Span<uint> sums, Span<ushort> partial) {
    sums.Clear();
    for (var block = top; block < bottom; block += 256) {
      var blockEnd = Math.Min(bottom, block + 256);
      partial.Clear();
      for (var sy = block; sy < blockEnd; ++sy)
        _AddRow(pixels.AsSpan(sy * stride, rowBytes), partial);

      _Carry(partial, sums);
    }
  }

  private static void _AddRow(ReadOnlySpan<byte> row, Span<ushort> partial) {
    var i = 0;
    if (Vector.IsHardwareAccelerated && row.Length >= Vector<byte>.Count) {
      var lanes = Vector<byte>.Count;
      var half = Vector<ushort>.Count;
      for (; i <= row.Length - lanes; i += lanes) {
        Vector.Widen(new Vector<byte>(row[i..]), out var low, out var high);
        var target = partial[i..];
        (new Vector<ushort>(target) + low).CopyTo(target);
        var upper = target[half..];
        (new Vector<ushort>(upper) + high).CopyTo(upper);
      }
    }

    for (; i < row.Length; ++i)
      partial[i] += row[i];
  }

  private static void _Carry(ReadOnlySpan<ushort> partial, Span<uint> sums) {
    var i = 0;
    if (Vector.IsHardwareAccelerated && partial.Length >= Vector<ushort>.Count) {
      var lanes = Vector<ushort>.Count;
      var half = Vector<uint>.Count;
      for (; i <= partial.Length - lanes; i += lanes) {
        Vector.Widen(new Vector<ushort>(partial[i..]), out var low, out var high);
        var target = sums[i..];
        (new Vector<uint>(target) + low).CopyTo(target);
        var upper = target[half..];
        (new Vector<uint>(upper) + high).CopyTo(upper);
      }
    }

    for (; i < partial.Length; ++i)
      sums[i] += partial[i];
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
