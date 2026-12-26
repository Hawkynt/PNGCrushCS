using System;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>
/// RealVideo 6's inverse transforms, converted from FFmpeg's <c>libavcodec/rv60dsp.c</c>
/// (LGPL-2.1-or-later).
/// </summary>
/// <remarks>
/// Each is separable: the columns of the coefficient block first, then the rows, each pass rounding
/// and shifting by its own amount; the result is added to the prediction already in the picture and
/// clamped to eight bits. Only the 16x16 transform clamps between the passes, to sixteen bits.
/// </remarks>
internal static class Rv60Transform {

  internal static void Add4x4(ReadOnlySpan<short> block, byte[] plane, int offset, int stride) {
    Span<int> temp = stackalloc int[16];
    for (var i = 0; i < 4; ++i)
      _Row4(block[i], block[4 + i], block[8 + i], block[12 + i], temp, i, 4);

    Span<int> row = stackalloc int[4];
    for (var y = 0; y < 4; ++y) {
      _Row4(temp[y * 4], temp[y * 4 + 1], temp[y * 4 + 2], temp[y * 4 + 3], row, 0, 1);
      for (var x = 0; x < 4; ++x)
        plane[offset + y * stride + x] = _Clip(plane[offset + y * stride + x] + row[x]);
    }
  }

  private static void _Row4(int a, int b, int c, int d, Span<int> output, int at, int step) {
    var t0 = 13 * (a + c);
    var t1 = 13 * (a - c);
    var t2 = 7 * b - 17 * d;
    var t3 = 7 * d + 17 * b;
    output[at] = (t0 + t3 + 16) >> 5;
    output[at + step] = (t1 + t2 + 16) >> 5;
    output[at + 2 * step] = (t1 - t2 + 16) >> 5;
    output[at + 3 * step] = (t0 - t3 + 16) >> 5;
  }

  internal static void Add8x8(ReadOnlySpan<short> block, byte[] plane, int offset, int stride) {
    Span<int> temp = stackalloc int[64];
    Span<int> input = stackalloc int[8];
    for (var i = 0; i < 8; ++i) {
      for (var k = 0; k < 8; ++k)
        input[k] = block[k * 8 + i];

      _Row8(input, temp, i, 8);
    }

    Span<int> row = stackalloc int[8];
    for (var y = 0; y < 8; ++y) {
      _Row8(temp.Slice(y * 8, 8), row, 0, 1);
      for (var x = 0; x < 8; ++x)
        plane[offset + y * stride + x] = _Clip(plane[offset + y * stride + x] + row[x]);
    }
  }

  private static void _Row8(ReadOnlySpan<int> s, Span<int> output, int at, int step) {
    int a = s[0], b = s[1], c = s[2], d = s[3], e = s[4], f = s[5], g = s[6], h = s[7];
    var t0 = 37 * (a + e);
    var t1 = 37 * (a - e);
    var t2 = 48 * c + 20 * g;
    var t3 = 20 * c - 48 * g;
    var t4 = t0 + t2;
    var t5 = t0 - t2;
    var t6 = t1 + t3;
    var t7 = t1 - t3;
    var t8 = 51 * b + 43 * d + 29 * f + 10 * h;
    var t9 = 43 * b - 10 * d - 51 * f - 29 * h;
    var ta = 29 * b - 51 * d + 10 * f + 43 * h;
    var tb = 10 * b - 29 * d + 43 * f - 51 * h;
    output[at] = (t4 + t8 + 64) >> 7;
    output[at + step] = (t6 + t9 + 64) >> 7;
    output[at + 2 * step] = (t7 + ta + 64) >> 7;
    output[at + 3 * step] = (t5 + tb + 64) >> 7;
    output[at + 4 * step] = (t5 - tb + 64) >> 7;
    output[at + 5 * step] = (t7 - ta + 64) >> 7;
    output[at + 6 * step] = (t6 - t9 + 64) >> 7;
    output[at + 7 * step] = (t4 - t8 + 64) >> 7;
  }

  internal static void Add16x16(ReadOnlySpan<short> block, byte[] plane, int offset, int stride) {
    Span<int> temp = stackalloc int[256];
    Span<int> input = stackalloc int[16];
    Span<int> column = stackalloc int[16];
    for (var i = 0; i < 16; ++i) {
      for (var k = 0; k < 16; ++k)
        input[k] = block[k * 16 + i];

      _Row16(input, column);
      for (var k = 0; k < 16; ++k)
        temp[k * 16 + i] = Math.Clamp(column[k], short.MinValue, short.MaxValue);
    }

    Span<int> row = stackalloc int[16];
    for (var y = 0; y < 16; ++y) {
      _Row16(temp.Slice(y * 16, 16), row);
      for (var x = 0; x < 16; ++x)
        plane[offset + y * stride + x] = _Clip(plane[offset + y * stride + x] + row[x]);
    }
  }

  private static void _Row16(ReadOnlySpan<int> s, Span<int> o) {
    int a = s[0], b = s[1], c = s[2], d = s[3], e = s[4], f = s[5], g = s[6], h = s[7];
    int i = s[8], j = s[9], k = s[10], l = s[11], m = s[12], n = s[13], p14 = s[14], p = s[15];
    var t0 = 26 * (a + i);
    var t1 = 26 * (a - i);
    var t2 = 14 * e - 34 * m;
    var t3 = 34 * e + 14 * m;
    var t4 = t0 + t3;
    var t5 = t0 - t3;
    var t6 = t1 + t2;
    var t7 = t1 - t2;
    var tmp00 = 31 * c - 7 * g - 36 * k - 20 * p14;
    var tmp01 = 36 * c + 31 * g + 20 * k + 7 * p14;
    var tmp02 = 20 * c - 36 * g + 7 * k + 31 * p14;
    var tmp03 = 7 * c - 20 * g + 31 * k - 36 * p14;
    var tm0 = t4 + tmp01;
    var tm1 = t4 - tmp01;
    var tm2 = t5 + tmp03;
    var tm3 = t5 - tmp03;
    var tm4 = t6 + tmp00;
    var tm5 = t6 - tmp00;
    var tm6 = t7 + tmp02;
    var tm7 = t7 - tmp02;
    var tt0 = 37 * b + 35 * d + 32 * f + 28 * h + 23 * j + 17 * l + 11 * n + 4 * p;
    var tt1 = 35 * b + 23 * d + 4 * f - 17 * h - 32 * j - 37 * l - 28 * n - 11 * p;
    var tt2 = 32 * b + 4 * d - 28 * f - 35 * h - 11 * j + 23 * l + 37 * n + 17 * p;
    var tt3 = 28 * b - 17 * d - 35 * f + 4 * h + 37 * j + 11 * l - 32 * n - 23 * p;
    var tt4 = 23 * b - 32 * d - 11 * f + 37 * h - 4 * j - 35 * l + 17 * n + 28 * p;
    var tt5 = 17 * b - 37 * d + 23 * f + 11 * h - 35 * j + 28 * l + 4 * n - 32 * p;
    var tt6 = 11 * b - 28 * d + 37 * f - 32 * h + 17 * j + 4 * l - 23 * n + 35 * p;
    var tt7 = 4 * b - 11 * d + 17 * f - 23 * h + 28 * j - 32 * l + 35 * n - 37 * p;
    o[0] = (tm0 + tt0 + 64) >> 7;
    o[1] = (tm4 + tt1 + 64) >> 7;
    o[2] = (tm6 + tt2 + 64) >> 7;
    o[3] = (tm2 + tt3 + 64) >> 7;
    o[4] = (tm3 + tt4 + 64) >> 7;
    o[5] = (tm7 + tt5 + 64) >> 7;
    o[6] = (tm5 + tt6 + 64) >> 7;
    o[7] = (tm1 + tt7 + 64) >> 7;
    o[8] = (tm1 - tt7 + 64) >> 7;
    o[9] = (tm5 - tt6 + 64) >> 7;
    o[10] = (tm7 - tt5 + 64) >> 7;
    o[11] = (tm3 - tt4 + 64) >> 7;
    o[12] = (tm2 - tt3 + 64) >> 7;
    o[13] = (tm6 - tt2 + 64) >> 7;
    o[14] = (tm4 - tt1 + 64) >> 7;
    o[15] = (tm0 - tt0 + 64) >> 7;
  }

  private static byte _Clip(int value) => (byte)Math.Clamp(value, 0, 255);

  /// <summary>
  /// The one-dimensional inverse of a size as a matrix <c>A[x, k]</c>, and the shift of each pass, so
  /// that a pass computes <c>(A · c) / 2^shift</c>.
  /// </summary>
  /// <remarks>Read back out of the pass itself, by feeding it unit vectors large enough that its rounding vanishes.</remarks>
  internal static (double[,] Matrix, int Shift) Basis(int size) {
    var shift = size == 4 ? 5 : 7;
    var matrix = new double[size, size];
    Span<int> input = stackalloc int[size];
    Span<int> output = stackalloc int[size];
    const int unit = 1 << 10;
    for (var k = 0; k < size; ++k) {
      input.Clear();
      input[k] = unit << shift;
      switch (size) {
        case 4: _Row4(input[0], input[1], input[2], input[3], output, 0, 1); break;
        case 8: _Row8(input, output, 0, 1); break;
        default: _Row16(input, output); break;
      }

      for (var x = 0; x < size; ++x)
        matrix[x, k] = output[x] / (double)unit;
    }

    return (matrix, shift);
  }
}
