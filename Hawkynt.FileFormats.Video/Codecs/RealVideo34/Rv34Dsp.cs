using System;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>
/// The arithmetic of RealVideo 3 and 4 reconstruction: the 4x4 transforms, sub-sample interpolation,
/// bi-directional weighting and the deblocking primitives.
/// </summary>
/// <remarks>
/// Converted from FFmpeg <c>libavcodec/rv34dsp.c</c>, <c>rv30dsp.c</c>, <c>rv40dsp.c</c> and the
/// <c>h264chroma</c>/<c>h264qpel</c> routines they borrow (LGPL-2.1-or-later). Every routine computes the
/// same integer expression per sample as the C original, so their results agree sample for sample. Sub-sample
/// filters write their prediction into a scratch block first; whether it then replaces or is averaged into
/// the destination is the caller's choice, which is how FFmpeg's <c>put_</c>/<c>avg_</c> pairs differ.
/// </remarks>
internal static class Rv34Dsp {

  internal static byte Clip(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

  // ---------------------------------------------------------------- transforms

  private static void _RowTransform(Span<int> temp, ReadOnlySpan<short> block) {
    for (var i = 0; i < 4; ++i) {
      var z0 = 13 * (block[i + 4 * 0] + block[i + 4 * 2]);
      var z1 = 13 * (block[i + 4 * 0] - block[i + 4 * 2]);
      var z2 = 7 * block[i + 4 * 1] - 17 * block[i + 4 * 3];
      var z3 = 17 * block[i + 4 * 1] + 7 * block[i + 4 * 3];

      temp[4 * i + 0] = z0 + z3;
      temp[4 * i + 1] = z1 + z2;
      temp[4 * i + 2] = z1 - z2;
      temp[4 * i + 3] = z0 - z3;
    }
  }

  /// <summary><c>rv34_idct_add_c</c>: inverse-transforms <paramref name="block"/> onto the picture and clears it.</summary>
  internal static void IdctAdd(byte[] dst, int at, int stride, Span<short> block) {
    Span<int> temp = stackalloc int[16];
    _RowTransform(temp, block);
    block.Clear();

    for (var i = 0; i < 4; ++i) {
      var z0 = 13 * (temp[4 * 0 + i] + temp[4 * 2 + i]) + 0x200;
      var z1 = 13 * (temp[4 * 0 + i] - temp[4 * 2 + i]) + 0x200;
      var z2 = 7 * temp[4 * 1 + i] - 17 * temp[4 * 3 + i];
      var z3 = 17 * temp[4 * 1 + i] + 7 * temp[4 * 3 + i];

      dst[at + 0] = Clip(dst[at + 0] + ((z0 + z3) >> 10));
      dst[at + 1] = Clip(dst[at + 1] + ((z1 + z2) >> 10));
      dst[at + 2] = Clip(dst[at + 2] + ((z1 - z2) >> 10));
      dst[at + 3] = Clip(dst[at + 3] + ((z0 - z3) >> 10));
      at += stride;
    }
  }

  /// <summary><c>rv34_idct_dc_add_c</c>: adds a block that has only a DC coefficient.</summary>
  internal static void IdctDcAdd(byte[] dst, int at, int stride, int dc) {
    dc = (13 * 13 * dc + 0x200) >> 10;
    for (var i = 0; i < 4; ++i) {
      for (var j = 0; j < 4; ++j)
        dst[at + j] = Clip(dst[at + j] + dc);
      at += stride;
    }
  }

  /// <summary><c>rv34_inv_transform_noround_c</c>: the transform of the separately coded luma DC block.</summary>
  internal static void InverseTransformNoRound(Span<short> block) {
    Span<int> temp = stackalloc int[16];
    _RowTransform(temp, block);

    for (var i = 0; i < 4; ++i) {
      var z0 = 39 * (temp[4 * 0 + i] + temp[4 * 2 + i]);
      var z1 = 39 * (temp[4 * 0 + i] - temp[4 * 2 + i]);
      var z2 = 21 * temp[4 * 1 + i] - 51 * temp[4 * 3 + i];
      var z3 = 51 * temp[4 * 1 + i] + 21 * temp[4 * 3 + i];

      block[i * 4 + 0] = (short)((z0 + z3) >> 11);
      block[i * 4 + 1] = (short)((z1 + z2) >> 11);
      block[i * 4 + 2] = (short)((z1 - z2) >> 11);
      block[i * 4 + 3] = (short)((z0 - z3) >> 11);
    }
  }

  /// <summary><c>rv34_inv_transform_dc_noround_c</c>.</summary>
  internal static void InverseTransformDcNoRound(Span<short> block) {
    var dc = (short)((13 * 13 * 3 * block[0]) >> 11);
    block.Fill(dc);
  }

  // ---------------------------------------------------------------- luma interpolation

  /// <summary>
  /// Predicts a <paramref name="width"/> x <paramref name="height"/> luma block from <paramref name="src"/>
  /// (positioned at the block's integer sample, with at least two samples of margin before and three after).
  /// </summary>
  /// <remarks>The sub-sample position <c>dxy</c> is <c>4 * y + x</c>, in thirds (RealVideo 3) or quarters (RealVideo 4).</remarks>
  internal static void PredictLuma(
    bool thirdPel, int dxy, byte[] src, int at, int srcStride, Span<byte> pred, int width, int height) {
    if (dxy == 0) {
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x)
          pred[y * width + x] = src[at + y * srcStride + x];
      return;
    }

    if (thirdPel)
      _ThirdPel(dxy, src, at, srcStride, pred, width, height);
    else
      _QuarterPel(dxy, src, at, srcStride, pred, width, height);
  }

  private static void _ThirdPel(int dxy, byte[] src, int at, int stride, Span<byte> pred, int width, int height) {
    switch (dxy) {
      case 1: _TpelHorizontal(src, at, stride, pred, width, height, 12, 6); break;
      case 2: _TpelHorizontal(src, at, stride, pred, width, height, 6, 12); break;
      case 4: _TpelVertical(src, at, stride, pred, width, height, 12, 6); break;
      case 8: _TpelVertical(src, at, stride, pred, width, height, 6, 12); break;
      case 5:
        for (var j = 0; j < height; ++j)
          for (var i = 0; i < width; ++i) {
            var s = at + j * stride + i;
            pred[j * width + i] = Clip((
                   src[s - stride - 1] - 12 * src[s - stride] - 6 * src[s - stride + 1] + src[s - stride + 2]
              - 12 * src[s - 1] + 144 * src[s] + 72 * src[s + 1] - 12 * src[s + 2]
              - 6 * src[s + stride - 1] + 72 * src[s + stride] + 36 * src[s + stride + 1] - 6 * src[s + stride + 2]
              + src[s + 2 * stride - 1] - 12 * src[s + 2 * stride] - 6 * src[s + 2 * stride + 1] + src[s + 2 * stride + 2]
              + 128) >> 8);
          }
        break;
      case 6:
        // The weights of the two middle columns are swapped relative to the mirror image of case 5;
        // that is how FFmpeg's hhv filter is written and what the streams were encoded against.
        for (var j = 0; j < height; ++j)
          for (var i = 0; i < width; ++i) {
            var s = at + j * stride + i;
            pred[j * width + i] = Clip((
                   src[s - stride - 1] - 12 * src[s - stride + 1] - 6 * src[s - stride] + src[s - stride + 2]
              - 12 * src[s - 1] + 144 * src[s + 1] + 72 * src[s] - 12 * src[s + 2]
              - 6 * src[s + stride - 1] + 72 * src[s + stride + 1] + 36 * src[s + stride] - 6 * src[s + stride + 2]
              + src[s + 2 * stride - 1] - 12 * src[s + 2 * stride + 1] - 6 * src[s + 2 * stride] + src[s + 2 * stride + 2]
              + 128) >> 8);
          }
        break;
      case 9:
        for (var j = 0; j < height; ++j)
          for (var i = 0; i < width; ++i) {
            var s = at + j * stride + i;
            pred[j * width + i] = Clip((
                   src[s - stride - 1] - 12 * src[s - stride] - 6 * src[s - stride + 1] + src[s - stride + 2]
              - 6 * src[s - 1] + 72 * src[s] + 36 * src[s + 1] - 6 * src[s + 2]
              - 12 * src[s + stride - 1] + 144 * src[s + stride] + 72 * src[s + stride + 1] - 12 * src[s + stride + 2]
              + src[s + 2 * stride - 1] - 12 * src[s + 2 * stride] - 6 * src[s + 2 * stride + 1] + src[s + 2 * stride + 2]
              + 128) >> 8);
          }
        break;
      case 10:
        for (var j = 0; j < height; ++j)
          for (var i = 0; i < width; ++i) {
            var s = at + j * stride + i;
            pred[j * width + i] = Clip((
                36 * src[s] + 54 * src[s + 1] + 6 * src[s + 2]
              + 54 * src[s + stride] + 81 * src[s + stride + 1] + 9 * src[s + stride + 2]
              + 6 * src[s + 2 * stride] + 9 * src[s + 2 * stride + 1] + src[s + 2 * stride + 2]
              + 128) >> 8);
          }
        break;
      default:
        throw new ArgumentOutOfRangeException(nameof(dxy), dxy, "RealVideo 3 vectors have thirds of a sample only.");
    }
  }

  private static void _TpelHorizontal(byte[] src, int at, int stride, Span<byte> pred, int width, int height, int c1, int c2) {
    for (var j = 0; j < height; ++j)
      for (var i = 0; i < width; ++i) {
        var s = at + j * stride + i;
        pred[j * width + i] = Clip((-(src[s - 1] + src[s + 2]) + src[s] * c1 + src[s + 1] * c2 + 8) >> 4);
      }
  }

  private static void _TpelVertical(byte[] src, int at, int stride, Span<byte> pred, int width, int height, int c1, int c2) {
    for (var j = 0; j < height; ++j)
      for (var i = 0; i < width; ++i) {
        var s = at + j * stride + i;
        pred[j * width + i] = Clip((-(src[s - stride] + src[s + 2 * stride]) + src[s] * c1 + src[s + stride] * c2 + 8) >> 4);
      }
  }

  /// <summary>Horizontal six-tap pass of <c>rv40_qpel*_h_lowpass</c> over <paramref name="rows"/> rows.</summary>
  private static void _QpelHorizontal(
    byte[] src, int at, int stride, Span<byte> dst, int dstStride, int width, int rows, int c1, int c2, int shift) {
    var round = 1 << (shift - 1);
    for (var j = 0; j < rows; ++j)
      for (var i = 0; i < width; ++i) {
        var s = at + j * stride + i;
        dst[j * dstStride + i] = Clip((src[s - 2] + src[s + 3] - 5 * (src[s - 1] + src[s + 2]) + src[s] * c1 + src[s + 1] * c2 + round) >> shift);
      }
  }

  /// <summary>Vertical six-tap pass of <c>rv40_qpel*_v_lowpass</c>.</summary>
  private static void _QpelVertical(
    ReadOnlySpan<byte> src, int at, int stride, Span<byte> dst, int width, int height, int c1, int c2, int shift) {
    var round = 1 << (shift - 1);
    for (var j = 0; j < height; ++j)
      for (var i = 0; i < width; ++i) {
        var s = at + j * stride + i;
        dst[j * width + i] = Clip((src[s - 2 * stride] + src[s + 3 * stride] - 5 * (src[s - stride] + src[s + 2 * stride])
                                   + src[s] * c1 + src[s + stride] * c2 + round) >> shift);
      }
  }

  /// <summary>The (C1, C2, shift) of RealVideo 4's filter for a quarter-sample phase of 1, 2 or 3.</summary>
  private static (int C1, int C2, int Shift) _Phase(int phase) => phase switch {
    1 => (52, 20, 6),
    2 => (20, 20, 5),
    _ => (20, 52, 6),
  };

  private static void _QuarterPel(int dxy, byte[] src, int at, int stride, Span<byte> pred, int width, int height) {
    var lx = dxy & 3;
    var ly = dxy >> 2;

    if (lx == 3 && ly == 3) {
      // put_pixels*_xy2: the rounded mean of the four surrounding samples.
      for (var j = 0; j < height; ++j)
        for (var i = 0; i < width; ++i) {
          var s = at + j * stride + i;
          pred[j * width + i] = (byte)((src[s] + src[s + 1] + src[s + stride] + src[s + stride + 1] + 2) >> 2);
        }
      return;
    }

    if (ly == 0) {
      var (c1, c2, shift) = _Phase(lx);
      _QpelHorizontal(src, at, stride, pred, width, width, height, c1, c2, shift);
      return;
    }

    if (lx == 0) {
      var (c1, c2, shift) = _Phase(ly);
      var column = new byte[width * (height + 5)];
      for (var j = 0; j < height + 5; ++j)
        for (var i = 0; i < width; ++i)
          column[j * width + i] = src[at + (j - 2) * stride + i];
      _QpelVertical(column, 2 * width, width, pred, width, height, c1, c2, shift);
      return;
    }

    var (h1, h2, hShift) = _Phase(lx);
    var (v1, v2, vShift) = _Phase(ly);
    Span<byte> full = stackalloc byte[width * (height + 5)];
    _QpelHorizontal(src, at - 2 * stride, stride, full, width, width, height + 5, h1, h2, hShift);
    _QpelVertical(full, 2 * width, width, pred, width, height, v1, v2, vShift);
  }

  // ---------------------------------------------------------------- chroma interpolation

  internal static readonly int[,] Rv40Bias = {
    { 0, 16, 32, 16 },
    { 32, 28, 32, 28 },
    { 0, 32, 16, 32 },
    { 32, 28, 32, 28 },
  };

  /// <summary>
  /// Bilinear chroma prediction in eighths: H.264's with a rounding of 32 (RealVideo 3), or RealVideo 4's
  /// with its position-dependent bias.
  /// </summary>
  internal static void PredictChroma(
    bool rv40, byte[] src, int at, int stride, Span<byte> pred, int width, int height, int x, int y) {
    var a = (8 - x) * (8 - y);
    var b = x * (8 - y);
    var c = (8 - x) * y;
    var d = x * y;
    var bias = rv40 ? Rv40Bias[y >> 1, x >> 1] : 32;

    if (d != 0) {
      for (var j = 0; j < height; ++j)
        for (var i = 0; i < width; ++i) {
          var s = at + j * stride + i;
          pred[j * width + i] = (byte)((a * src[s] + b * src[s + 1] + c * src[s + stride] + d * src[s + stride + 1] + bias) >> 6);
        }
      return;
    }

    var e = b + c;
    var step = c != 0 ? stride : 1;
    if (!rv40 && e == 0) {
      for (var j = 0; j < height; ++j)
        for (var i = 0; i < width; ++i)
          pred[j * width + i] = (byte)((a * src[at + j * stride + i] + bias) >> 6);
      return;
    }

    for (var j = 0; j < height; ++j)
      for (var i = 0; i < width; ++i) {
        var s = at + j * stride + i;
        pred[j * width + i] = (byte)((a * src[s] + e * src[s + step] + bias) >> 6);
      }
  }

  // ---------------------------------------------------------------- combination

  internal static void Put(ReadOnlySpan<byte> pred, byte[] dst, int at, int stride, int width, int height) {
    for (var j = 0; j < height; ++j)
      pred.Slice(j * width, width).CopyTo(dst.AsSpan(at + j * stride, width));
  }

  internal static void Average(ReadOnlySpan<byte> pred, byte[] dst, int at, int stride, int width, int height) {
    for (var j = 0; j < height; ++j)
      for (var i = 0; i < width; ++i) {
        ref var sample = ref dst[at + j * stride + i];
        sample = (byte)((sample + pred[j * width + i] + 1) >> 1);
      }
  }

  /// <summary><c>rv40_weight_func_rnd</c> (14-bit weights) or <c>_nornd</c> (5-bit weights).</summary>
  internal static void Weight(
    bool scaled, ReadOnlySpan<byte> forward, ReadOnlySpan<byte> backward, int w1, int w2,
    byte[] dst, int at, int stride, int size) {
    for (var j = 0; j < size; ++j)
      for (var i = 0; i < size; ++i) {
        var f = (uint)forward[j * size + i];
        var bk = (uint)backward[j * size + i];
        dst[at + j * stride + i] = scaled
          ? (byte)(((uint)w2 * f + (uint)w1 * bk + 0x10) >> 5)
          : (byte)(((((uint)w2 * f) >> 9) + (((uint)w1 * bk) >> 9) + 0x10) >> 5);
      }
  }
}
