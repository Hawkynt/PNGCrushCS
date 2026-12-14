using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Threading.Tasks;

namespace FileFormat.Jpeg;

/// <summary>Turns the planes the inverse DCT made into packed RGB, a row at a time.</summary>
/// <remarks>
/// <para>
/// Each output row takes its components' rows straight out of the transformed planes, brings the
/// subsampled ones up to the picture's width with the same filters <see cref="JpegColorConverter.Upsample"/>
/// uses, and converts them. Cropping each plane, upsampling it whole and only then converting cost a
/// full-size copy of every plane and two more of the chroma, most of it on one thread; on a
/// twenty-four megapixel photograph that took longer than the inverse DCT. Row by row nothing but
/// the picture itself is allocated, and the rows are shared out between threads.
/// </para>
/// <para>
/// The output is what cropping, <see cref="JpegColorConverter.Upsample"/> and the colour conversions
/// of <see cref="JpegColorConverter"/> make, sample for sample: the filters see the cropped size and
/// replicate at its edges, as they did on a cropped plane.
/// </para>
/// </remarks>
internal static class JpegPlaneAssembler {

  /// <summary>One component's transformed samples and the part of them the picture covers.</summary>
  /// <param name="Samples">The plane, padding blocks included.</param>
  /// <param name="Stride">The plane's width in samples.</param>
  /// <param name="Width">The samples across the picture covers.</param>
  /// <param name="Height">The rows the picture covers.</param>
  internal readonly record struct Plane(byte[] Samples, int Stride, int Width, int Height);

  internal enum Model { Grey, YCbCr, Ink }

  /// <summary>Rows a thread takes at a time.</summary>
  private const int _BAND_ROWS = 16;

  /// <summary>Packed RGB for a picture of <paramref name="width"/> by <paramref name="height"/>.</summary>
  /// <param name="planes">The components in frame order: one for grey, three for YCbCr, four for ink.</param>
  /// <param name="model">How the components make a colour.</param>
  /// <param name="adobeTransform">For ink, the transform the Adobe segment states.</param>
  public static byte[] ToRgb(Plane[] planes, Model model, int adobeTransform, int width, int height) {
    var rgb = new byte[checked(width * height * 3)];
    var bands = (height + _BAND_ROWS - 1) / _BAND_ROWS;

    void Band(int band) {
      var scratch = new Scratch(planes, width, height);
      var last = Math.Min(height, (band + 1) * _BAND_ROWS);
      for (var y = band * _BAND_ROWS; y < last; ++y) {
        var target = rgb.AsSpan(y * width * 3, width * 3);
        switch (model) {
          case Model.Grey:
            _Grey(scratch.Row(0, y, height, width), target);
            break;
          case Model.YCbCr:
            _YCbCr(scratch.Row(0, y, height, width), scratch.Row(1, y, height, width), scratch.Row(2, y, height, width), target);
            break;
          default:
            _Ink(scratch.Row(0, y, height, width), scratch.Row(1, y, height, width), scratch.Row(2, y, height, width), scratch.Row(3, y, height, width), target, adobeTransform);
            break;
        }
      }
    }

    if (!JpegParallel.Spread((long)width * height))
      for (var band = 0; band < bands; ++band)
        Band(band);
    else
      Parallel.For(0, bands, Band);

    return rgb;
  }

  /// <summary>A thread's rows: one per component that has to be upsampled, and a sum row for the 2D filter.</summary>
  private sealed class Scratch {
    private readonly Plane[] _planes;
    private readonly byte[]?[] _rows;
    private readonly int[]? _column;

    public Scratch(Plane[] planes, int width, int height) {
      this._planes = planes;
      this._rows = new byte[]?[planes.Length];
      var widest = 0;
      for (var i = 0; i < planes.Length; ++i)
        if (planes[i].Width != width || planes[i].Height != height) {
          this._rows[i] = new byte[width];
          widest = Math.Max(widest, planes[i].Width);
        }

      this._column = widest > 0 ? new int[widest] : null;
    }

    /// <summary>Component <paramref name="c"/>'s samples for output row <paramref name="y"/>, at the output's width.</summary>
    public ReadOnlySpan<byte> Row(int c, int y, int outHeight, int outWidth) {
      var plane = this._planes[c];
      var samples = plane.Samples;
      var stride = plane.Stride;
      var inWidth = plane.Width;
      var inHeight = plane.Height;
      if (inWidth == outWidth && inHeight == outHeight)
        return samples.AsSpan(y * stride, outWidth);

      var row = this._rows[c]!;

      // The same cases, in the same order, as JpegColorConverter.Upsample.
      if (_Doubles(inWidth, outWidth) && outHeight == inHeight) {
        _TriangleAcross(samples.AsSpan(y * stride, inWidth), row);
        return row;
      }

      if (inWidth == outWidth && _Doubles(inHeight, outHeight)) {
        var near = Math.Min(y >> 1, inHeight - 1);
        var upper = (y & 1) == 0;
        var far = Math.Clamp(upper ? near - 1 : near + 1, 0, inHeight - 1);
        var bias = upper ? 1 : 2;
        var nearRow = samples.AsSpan(near * stride, inWidth);
        var farRow = samples.AsSpan(far * stride, inWidth);
        for (var x = 0; x < inWidth; ++x)
          row[x] = (byte)((3 * nearRow[x] + farRow[x] + bias) >> 2);

        return row;
      }

      if (_Doubles(inWidth, outWidth) && _Doubles(inHeight, outHeight)) {
        var near = Math.Min(y >> 1, inHeight - 1);
        var far = Math.Clamp((y & 1) == 0 ? near - 1 : near + 1, 0, inHeight - 1);
        var nearRow = samples.AsSpan(near * stride, inWidth);
        var farRow = samples.AsSpan(far * stride, inWidth);
        var column = this._column!.AsSpan(0, inWidth);
        for (var x = 0; x < inWidth; ++x)
          column[x] = 3 * nearRow[x] + farRow[x];

        _TriangleAcross4(column, row);
        return row;
      }

      var sy = Math.Min(y * inHeight / outHeight, inHeight - 1);
      var source = samples.AsSpan(sy * stride, inWidth);
      for (var x = 0; x < outWidth; ++x)
        row[x] = source[Math.Min(x * inWidth / outWidth, inWidth - 1)];

      return row;
    }
  }

  private static bool _Doubles(int input, int output) => output > input && output <= input * 2;

  /// <summary>libjpeg's h2v1 filter: three parts of the sample, one of the nearer neighbour, rounded by 1 left and 2 right.</summary>
  private static void _TriangleAcross(ReadOnlySpan<byte> source, Span<byte> target) {
    var count = source.Length;
    var width = target.Length;
    for (var x = 0; x < count; ++x) {
      var here = source[x] * 3;
      var left = source[Math.Max(x - 1, 0)];
      var right = source[Math.Min(x + 1, count - 1)];
      var even = x * 2;
      if (even < width)
        target[even] = (byte)((here + left + 1) >> 2);
      if (even + 1 < width)
        target[even + 1] = (byte)((here + right + 2) >> 2);
    }
  }

  /// <summary>libjpeg's h2v2 filter across a row of vertical sums, rounded by 8 left and 7 right.</summary>
  private static void _TriangleAcross4(ReadOnlySpan<int> source, Span<byte> target) {
    var count = source.Length;
    var width = target.Length;
    for (var x = 0; x < count; ++x) {
      var here = source[x] * 3;
      var left = source[Math.Max(x - 1, 0)];
      var right = source[Math.Min(x + 1, count - 1)];
      var even = x * 2;
      if (even < width)
        target[even] = (byte)((here + left + 8) >> 4);
      if (even + 1 < width)
        target[even + 1] = (byte)((here + right + 7) >> 4);
    }
  }

  private static void _Grey(ReadOnlySpan<byte> luma, Span<byte> rgb) {
    for (var x = 0; x < luma.Length; ++x) {
      var value = luma[x];
      rgb[x * 3] = value;
      rgb[x * 3 + 1] = value;
      rgb[x * 3 + 2] = value;
    }
  }

  /// <summary>The conversion of <see cref="JpegColorConverter.YCbCrToRgb"/>, eight pixels at a time where the hardware has it.</summary>
  private static void _YCbCr(ReadOnlySpan<byte> luma, ReadOnlySpan<byte> blue, ReadOnlySpan<byte> red, Span<byte> rgb) {
    var width = rgb.Length / 3;
    var x = 0;
    if (Vector256.IsHardwareAccelerated) {
      Span<int> r = stackalloc int[8];
      Span<int> g = stackalloc int[8];
      Span<int> b = stackalloc int[8];
      var half = Vector256.Create(32768);
      var neutral = Vector256.Create(128);
      var top = Vector256.Create(255);
      for (; x + 8 <= width; x += 8) {
        var yv = _Widen8(luma[x..]);
        var cb = _Widen8(blue[x..]) - neutral;
        var cr = _Widen8(red[x..]) - neutral;
        var rv = yv + Vector256.ShiftRightArithmetic(cr * 91881 + half, 16);
        var gv = yv - Vector256.ShiftRightArithmetic(cb * 22554 + cr * 46802 + half, 16);
        var bv = yv + Vector256.ShiftRightArithmetic(cb * 116130 + half, 16);
        Vector256.Min(Vector256.Max(rv, Vector256<int>.Zero), top).CopyTo(r);
        Vector256.Min(Vector256.Max(gv, Vector256<int>.Zero), top).CopyTo(g);
        Vector256.Min(Vector256.Max(bv, Vector256<int>.Zero), top).CopyTo(b);
        var at = x * 3;
        for (var i = 0; i < 8; ++i, at += 3) {
          rgb[at] = (byte)r[i];
          rgb[at + 1] = (byte)g[i];
          rgb[at + 2] = (byte)b[i];
        }
      }
    }

    for (; x < width; ++x) {
      var yVal = luma[x];
      var cbVal = blue[x] - 128;
      var crVal = red[x] - 128;
      rgb[x * 3] = (byte)Math.Clamp(yVal + ((91881 * crVal + 32768) >> 16), 0, 255);
      rgb[x * 3 + 1] = (byte)Math.Clamp(yVal - ((22554 * cbVal + 46802 * crVal + 32768) >> 16), 0, 255);
      rgb[x * 3 + 2] = (byte)Math.Clamp(yVal + ((116130 * cbVal + 32768) >> 16), 0, 255);
    }
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static Vector256<int> _Widen8(ReadOnlySpan<byte> source) {
    var bytes = Vector128.CreateScalarUnsafe(MemoryMarshal.Read<long>(source)).AsByte();
    var shorts = Vector128.WidenLower(bytes);
    return Vector256.Create(Vector128.WidenLower(shorts).AsInt32(), Vector128.WidenUpper(shorts).AsInt32());
  }

  /// <summary>The conversion of <see cref="JpegColorConverter.YcckOrCmykToRgb"/>.</summary>
  private static void _Ink(ReadOnlySpan<byte> c, ReadOnlySpan<byte> m, ReadOnlySpan<byte> y, ReadOnlySpan<byte> k, Span<byte> rgb, int transform) {
    var width = rgb.Length / 3;
    for (var i = 0; i < width; ++i) {
      int red, green, blue;
      if (transform == JpegColorConverter.AdobeTransformYcck) {
        var luma = c[i];
        var cb = m[i] - 128;
        var cr = y[i] - 128;
        red = 255 - _Clamp(luma + ((91881 * cr) >> 16));
        green = 255 - _Clamp(luma - ((22554 * cb + 46802 * cr) >> 16));
        blue = 255 - _Clamp(luma + ((116130 * cb) >> 16));
      } else {
        red = c[i];
        green = m[i];
        blue = y[i];
      }

      var key = k[i];
      rgb[i * 3] = (byte)(red * key / 255);
      rgb[i * 3 + 1] = (byte)(green * key / 255);
      rgb[i * 3 + 2] = (byte)(blue * key / 255);
    }
  }

  private static int _Clamp(int value) => value < 0 ? 0 : value > 255 ? 255 : value;
}
