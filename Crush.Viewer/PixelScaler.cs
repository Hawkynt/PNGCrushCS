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
/// full-size copy — except a large palette picture, expanded a row at a time; the direct paths exist
/// because that copy used to cost more than the reduction.
/// The source rows an output row covers are summed a vector at a time into one row of sums, which
/// is then summed across per output pixel; the source is read once, in order.
/// </para>
/// </remarks>
internal static class PixelScaler {

  /// <summary>Reduces (or, for a smaller source, enlarges by repetition) a picture to the given size.</summary>
  internal static int[] BoxArgb(RawImage source, int width, int height) {
    var (sourceRows, layout) = source.Format switch {
      PixelFormat.Rgb24 => (_RowSource.InPlace(source.PixelData, source.Width * 3), _Layout.Rgb),
      PixelFormat.Bgra32 => (_RowSource.InPlace(source.PixelData, source.Width * 4), _Layout.Bgra),
      PixelFormat.Rgba32 => (_RowSource.InPlace(source.PixelData, source.Width * 4), _Layout.Rgba),
      _ => (_RowSource.Converted(source), _Layout.Bgra),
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
        _SumRows(sourceRows, rowBytes, top, bottom, sums.AsSpan(0, rowBytes), partial.AsSpan(0, rowBytes));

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
  private static void _SumRows(_RowSource rows, int rowBytes, int top, int bottom, Span<uint> sums, Span<ushort> partial) {
    sums.Clear();
    for (var block = top; block < bottom; block += 256) {
      var blockEnd = Math.Min(bottom, block + 256);
      partial.Clear();
      for (var sy = block; sy < blockEnd; ++sy)
        _AddRow(rows.Row(sy)[..rowBytes], partial);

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

  /// <summary>The source rows <see cref="BoxArgb"/> reads, in order, top to bottom.</summary>
  /// <remarks>
  /// The three layouts the scaler reads directly are handed out in place. A large palette picture —
  /// a bilevel page of a gigapixel, as a damaged JBIG2 or fax header can state — is expanded to BGRA
  /// one row at a time into a single reused row, so its reduction never holds four bytes per pixel of
  /// it; the expansion follows <see cref="PixelConverter"/>'s rules exactly. Anything else is
  /// converted whole by <see cref="RawImage.ToBgra32"/>.
  /// </remarks>
  private sealed class _RowSource {

    /// <summary>Converted bytes above which a palette picture is expanded row by row rather than whole.</summary>
    private const long _WHOLE_LIMIT = 64L << 20;

    private readonly byte[] _pixels;
    private readonly int _stride;
    private readonly RawImage? _indexed;
    private readonly int _bits;

    private _RowSource(byte[] pixels, int stride) {
      this._pixels = pixels;
      this._stride = stride;
    }

    private _RowSource(RawImage indexed, int bits) {
      this._indexed = indexed;
      this._bits = bits;
      this._stride = indexed.Width * 4;
      this._pixels = new byte[this._stride];
    }

    internal static _RowSource InPlace(byte[] pixels, int stride) => new(pixels, stride);

    internal static _RowSource Converted(RawImage source) {
      var bits = source.Format switch {
        PixelFormat.Indexed1 => 1,
        PixelFormat.Indexed4 => 4,
        PixelFormat.Indexed8 => 8,
        _ => 0,
      };

      if (bits != 0 && source.Palette != null && (long)source.Width * source.Height * 4 > _WHOLE_LIMIT)
        return new(source, bits);

      return new(source.ToBgra32(), source.Width * 4);
    }

    /// <summary>Row <paramref name="y"/>, in the layout <see cref="BoxArgb"/> was told.</summary>
    internal ReadOnlySpan<byte> Row(int y) {
      if (this._indexed is not { } source)
        return this._pixels.AsSpan(y * this._stride, this._stride);

      // The same lookup as PixelConverter's IndexedToBgra, Indexed4ToBgra and Indexed1ToBgra: indices
      // packed across the whole picture, most significant first; an index past the palette takes its
      // last entry; pixels past the data, and every pixel of an empty palette, stay transparent black.
      var row = this._pixels;
      Array.Clear(row);
      var palette = source.Palette!;
      var maxIndex = palette.Length / 3 - 1;
      if (maxIndex < 0)
        return row;

      var data = source.PixelData;
      var alpha = source.AlphaTable;
      var bits = this._bits;
      var mask = (1 << bits) - 1;
      var first = (long)y * source.Width;
      for (var x = 0; x < source.Width; ++x) {
        var bit = (first + x) * bits;
        var at = bit >> 3;
        if (at >= data.LongLength)
          break;

        var index = Math.Min(data[at] >> (8 - bits - (int)(bit & 7)) & mask, maxIndex);
        var entry = index * 3;
        var o = x * 4;
        row[o] = palette[entry + 2];
        row[o + 1] = palette[entry + 1];
        row[o + 2] = palette[entry];
        row[o + 3] = alpha != null && index < alpha.Length ? alpha[index] : (byte)255;
      }

      return row;
    }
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
