using System;

namespace FileFormat.Codecs.Cavs;

/// <summary>
/// The sample-level operations of Chinese AVS video: the 8x8 inverse transform, the in-loop
/// deblocking filter, the luma and chroma interpolation of motion compensation, and the eight luma
/// and seven chroma intra predictors.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's LGPL-2.1-or-later <c>libavcodec/cavsdsp.c</c> (Stefan Gehrer), the intra
/// predictors from <c>cavs.c</c>, and the bilinear chroma interpolation from
/// <c>h264chroma_template.c</c> (Fabrice Bellard, Michael Niedermayer), which AVS shares with H.264.
/// Every operation works on a plane array,
/// an offset and a stride, the way the C works on a pointer and a stride; field pictures pass a
/// doubled stride.
/// </remarks>
internal static class CavsDsp {

  private static byte _Clip(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

  private static int _ClipInt16(int value) => value < short.MinValue ? short.MinValue : value > short.MaxValue ? short.MaxValue : value;

  // ==========================================================================================
  // Inverse transform, clause 9.6.3
  // ==========================================================================================

  /// <summary>Inverse transforms <paramref name="block"/> (raster order) and adds it to the samples.</summary>
  public static void InverseTransformAdd(byte[] plane, int offset, int stride, short[] block) {
    for (var i = 0; i < 8; ++i) {
      var r = i * 8;
      var a0 = 3 * block[r + 1] - 2 * block[r + 7];
      var a1 = 3 * block[r + 3] + 2 * block[r + 5];
      var a2 = 2 * block[r + 3] - 3 * block[r + 5];
      var a3 = 2 * block[r + 1] + 3 * block[r + 7];

      var b4 = 2 * (a0 + a1 + a3) + a1;
      var b5 = 2 * (a0 - a1 + a2) + a0;
      var b6 = 2 * (a3 - a2 - a1) + a3;
      var b7 = 2 * (a0 - a2 - a3) - a2;

      var a7 = 4 * block[r + 2] - 10 * block[r + 6];
      var a6 = 4 * block[r + 6] + 10 * block[r + 2];
      var a5 = 8 * (block[r] - block[r + 4]) + 4;
      var a4 = 8 * (block[r] + block[r + 4]) + 4;

      var b0 = a4 + a6;
      var b1 = a5 + a7;
      var b2 = a5 - a7;
      var b3 = a4 - a6;

      block[r] = (short)(_ClipInt16(b0 + b4) >> 3);
      block[r + 1] = (short)(_ClipInt16(b1 + b5) >> 3);
      block[r + 2] = (short)(_ClipInt16(b2 + b6) >> 3);
      block[r + 3] = (short)(_ClipInt16(b3 + b7) >> 3);
      block[r + 4] = (short)(_ClipInt16(b3 - b7) >> 3);
      block[r + 5] = (short)(_ClipInt16(b2 - b6) >> 3);
      block[r + 6] = (short)(_ClipInt16(b1 - b5) >> 3);
      block[r + 7] = (short)(_ClipInt16(b0 - b4) >> 3);
    }

    for (var i = 0; i < 8; ++i) {
      var a0 = 3 * block[8 + i] - 2 * block[56 + i];
      var a1 = 3 * block[24 + i] + 2 * block[40 + i];
      var a2 = 2 * block[24 + i] - 3 * block[40 + i];
      var a3 = 2 * block[8 + i] + 3 * block[56 + i];

      var b4 = 2 * (a0 + a1 + a3) + a1;
      var b5 = 2 * (a0 - a1 + a2) + a0;
      var b6 = 2 * (a3 - a2 - a1) + a3;
      var b7 = 2 * (a0 - a2 - a3) - a2;

      var a7 = 4 * block[16 + i] - 10 * block[48 + i];
      var a6 = 4 * block[48 + i] + 10 * block[16 + i];
      var a5 = 8 * (block[i] - block[32 + i]) + 64;
      var a4 = 8 * (block[i] + block[32 + i]) + 64;

      var b0 = a4 + a6;
      var b1 = a5 + a7;
      var b2 = a5 - a7;
      var b3 = a4 - a6;

      var d = offset + i;
      plane[d] = _Clip(plane[d] + ((b0 + b4) >> 7));
      plane[d + stride] = _Clip(plane[d + stride] + ((b1 + b5) >> 7));
      plane[d + 2 * stride] = _Clip(plane[d + 2 * stride] + ((b2 + b6) >> 7));
      plane[d + 3 * stride] = _Clip(plane[d + 3 * stride] + ((b3 + b7) >> 7));
      plane[d + 4 * stride] = _Clip(plane[d + 4 * stride] + ((b3 - b7) >> 7));
      plane[d + 5 * stride] = _Clip(plane[d + 5 * stride] + ((b2 - b6) >> 7));
      plane[d + 6 * stride] = _Clip(plane[d + 6 * stride] + ((b1 - b5) >> 7));
      plane[d + 7 * stride] = _Clip(plane[d + 7 * stride] + ((b0 - b4) >> 7));
    }
  }

  // ==========================================================================================
  // In-loop deblocking, clause 9.11
  // ==========================================================================================

  /// <summary>Filters one luma edge position with boundary strength 2; <paramref name="step"/> crosses the edge.</summary>
  private static void _LumaStrong(byte[] s, int q0, int step, int alpha, int beta) {
    int p0 = s[q0 - step], q = s[q0];
    if (Math.Abs(p0 - q) < alpha && Math.Abs(s[q0 - 2 * step] - p0) < beta && Math.Abs(s[q0 + step] - q) < beta) {
      var sum = p0 + q + 2;
      alpha = (alpha >> 2) + 2;
      if (Math.Abs(s[q0 - 3 * step] - p0) < beta && Math.Abs(p0 - q) < alpha) {
        s[q0 - step] = (byte)((s[q0 - 2 * step] + p0 + sum) >> 2);
        s[q0 - 2 * step] = (byte)((2 * s[q0 - 2 * step] + sum) >> 2);
      } else
        s[q0 - step] = (byte)((2 * s[q0 - 2 * step] + sum) >> 2);

      if (Math.Abs(s[q0 + 2 * step] - q) < beta && Math.Abs(q - p0) < alpha) {
        s[q0] = (byte)((s[q0 + step] + q + sum) >> 2);
        s[q0 + step] = (byte)((2 * s[q0 + step] + sum) >> 2);
      } else
        s[q0] = (byte)((2 * s[q0 + step] + sum) >> 2);
    }
  }

  /// <summary>Filters one luma edge position with boundary strength 1.</summary>
  private static void _LumaNormal(byte[] s, int q0, int step, int alpha, int beta, int tc) {
    int p0 = s[q0 - step], q = s[q0];
    if (Math.Abs(p0 - q) < alpha && Math.Abs(s[q0 - 2 * step] - p0) < beta && Math.Abs(s[q0 + step] - q) < beta) {
      var delta = Math.Clamp(((q - p0) * 3 + s[q0 - 2 * step] - s[q0 + step] + 4) >> 3, -tc, tc);
      s[q0 - step] = _Clip(p0 + delta);
      s[q0] = _Clip(q - delta);
      if (Math.Abs(s[q0 - 3 * step] - p0) < beta) {
        delta = Math.Clamp(((s[q0 - step] - s[q0 - 2 * step]) * 3 + s[q0 - 3 * step] - s[q0] + 4) >> 3, -tc, tc);
        s[q0 - 2 * step] = _Clip(s[q0 - 2 * step] + delta);
      }

      if (Math.Abs(s[q0 + 2 * step] - q) < beta) {
        delta = Math.Clamp(((s[q0 + step] - s[q0]) * 3 + s[q0 - step] - s[q0 + 2 * step] + 4) >> 3, -tc, tc);
        s[q0 + step] = _Clip(s[q0 + step] - delta);
      }
    }
  }

  /// <summary>Filters one chroma edge position with boundary strength 2.</summary>
  private static void _ChromaStrong(byte[] s, int q0, int step, int alpha, int beta) {
    int p0 = s[q0 - step], q = s[q0];
    if (Math.Abs(p0 - q) < alpha && Math.Abs(s[q0 - 2 * step] - p0) < beta && Math.Abs(s[q0 + step] - q) < beta) {
      var sum = p0 + q + 2;
      alpha = (alpha >> 2) + 2;
      if (Math.Abs(s[q0 - 3 * step] - p0) < beta && Math.Abs(p0 - q) < alpha)
        s[q0 - step] = (byte)((s[q0 - 2 * step] + p0 + sum) >> 2);
      else
        s[q0 - step] = (byte)((2 * s[q0 - 2 * step] + sum) >> 2);

      if (Math.Abs(s[q0 + 2 * step] - q) < beta && Math.Abs(q - p0) < alpha)
        s[q0] = (byte)((s[q0 + step] + q + sum) >> 2);
      else
        s[q0] = (byte)((2 * s[q0 + step] + sum) >> 2);
    }
  }

  /// <summary>Filters one chroma edge position with boundary strength 1.</summary>
  private static void _ChromaNormal(byte[] s, int q0, int step, int alpha, int beta, int tc) {
    if (Math.Abs(s[q0 - step] - s[q0]) < alpha && Math.Abs(s[q0 - 2 * step] - s[q0 - step]) < beta
        && Math.Abs(s[q0 + step] - s[q0]) < beta) {
      var delta = Math.Clamp(((s[q0] - s[q0 - step]) * 3 + s[q0 - 2 * step] - s[q0 + step] + 4) >> 3, -tc, tc);
      s[q0 - step] = _Clip(s[q0 - step] + delta);
      s[q0] = _Clip(s[q0] - delta);
    }
  }

  /// <summary>Filters a vertical luma edge of 16 rows, two halves with their own strengths.</summary>
  public static void FilterLumaVertical(byte[] s, int d, int stride, int alpha, int beta, int tc, int bs1, int bs2) {
    if (bs1 == 2)
      for (var i = 0; i < 16; ++i)
        _LumaStrong(s, d + i * stride, 1, alpha, beta);
    else {
      if (bs1 != 0)
        for (var i = 0; i < 8; ++i)
          _LumaNormal(s, d + i * stride, 1, alpha, beta, tc);
      if (bs2 != 0)
        for (var i = 8; i < 16; ++i)
          _LumaNormal(s, d + i * stride, 1, alpha, beta, tc);
    }
  }

  /// <summary>Filters a horizontal luma edge of 16 columns.</summary>
  public static void FilterLumaHorizontal(byte[] s, int d, int stride, int alpha, int beta, int tc, int bs1, int bs2) {
    if (bs1 == 2)
      for (var i = 0; i < 16; ++i)
        _LumaStrong(s, d + i, stride, alpha, beta);
    else {
      if (bs1 != 0)
        for (var i = 0; i < 8; ++i)
          _LumaNormal(s, d + i, stride, alpha, beta, tc);
      if (bs2 != 0)
        for (var i = 8; i < 16; ++i)
          _LumaNormal(s, d + i, stride, alpha, beta, tc);
    }
  }

  /// <summary>Filters a vertical chroma edge of 8 rows.</summary>
  public static void FilterChromaVertical(byte[] s, int d, int stride, int alpha, int beta, int tc, int bs1, int bs2) {
    if (bs1 == 2)
      for (var i = 0; i < 8; ++i)
        _ChromaStrong(s, d + i * stride, 1, alpha, beta);
    else {
      if (bs1 != 0)
        for (var i = 0; i < 4; ++i)
          _ChromaNormal(s, d + i * stride, 1, alpha, beta, tc);
      if (bs2 != 0)
        for (var i = 4; i < 8; ++i)
          _ChromaNormal(s, d + i * stride, 1, alpha, beta, tc);
    }
  }

  /// <summary>Filters a horizontal chroma edge of 8 columns.</summary>
  public static void FilterChromaHorizontal(byte[] s, int d, int stride, int alpha, int beta, int tc, int bs1, int bs2) {
    if (bs1 == 2)
      for (var i = 0; i < 8; ++i)
        _ChromaStrong(s, d + i, stride, alpha, beta);
    else {
      if (bs1 != 0)
        for (var i = 0; i < 4; ++i)
          _ChromaNormal(s, d + i, stride, alpha, beta, tc);
      if (bs2 != 0)
        for (var i = 4; i < 8; ++i)
          _ChromaNormal(s, d + i, stride, alpha, beta, tc);
    }
  }

  // ==========================================================================================
  // Intra prediction, clause 9.7; top and left are indexed from -1 at position 0
  // ==========================================================================================

  private static int _LowPass(byte[] a, int i) => (a[i - 1] + 2 * a[i] + a[i + 1] + 2) >> 2;

  /// <summary>Predicts an 8x8 block with luma mode or, for chroma, with its chroma mode mapped by the caller.</summary>
  public static void IntraPredict(int predictor, byte[] d, int offset, int stride, byte[] top, int topOffset, byte[] left, int leftOffset) {
    switch (predictor) {
      case _VERTICAL:
        for (var y = 0; y < 8; ++y)
          Array.Copy(top, topOffset + 1, d, offset + y * stride, 8);
        break;

      case _HORIZONTAL:
        for (var y = 0; y < 8; ++y)
          d.AsSpan(offset + y * stride, 8).Fill(left[leftOffset + y + 1]);
        break;

      case _DC_128:
        for (var y = 0; y < 8; ++y)
          d.AsSpan(offset + y * stride, 8).Fill(0x80);
        break;

      case _PLANE: {
        int ih = 0, iv = 0;
        for (var x = 0; x < 4; ++x) {
          ih += (x + 1) * (top[topOffset + 5 + x] - top[topOffset + 3 - x]);
          iv += (x + 1) * (left[leftOffset + 5 + x] - left[leftOffset + 3 - x]);
        }

        var ia = (top[topOffset + 8] + left[leftOffset + 8]) << 4;
        ih = (17 * ih + 16) >> 5;
        iv = (17 * iv + 16) >> 5;
        for (var y = 0; y < 8; ++y)
          for (var x = 0; x < 8; ++x)
            d[offset + y * stride + x] = _Clip((ia + (x - 3) * ih + (y - 3) * iv + 16) >> 5);
        break;
      }

      case _LOW_PASS:
        for (var y = 0; y < 8; ++y)
          for (var x = 0; x < 8; ++x)
            d[offset + y * stride + x] = (byte)((_LowPass(top, topOffset + x + 1) + _LowPass(left, leftOffset + y + 1)) >> 1);
        break;

      case _DOWN_LEFT:
        for (var y = 0; y < 8; ++y)
          for (var x = 0; x < 8; ++x)
            d[offset + y * stride + x] = (byte)((_LowPass(top, topOffset + x + y + 2) + _LowPass(left, leftOffset + x + y + 2)) >> 1);
        break;

      case _DOWN_RIGHT:
        for (var y = 0; y < 8; ++y)
          for (var x = 0; x < 8; ++x)
            d[offset + y * stride + x] = x == y
              ? (byte)((left[leftOffset + 1] + 2 * top[topOffset] + top[topOffset + 1] + 2) >> 2)
              : x > y
                ? (byte)_LowPass(top, topOffset + x - y)
                : (byte)_LowPass(left, leftOffset + y - x);
        break;

      case _LOW_PASS_LEFT:
        for (var y = 0; y < 8; ++y)
          for (var x = 0; x < 8; ++x)
            d[offset + y * stride + x] = (byte)_LowPass(left, leftOffset + y + 1);
        break;

      case _LOW_PASS_TOP:
        for (var y = 0; y < 8; ++y)
          for (var x = 0; x < 8; ++x)
            d[offset + y * stride + x] = (byte)_LowPass(top, topOffset + x + 1);
        break;
    }
  }

  private const int _VERTICAL = 0;
  private const int _HORIZONTAL = 1;
  private const int _LOW_PASS = 2;
  private const int _DOWN_LEFT = 3;
  private const int _DOWN_RIGHT = 4;
  private const int _LOW_PASS_LEFT = 5;
  private const int _LOW_PASS_TOP = 6;
  private const int _DC_128 = 7;
  private const int _PLANE = 8;

  /// <summary>The predictor of each luma mode (INTRA_L_*).</summary>
  public static readonly int[] LumaPredictor = [_VERTICAL, _HORIZONTAL, _LOW_PASS, _DOWN_LEFT, _DOWN_RIGHT, _LOW_PASS_LEFT, _LOW_PASS_TOP, _DC_128];

  /// <summary>The predictor of each chroma mode (INTRA_C_*).</summary>
  public static readonly int[] ChromaPredictor = [_LOW_PASS, _HORIZONTAL, _VERTICAL, _PLANE, _LOW_PASS_LEFT, _LOW_PASS_TOP, _DC_128];

  // ==========================================================================================
  // Motion compensation, clause 9.9.2
  // ==========================================================================================

  /// <summary>
  /// Interpolates a <paramref name="size"/>-square luma block at quarter-sample phase
  /// <paramref name="xy"/> (x phase in the low two bits) from a window whose sample (2, 2) is the
  /// block's integer position; the window is <paramref name="size"/> + 5 samples wide and high.
  /// </summary>
  public static void LumaQuarterSample(int size, int xy, byte[] window, int windowStride, byte[] d, int offset, int stride, bool average) {
    var origin = 2 * windowStride + 2;
    switch (xy) {
      case 0: _Copy(size, window, origin, windowStride, d, offset, stride, average); break;
      case 1: _Horizontal(size, window, origin, windowStride, _QpelLeft, d, offset, stride, average); break;
      case 2: _Horizontal(size, window, origin, windowStride, _Hpel, d, offset, stride, average); break;
      case 3: _Horizontal(size, window, origin, windowStride, _QpelRight, d, offset, stride, average); break;
      case 4: _Vertical(size, window, origin, windowStride, _QpelLeft, d, offset, stride, average); break;
      case 8: _Vertical(size, window, origin, windowStride, _Hpel, d, offset, stride, average); break;
      case 12: _Vertical(size, window, origin, windowStride, _QpelRight, d, offset, stride, average); break;
      case 10: _HorizontalVertical(size, window, origin, windowStride, _Hpel, _Hpel, -1, 32, 6, d, offset, stride, average); break;
      case 6: _HorizontalVertical(size, window, origin, windowStride, _Hpel, _QpelLeft, -1, 512, 10, d, offset, stride, average); break;
      case 9: _HorizontalVertical(size, window, origin, windowStride, _QpelLeft, _Hpel, -1, 512, 10, d, offset, stride, average); break;
      case 11: _HorizontalVertical(size, window, origin, windowStride, _QpelRight, _Hpel, -1, 512, 10, d, offset, stride, average); break;
      case 14: _HorizontalVertical(size, window, origin, windowStride, _Hpel, _QpelRight, -1, 512, 10, d, offset, stride, average); break;
      case 5: _HorizontalVertical(size, window, origin, windowStride, _Hpel, _Hpel, origin, 64, 7, d, offset, stride, average); break;
      case 7: _HorizontalVertical(size, window, origin, windowStride, _Hpel, _Hpel, origin + 1, 64, 7, d, offset, stride, average); break;
      case 13: _HorizontalVertical(size, window, origin, windowStride, _Hpel, _Hpel, origin + windowStride, 64, 7, d, offset, stride, average); break;
      case 15: _HorizontalVertical(size, window, origin, windowStride, _Hpel, _Hpel, origin + windowStride + 1, 64, 7, d, offset, stride, average); break;
    }
  }

  /// <summary>Half-sample filter taps for src[-2..3].</summary>
  private static readonly int[] _Hpel = [0, -1, 5, 5, -1, 0];

  /// <summary>Quarter-sample filter taps on the left quarter.</summary>
  private static readonly int[] _QpelLeft = [-1, -2, 96, 42, -7, 0];

  /// <summary>Quarter-sample filter taps on the right quarter.</summary>
  private static readonly int[] _QpelRight = [0, -7, 42, 96, -2, -1];

  private static void _Store(byte[] d, int at, int value, bool average) {
    var clipped = _Clip(value);
    d[at] = average ? (byte)((d[at] + clipped + 1) >> 1) : clipped;
  }

  private static void _Copy(int size, byte[] w, int origin, int ws, byte[] d, int offset, int stride, bool average) {
    for (var y = 0; y < size; ++y)
      for (var x = 0; x < size; ++x)
        _Store(d, offset + y * stride + x, w[origin + y * ws + x], average);
  }

  private static void _Horizontal(int size, byte[] w, int origin, int ws, int[] f, byte[] d, int offset, int stride, bool average) {
    var (round, shift) = ReferenceEquals(f, _Hpel) ? (4, 3) : (64, 7);
    for (var y = 0; y < size; ++y)
      for (var x = 0; x < size; ++x) {
        var s = origin + y * ws + x;
        var sum = f[0] * w[s - 2] + f[1] * w[s - 1] + f[2] * w[s] + f[3] * w[s + 1] + f[4] * w[s + 2] + f[5] * w[s + 3];
        _Store(d, offset + y * stride + x, (sum + round) >> shift, average);
      }
  }

  private static void _Vertical(int size, byte[] w, int origin, int ws, int[] f, byte[] d, int offset, int stride, bool average) {
    var (round, shift) = ReferenceEquals(f, _Hpel) ? (4, 3) : (64, 7);
    for (var y = 0; y < size; ++y)
      for (var x = 0; x < size; ++x) {
        var s = origin + y * ws + x;
        var sum = f[0] * w[s - 2 * ws] + f[1] * w[s - ws] + f[2] * w[s] + f[3] * w[s + ws] + f[4] * w[s + 2 * ws] + f[5] * w[s + 3 * ws];
        _Store(d, offset + y * stride + x, (sum + round) >> shift, average);
      }
  }

  /// <summary>
  /// The two-dimensional positions: a horizontal pass over rows -2..size+2, then a vertical pass over
  /// that intermediate; <paramref name="full"/> &gt;= 0 adds 64 times the integer sample there.
  /// </summary>
  private static void _HorizontalVertical(
    int size, byte[] w, int origin, int ws, int[] fh, int[] fv, int full, int round, int shift,
    byte[] d, int offset, int stride, bool average) {
    Span<int> temp = stackalloc int[16 * 21];
    for (var row = 0; row < size + 5; ++row)
      for (var x = 0; x < size; ++x) {
        var s = origin + (row - 2) * ws + x;
        temp[row * 16 + x] = fh[0] * w[s - 2] + fh[1] * w[s - 1] + fh[2] * w[s] + fh[3] * w[s + 1] + fh[4] * w[s + 2] + fh[5] * w[s + 3];
      }

    for (var y = 0; y < size; ++y)
      for (var x = 0; x < size; ++x) {
        var t = (y + 2) * 16 + x;
        var sum = fv[0] * temp[t - 32] + fv[1] * temp[t - 16] + fv[2] * temp[t] + fv[3] * temp[t + 16] + fv[4] * temp[t + 32] + fv[5] * temp[t + 48];
        if (full >= 0)
          sum += 64 * w[full + y * ws + x];
        _Store(d, offset + y * stride + x, (sum + round) >> shift, average);
      }
  }

  /// <summary>
  /// Bilinear chroma interpolation at eighth-sample phase (<paramref name="mx"/>, <paramref name="my"/>)
  /// from a window whose sample (0, 0) is the block's integer position.
  /// </summary>
  public static void Chroma(int width, int height, int mx, int my, byte[] window, int windowStride, byte[] d, int offset, int stride, bool average) {
    var a = (8 - mx) * (8 - my);
    var b = mx * (8 - my);
    var c = (8 - mx) * my;
    var e = mx * my;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var s = y * windowStride + x;
        var value = (a * window[s] + b * window[s + 1] + c * window[s + windowStride] + e * window[s + windowStride + 1] + 32) >> 6;
        var at = offset + y * stride + x;
        d[at] = average ? (byte)((d[at] + value + 1) >> 1) : (byte)value;
      }
  }
}
