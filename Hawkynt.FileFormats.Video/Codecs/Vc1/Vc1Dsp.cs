using System;

namespace FileFormat.Codecs.Vc1;

/// <summary>
/// The pixel-level kernels of the VC-1 decoder: inverse transforms, overlap smoothing, the in-loop deblocking
/// filter, the motion compensation interpolators and the edge emulation, each bit-exact with the plain C
/// implementation in FFmpeg's libavcodec it is converted from.
/// </summary>
/// <remarks>
/// A C pointer into a picture or a coefficient block becomes an array and an offset. The <c>size</c> and
/// <c>dxy</c> arguments select an entry of the function tables FFmpeg fills in its DSP init functions, with the
/// same index meaning.
/// </remarks>
internal static class Vc1Dsp {

  #region shared helpers

  /// <summary>Clamps to 0..255 (FFmpeg's av_clip_uint8).</summary>
  private static byte _ClipUint8(int a) => (a & ~0xFF) != 0 ? (byte)((~a) >> 31) : (byte)a;

  /// <summary>The rounding average of two samples (one byte lane of FFmpeg's rnd_avg32).</summary>
  private static byte _RndAvg(int a, int b) => (byte)((a + b + 1) >> 1);

  /// <summary>The truncating average of two samples (one byte lane of FFmpeg's no_rnd_avg32).</summary>
  private static byte _NoRndAvg(int a, int b) => (byte)((a + b) >> 1);

  #endregion

  #region overlap smoothing (vc1dsp.c)

  /// <summary>Overlap smoothing across a horizontal block edge (FFmpeg vc1_v_s_overlap_c, SMPTE 421M 8.5).</summary>
  /// <param name="top">The block above the edge; its rows 6 and 7 are filtered.</param>
  /// <param name="topOff">Offset of the top block.</param>
  /// <param name="bottom">The block below the edge; its rows 0 and 1 are filtered.</param>
  /// <param name="bottomOff">Offset of the bottom block.</param>
  public static void VSOverlap(short[] top, int topOff, short[] bottom, int bottomOff) {
    var rnd1 = 4;
    var rnd2 = 3;
    for (var i = 0; i < 8; ++i) {
      int a = top[topOff + 48];
      int b = top[topOff + 56];
      int c = bottom[bottomOff];
      int d = bottom[bottomOff + 8];
      var d1 = a - d;
      var d2 = a - d + b - c;

      top[topOff + 48] = (short)(((a * 8) - d1 + rnd1) >> 3);
      top[topOff + 56] = (short)(((b * 8) - d2 + rnd2) >> 3);
      bottom[bottomOff] = (short)(((c * 8) + d2 + rnd1) >> 3);
      bottom[bottomOff + 8] = (short)(((d * 8) + d1 + rnd2) >> 3);

      ++bottomOff;
      ++topOff;
      rnd2 = 7 - rnd2;
      rnd1 = 7 - rnd1;
    }
  }

  /// <summary>Overlap smoothing across a vertical block edge (FFmpeg vc1_h_s_overlap_c, SMPTE 421M 8.5).</summary>
  /// <param name="left">The block left of the edge; its columns 6 and 7 are filtered.</param>
  /// <param name="leftOff">Offset of the left block.</param>
  /// <param name="right">The block right of the edge; its columns 0 and 1 are filtered.</param>
  /// <param name="rightOff">Offset of the right block.</param>
  /// <param name="leftStride">Row distance in the left block.</param>
  /// <param name="rightStride">Row distance in the right block.</param>
  /// <param name="flags">Bit 0: alternate the rounding per row; bit 1: start with the odd rounding.</param>
  public static void HSOverlap(short[] left, int leftOff, short[] right, int rightOff, int leftStride, int rightStride, int flags) {
    var rnd1 = (flags & 2) != 0 ? 3 : 4;
    var rnd2 = 7 - rnd1;
    for (var i = 0; i < 8; ++i) {
      int a = left[leftOff + 6];
      int b = left[leftOff + 7];
      int c = right[rightOff];
      int d = right[rightOff + 1];
      var d1 = a - d;
      var d2 = a - d + b - c;

      left[leftOff + 6] = (short)(((a * 8) - d1 + rnd1) >> 3);
      left[leftOff + 7] = (short)(((b * 8) - d2 + rnd2) >> 3);
      right[rightOff] = (short)(((c * 8) + d2 + rnd1) >> 3);
      right[rightOff + 1] = (short)(((d * 8) + d1 + rnd2) >> 3);

      rightOff += rightStride;
      leftOff += leftStride;
      if ((flags & 1) != 0) {
        rnd2 = 7 - rnd2;
        rnd1 = 7 - rnd1;
      }
    }
  }

  #endregion

  #region in-loop deblocking (vc1dsp.c)

  /// <summary>
  /// Filters one line of four samples either side of an edge; returns whether the other three lines of the
  /// segment are to be filtered (FFmpeg vc1_filter_line, SMPTE 421M 8.6).
  /// </summary>
  private static bool _FilterLine(byte[] src, int off, int stride, int pq) {
    var a0 = (2 * (src[off - 2 * stride] - src[off + 1 * stride]) -
              5 * (src[off - 1 * stride] - src[off]) + 4) >> 3;
    var a0Sign = a0 >> 31;

    a0 = (a0 ^ a0Sign) - a0Sign;
    if (a0 < pq) {
      var a1 = Math.Abs((2 * (src[off - 4 * stride] - src[off - 1 * stride]) -
                         5 * (src[off - 3 * stride] - src[off - 2 * stride]) + 4) >> 3);
      var a2 = Math.Abs((2 * (src[off] - src[off + 3 * stride]) -
                         5 * (src[off + 1 * stride] - src[off + 2 * stride]) + 4) >> 3);
      if (a1 < a0 || a2 < a0) {
        var clip = src[off - 1 * stride] - src[off];
        var clipSign = clip >> 31;

        clip = ((clip ^ clipSign) - clipSign) >> 1;
        if (clip != 0) {
          var a3 = Math.Min(a1, a2);
          var d = (5 * (a0 - a3)) >> 3;

          if ((a0Sign ^ clipSign) != 0) {
            d = Math.Min(d, clip);
            d = (d ^ clipSign) - clipSign;
            src[off - 1 * stride] = _ClipUint8(src[off - 1 * stride] - d);
            src[off] = _ClipUint8(src[off] + d);
          }
          return true;
        }
      }
    }
    return false;
  }

  /// <summary>Filters an edge in segments of four lines, keyed on the third line (FFmpeg vc1_loop_filter).</summary>
  private static void _LoopFilter(byte[] src, int off, int step, int stride, int len, int pq) {
    for (var i = 0; i < len; i += 4) {
      if (_FilterLine(src, off + 2 * step, stride, pq)) {
        _FilterLine(src, off + 0 * step, stride, pq);
        _FilterLine(src, off + 1 * step, stride, pq);
        _FilterLine(src, off + 3 * step, stride, pq);
      }
      off += step * 4;
    }
  }

  /// <summary>Deblocks 4 samples of a horizontal edge (FFmpeg vc1_v_loop_filter4_c).</summary>
  public static void VLoopFilter4(byte[] src, int off, int stride, int pq) => _LoopFilter(src, off, 1, stride, 4, pq);

  /// <summary>Deblocks 4 samples of a vertical edge (FFmpeg vc1_h_loop_filter4_c).</summary>
  public static void HLoopFilter4(byte[] src, int off, int stride, int pq) => _LoopFilter(src, off, stride, 1, 4, pq);

  /// <summary>Deblocks 8 samples of a horizontal edge (FFmpeg vc1_v_loop_filter8_c).</summary>
  public static void VLoopFilter8(byte[] src, int off, int stride, int pq) => _LoopFilter(src, off, 1, stride, 8, pq);

  /// <summary>Deblocks 8 samples of a vertical edge (FFmpeg vc1_h_loop_filter8_c).</summary>
  public static void HLoopFilter8(byte[] src, int off, int stride, int pq) => _LoopFilter(src, off, stride, 1, 8, pq);

  /// <summary>Deblocks 16 samples of a horizontal edge (FFmpeg vc1_v_loop_filter16_c).</summary>
  public static void VLoopFilter16(byte[] src, int off, int stride, int pq) => _LoopFilter(src, off, 1, stride, 16, pq);

  /// <summary>Deblocks 16 samples of a vertical edge (FFmpeg vc1_h_loop_filter16_c).</summary>
  public static void HLoopFilter16(byte[] src, int off, int stride, int pq) => _LoopFilter(src, off, stride, 1, 16, pq);

  #endregion

  #region VC-1 inverse transforms (vc1dsp.c)

  /// <summary>Adds a DC value to a width x height area of the destination with clamping.</summary>
  private static void _AddDc(byte[] dest, int destOff, int stride, int width, int height, int dc) {
    for (var i = 0; i < height; ++i) {
      for (var x = 0; x < width; ++x)
        dest[destOff + x] = _ClipUint8(dest[destOff + x] + dc);
      destOff += stride;
    }
  }

  /// <summary>Adds the inverse transform of a DC-only 8x8 block (FFmpeg vc1_inv_trans_8x8_dc_c, SMPTE 421M 8.1.4).</summary>
  public static void InvTrans8X8Dc(byte[] dest, int destOff, int stride, short[] block, int off) {
    int dc = block[off];
    dc = (3 * dc + 1) >> 1;
    dc = (3 * dc + 16) >> 5;
    _AddDc(dest, destOff, stride, 8, 8, dc);
  }

  /// <summary>Adds the inverse transform of a DC-only 8x4 block (FFmpeg vc1_inv_trans_8x4_dc_c).</summary>
  public static void InvTrans8X4Dc(byte[] dest, int destOff, int stride, short[] block, int off) {
    int dc = block[off];
    dc = (3 * dc + 1) >> 1;
    dc = (17 * dc + 64) >> 7;
    _AddDc(dest, destOff, stride, 8, 4, dc);
  }

  /// <summary>Adds the inverse transform of a DC-only 4x8 block (FFmpeg vc1_inv_trans_4x8_dc_c).</summary>
  public static void InvTrans4X8Dc(byte[] dest, int destOff, int stride, short[] block, int off) {
    int dc = block[off];
    dc = (17 * dc + 4) >> 3;
    dc = (12 * dc + 64) >> 7;
    _AddDc(dest, destOff, stride, 4, 8, dc);
  }

  /// <summary>Adds the inverse transform of a DC-only 4x4 block (FFmpeg vc1_inv_trans_4x4_dc_c).</summary>
  public static void InvTrans4X4Dc(byte[] dest, int destOff, int stride, short[] block, int off) {
    int dc = block[off];
    dc = (17 * dc + 4) >> 3;
    dc = (17 * dc + 64) >> 7;
    _AddDc(dest, destOff, stride, 4, 4, dc);
  }

  /// <summary>
  /// The 8-point inverse transform of eight values <paramref name="step"/> apart, without the final shift:
  /// outputs <c>t5+t1, t6+t2, t7+t3, t8+t4, t8-t4, t7-t3, t6-t2, t5-t1</c> with <paramref name="bias"/> folded in.
  /// </summary>
  private static void _Transform8(ReadOnlySpan<short> src, int off, int step, int bias, Span<int> result) {
    var t1 = 12 * (src[off] + src[off + 4 * step]) + bias;
    var t2 = 12 * (src[off] - src[off + 4 * step]) + bias;
    var t3 = 16 * src[off + 2 * step] + 6 * src[off + 6 * step];
    var t4 = 6 * src[off + 2 * step] - 16 * src[off + 6 * step];

    var t5 = t1 + t3;
    var t6 = t2 + t4;
    var t7 = t2 - t4;
    var t8 = t1 - t3;

    t1 = 16 * src[off + 1 * step] + 15 * src[off + 3 * step] + 9 * src[off + 5 * step] + 4 * src[off + 7 * step];
    t2 = 15 * src[off + 1 * step] - 4 * src[off + 3 * step] - 16 * src[off + 5 * step] - 9 * src[off + 7 * step];
    t3 = 9 * src[off + 1 * step] - 16 * src[off + 3 * step] + 4 * src[off + 5 * step] + 15 * src[off + 7 * step];
    t4 = 4 * src[off + 1 * step] - 9 * src[off + 3 * step] + 15 * src[off + 5 * step] - 16 * src[off + 7 * step];

    result[0] = t5 + t1;
    result[1] = t6 + t2;
    result[2] = t7 + t3;
    result[3] = t8 + t4;
    result[4] = t8 - t4;
    result[5] = t7 - t3;
    result[6] = t6 - t2;
    result[7] = t5 - t1;
  }

  /// <summary>
  /// The 4-point inverse transform of four values <paramref name="step"/> apart, without the final shift:
  /// outputs <c>t1+t3, t2-t4, t2+t4, t1-t3</c> with <paramref name="bias"/> folded in.
  /// </summary>
  private static void _Transform4(ReadOnlySpan<short> src, int off, int step, int bias, Span<int> result) {
    var t1 = 17 * (src[off] + src[off + 2 * step]) + bias;
    var t2 = 17 * (src[off] - src[off + 2 * step]) + bias;
    var t3 = 22 * src[off + step] + 10 * src[off + 3 * step];
    var t4 = 22 * src[off + 3 * step] - 10 * src[off + step];

    result[0] = t1 + t3;
    result[1] = t2 - t4;
    result[2] = t2 + t4;
    result[3] = t1 - t3;
  }

  /// <summary>The in-place 8x8 inverse transform of a coefficient block (FFmpeg vc1_inv_trans_8x8_c, SMPTE 421M 8.1.4).</summary>
  public static void InvTrans8X8(short[] block, int off) {
    Span<short> temp = stackalloc short[64];
    Span<int> t = stackalloc int[8];
    var blk = block.AsSpan(off);

    for (var i = 0; i < 8; ++i) {
      _Transform8(blk, i, 8, 4, t);
      for (var k = 0; k < 8; ++k)
        temp[i * 8 + k] = (short)(t[k] >> 3);
    }

    for (var i = 0; i < 8; ++i) {
      _Transform8(temp, i, 8, 64, t);
      for (var k = 0; k < 8; ++k)
        blk[i + 8 * k] = (short)((t[k] + (k >= 4 ? 1 : 0)) >> 7);
    }
  }

  /// <summary>Adds the inverse transform of an 8 wide, 4 high block (FFmpeg vc1_inv_trans_8x4_c).</summary>
  public static void InvTrans8X4(byte[] dest, int destOff, int stride, short[] block, int off) {
    Span<int> t = stackalloc int[8];
    var blk = block.AsSpan(off);

    for (var i = 0; i < 4; ++i) {
      _Transform8(blk, i * 8, 1, 4, t);
      for (var k = 0; k < 8; ++k)
        blk[i * 8 + k] = (short)(t[k] >> 3);
    }

    for (var i = 0; i < 8; ++i) {
      _Transform4(blk, i, 8, 64, t);
      for (var k = 0; k < 4; ++k)
        dest[destOff + i + k * stride] = _ClipUint8(dest[destOff + i + k * stride] + (t[k] >> 7));
    }
  }

  /// <summary>Adds the inverse transform of a 4 wide, 8 high block (FFmpeg vc1_inv_trans_4x8_c).</summary>
  public static void InvTrans4X8(byte[] dest, int destOff, int stride, short[] block, int off) {
    Span<int> t = stackalloc int[8];
    var blk = block.AsSpan(off);

    for (var i = 0; i < 8; ++i) {
      _Transform4(blk, i * 8, 1, 4, t);
      for (var k = 0; k < 4; ++k)
        blk[i * 8 + k] = (short)(t[k] >> 3);
    }

    for (var i = 0; i < 4; ++i) {
      _Transform8(blk, i, 8, 64, t);
      for (var k = 0; k < 8; ++k)
        dest[destOff + i + k * stride] = _ClipUint8(dest[destOff + i + k * stride] + ((t[k] + (k >= 4 ? 1 : 0)) >> 7));
    }
  }

  /// <summary>Adds the inverse transform of a 4x4 block (FFmpeg vc1_inv_trans_4x4_c).</summary>
  public static void InvTrans4X4(byte[] dest, int destOff, int stride, short[] block, int off) {
    Span<int> t = stackalloc int[4];
    var blk = block.AsSpan(off, 28);

    for (var i = 0; i < 4; ++i) {
      _Transform4(blk, i * 8, 1, 4, t);
      for (var k = 0; k < 4; ++k)
        blk[i * 8 + k] = (short)(t[k] >> 3);
    }

    for (var i = 0; i < 4; ++i) {
      _Transform4(blk, i, 8, 64, t);
      for (var k = 0; k < 4; ++k)
        dest[destOff + i + k * stride] = _ClipUint8(dest[destOff + i + k * stride] + (t[k] >> 7));
    }
  }

  #endregion

  #region VC-1 bicubic motion compensation (vc1dsp.c)

  private static readonly int[] _ShiftValue = [0, 5, 1, 5];

  /// <summary>The unnormalised 4-tap filter over 8-bit samples (FFmpeg vc1_mspel_ver_filter_16bits).</summary>
  private static int _MspelFilter16Bits(ReadOnlySpan<byte> src, int off, int stride, int mode) => mode switch {
    1 => -4 * src[off - stride] + 53 * src[off] + 18 * src[off + stride] - 3 * src[off + stride * 2],
    2 => -1 * src[off - stride] + 9 * src[off] + 9 * src[off + stride] - 1 * src[off + stride * 2],
    3 => -3 * src[off - stride] + 18 * src[off] + 53 * src[off + stride] - 4 * src[off + stride * 2],
    _ => 0,
  };

  /// <summary>The unnormalised 4-tap filter over the 16-bit intermediate (FFmpeg vc1_mspel_hor_filter_16bits).</summary>
  private static int _MspelFilter16Bits(ReadOnlySpan<short> src, int off, int stride, int mode) => mode switch {
    1 => -4 * src[off - stride] + 53 * src[off] + 18 * src[off + stride] - 3 * src[off + stride * 2],
    2 => -1 * src[off - stride] + 9 * src[off] + 9 * src[off + stride] - 1 * src[off + stride * 2],
    3 => -3 * src[off - stride] + 18 * src[off] + 53 * src[off + stride] - 4 * src[off + stride * 2],
    _ => 0,
  };

  /// <summary>One interpolated sample of a single-direction fractional shift (FFmpeg vc1_mspel_filter).</summary>
  private static int _MspelFilter(byte[] src, int off, int stride, int mode, int r) => mode switch {
    0 => src[off],
    1 => (-4 * src[off - stride] + 53 * src[off] + 18 * src[off + stride] - 3 * src[off + stride * 2] + 32 - r) >> 6,
    2 => (-1 * src[off - stride] + 9 * src[off] + 9 * src[off + stride] - 1 * src[off + stride * 2] + 8 - r) >> 4,
    3 => (-3 * src[off - stride] + 18 * src[off] + 53 * src[off + stride] - 4 * src[off + stride * 2] + 32 - r) >> 6,
    _ => 0,
  };

  /// <summary>Stores one sample: clamped (op_put) or clamped and averaged with the destination (op_avg).</summary>
  private static void _MspelOp(byte[] dst, int index, int value, bool avg)
    => dst[index] = avg ? (byte)((dst[index] + _ClipUint8(value) + 1) >> 1) : _ClipUint8(value);

  /// <summary>
  /// Bicubic quarter-sample interpolation of a size x size block (FFmpeg put_/avg_vc1_mspel_mc and
  /// put_/avg_vc1_mspel_mc_16, SMPTE 421M 8.3.6.5).
  /// </summary>
  private static void _MspelMc(byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int hmode, int vmode, int rnd, int size, bool avg) {
    if (vmode != 0) {
      if (hmode != 0) {
        // Vertical pass into a 16-bit intermediate one column wider on the left and two on the right.
        var shift = (_ShiftValue[hmode] + _ShiftValue[vmode]) >> 1;
        var tmpStride = size + 3;
        Span<short> tmp = stackalloc short[tmpStride * size];
        var r = (1 << (shift - 1)) + rnd - 1;

        srcOff -= 1;
        for (var j = 0; j < size; ++j) {
          for (var i = 0; i < tmpStride; ++i)
            tmp[j * tmpStride + i] = (short)((_MspelFilter16Bits(src, srcOff + i, stride, vmode) + r) >> shift);
          srcOff += stride;
        }

        r = 64 - rnd;
        var tptr = 1;
        for (var j = 0; j < size; ++j) {
          for (var i = 0; i < size; ++i)
            _MspelOp(dst, dstOff + i, (_MspelFilter16Bits(tmp, tptr + i, 1, hmode) + r) >> 7, avg);
          dstOff += stride;
          tptr += tmpStride;
        }
        return;
      }

      var rv = 1 - rnd;
      for (var j = 0; j < size; ++j) {
        for (var i = 0; i < size; ++i)
          _MspelOp(dst, dstOff + i, _MspelFilter(src, srcOff + i, stride, vmode, rv), avg);
        srcOff += stride;
        dstOff += stride;
      }
      return;
    }

    for (var j = 0; j < size; ++j) {
      for (var i = 0; i < size; ++i)
        _MspelOp(dst, dstOff + i, _MspelFilter(src, srcOff + i, 1, hmode, rnd), avg);
      dstOff += stride;
      srcOff += stride;
    }
  }

  /// <summary>Copies or rounding-averages a size x size block (FFmpeg put_/avg_pixels8x8_c and pixels16x16_c in vc1dsp.c).</summary>
  private static void _PixelsSquare(byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int size, bool avg) {
    for (var j = 0; j < size; ++j) {
      if (avg)
        for (var i = 0; i < size; ++i)
          dst[dstOff + i] = _RndAvg(dst[dstOff + i], src[srcOff + i]);
      else
        Buffer.BlockCopy(src, srcOff, dst, dstOff, size);
      srcOff += stride;
      dstOff += stride;
    }
  }

  private static void _Vc1Mspel(int size, int dxy, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int rnd, bool avg) {
    if ((uint)size > 1 || (uint)dxy > 15)
      throw new ArgumentOutOfRangeException(nameof(dxy), "No such VC-1 motion compensation function.");

    var n = size == 0 ? 16 : 8;
    if (dxy == 0)
      _PixelsSquare(dst, dstOff, src, srcOff, stride, n, avg);
    else
      _MspelMc(dst, dstOff, src, srcOff, stride, dxy & 3, dxy >> 2, rnd, n, avg);
  }

  /// <summary>
  /// Quarter-sample luma prediction stored into the destination: FFmpeg put_vc1_mspel_pixels_tab[size][dxy]
  /// (put_vc1_mspel_mcXY_16_c / put_vc1_mspel_mcXY_c, entry 0 put_pixels16x16_c / put_pixels8x8_c).
  /// </summary>
  /// <param name="size">0 for 16x16, 1 for 8x8.</param>
  /// <param name="dxy">Horizontal quarter-sample phase plus four times the vertical one.</param>
  /// <param name="dst">Destination plane.</param>
  /// <param name="dstOff">Offset of the block's top-left sample in <paramref name="dst"/>.</param>
  /// <param name="src">Reference plane.</param>
  /// <param name="srcOff">Offset of the integer-position sample in <paramref name="src"/>.</param>
  /// <param name="stride">Row distance in both planes.</param>
  /// <param name="rnd">The rounding control (0 or 1).</param>
  public static void PutVc1Mspel(int size, int dxy, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int rnd)
    => _Vc1Mspel(size, dxy, dst, dstOff, src, srcOff, stride, rnd, false);

  /// <summary>
  /// Quarter-sample luma prediction averaged into the destination: FFmpeg avg_vc1_mspel_pixels_tab[size][dxy]
  /// (avg_vc1_mspel_mcXY_16_c / avg_vc1_mspel_mcXY_c, entry 0 avg_pixels16x16_c / avg_pixels8x8_c).
  /// </summary>
  /// <inheritdoc cref="PutVc1Mspel(int, int, byte[], int, byte[], int, int, int)"/>
  public static void AvgVc1Mspel(int size, int dxy, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int rnd)
    => _Vc1Mspel(size, dxy, dst, dstOff, src, srcOff, stride, rnd, true);

  #endregion

  #region chroma motion compensation (vc1dsp.c, h264chroma_template.c)

  private static int _ChromaWidth(int size, int sizes) {
    if ((uint)size >= (uint)sizes)
      throw new ArgumentOutOfRangeException(nameof(size), "No such chroma motion compensation function.");
    return 8 >> size;
  }

  private static void _NoRndVc1Chroma(int width, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int h, int x, int y, bool avg) {
    var a = (8 - x) * (8 - y);
    var b = x * (8 - y);
    var c = (8 - x) * y;
    var d = x * y;

    for (var i = 0; i < h; ++i) {
      for (var k = 0; k < width; ++k) {
        var s = srcOff + k;
        var v = (a * src[s] + b * src[s + 1] + c * src[s + stride] + d * src[s + stride + 1] + 32 - 4) >> 6;
        dst[dstOff + k] = avg ? (byte)((dst[dstOff + k] + v + 1) >> 1) : (byte)v;
      }
      dstOff += stride;
      srcOff += stride;
    }
  }

  /// <summary>
  /// Bilinear eighth-sample chroma prediction with VC-1's downward rounding, stored: FFmpeg
  /// put_no_rnd_vc1_chroma_pixels_tab[size] (0 put_no_rnd_vc1_chroma_mc8_c, 1 put_no_rnd_vc1_chroma_mc4_c).
  /// </summary>
  /// <param name="size">0 for 8 wide, 1 for 4 wide.</param>
  /// <param name="dst">Destination plane.</param>
  /// <param name="dstOff">Offset of the block in <paramref name="dst"/>.</param>
  /// <param name="src">Reference plane.</param>
  /// <param name="srcOff">Offset of the integer-position sample in <paramref name="src"/>.</param>
  /// <param name="stride">Row distance in both planes.</param>
  /// <param name="h">Number of rows.</param>
  /// <param name="x">Horizontal eighth-sample phase, 0..7.</param>
  /// <param name="y">Vertical eighth-sample phase, 0..7.</param>
  public static void PutNoRndVc1Chroma(int size, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int h, int x, int y)
    => _NoRndVc1Chroma(_ChromaWidth(size, 2), dst, dstOff, src, srcOff, stride, h, x, y, false);

  /// <summary>
  /// Bilinear eighth-sample chroma prediction with VC-1's downward rounding, averaged: FFmpeg
  /// avg_no_rnd_vc1_chroma_pixels_tab[size] (0 avg_no_rnd_vc1_chroma_mc8_c, 1 avg_no_rnd_vc1_chroma_mc4_c).
  /// </summary>
  /// <inheritdoc cref="PutNoRndVc1Chroma(int, byte[], int, byte[], int, int, int, int, int)"/>
  public static void AvgNoRndVc1Chroma(int size, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int h, int x, int y)
    => _NoRndVc1Chroma(_ChromaWidth(size, 2), dst, dstOff, src, srcOff, stride, h, x, y, true);

  /// <summary>The H.264 bilinear chroma interpolator with its three tap-count cases (FFmpeg h264_chroma_mcN, 8 bit).</summary>
  private static void _H264Chroma(int width, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int h, int x, int y, bool avg) {
    var a = (8 - x) * (8 - y);
    var b = x * (8 - y);
    var c = (8 - x) * y;
    var d = x * y;

    if (d != 0) {
      for (var i = 0; i < h; ++i) {
        for (var k = 0; k < width; ++k) {
          var s = srcOff + k;
          _H264ChromaOp(dst, dstOff + k, a * src[s] + b * src[s + 1] + c * src[s + stride] + d * src[s + stride + 1], avg);
        }
        dstOff += stride;
        srcOff += stride;
      }
    } else if (b + c != 0) {
      var e = b + c;
      var step = c != 0 ? stride : 1;
      for (var i = 0; i < h; ++i) {
        for (var k = 0; k < width; ++k)
          _H264ChromaOp(dst, dstOff + k, a * src[srcOff + k] + e * src[srcOff + step + k], avg);
        dstOff += stride;
        srcOff += stride;
      }
    } else {
      for (var i = 0; i < h; ++i) {
        for (var k = 0; k < width; ++k)
          _H264ChromaOp(dst, dstOff + k, a * src[srcOff + k], avg);
        dstOff += stride;
        srcOff += stride;
      }
    }
  }

  private static void _H264ChromaOp(byte[] dst, int index, int b, bool avg)
    => dst[index] = avg ? (byte)((dst[index] + ((b + 32) >> 6) + 1) >> 1) : (byte)((b + 32) >> 6);

  /// <summary>
  /// Bilinear eighth-sample chroma prediction with rounding, stored: FFmpeg put_h264_chroma_pixels_tab[size]
  /// (0 put_h264_chroma_mc8_8_c, 1 put_h264_chroma_mc4_8_c, 2 put_h264_chroma_mc2_8_c).
  /// </summary>
  /// <param name="size">0 for 8 wide, 1 for 4 wide, 2 for 2 wide.</param>
  /// <param name="dst">Destination plane.</param>
  /// <param name="dstOff">Offset of the block in <paramref name="dst"/>.</param>
  /// <param name="src">Reference plane.</param>
  /// <param name="srcOff">Offset of the integer-position sample in <paramref name="src"/>.</param>
  /// <param name="stride">Row distance in both planes.</param>
  /// <param name="h">Number of rows.</param>
  /// <param name="x">Horizontal eighth-sample phase, 0..7.</param>
  /// <param name="y">Vertical eighth-sample phase, 0..7.</param>
  public static void PutH264Chroma(int size, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int h, int x, int y)
    => _H264Chroma(_ChromaWidth(size, 3), dst, dstOff, src, srcOff, stride, h, x, y, false);

  /// <summary>
  /// Bilinear eighth-sample chroma prediction with rounding, averaged: FFmpeg avg_h264_chroma_pixels_tab[size]
  /// (0 avg_h264_chroma_mc8_8_c, 1 avg_h264_chroma_mc4_8_c, 2 avg_h264_chroma_mc2_8_c).
  /// </summary>
  /// <inheritdoc cref="PutH264Chroma(int, byte[], int, byte[], int, int, int, int, int)"/>
  public static void AvgH264Chroma(int size, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int h, int x, int y)
    => _H264Chroma(_ChromaWidth(size, 3), dst, dstOff, src, srcOff, stride, h, x, y, true);

  #endregion

  #region half-sample motion compensation (hpeldsp.c, hpel_template.c, pel_template.c)

  /// <summary>
  /// One half-sample prediction: copy (dxy 0), horizontal (1), vertical (2) or two-dimensional (3) interpolation,
  /// with rounding or the downward no_rnd variant, stored or rounding-averaged into the destination.
  /// </summary>
  /// <remarks>
  /// FFmpeg computes these four bytes at a time (rnd_avg32, no_rnd_avg32 and the split low/high-bits sum of
  /// the xy2 functions); each byte lane of those is exactly the per-sample expression used here.
  /// </remarks>
  private static void _Hpel(int width, int dxy, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int h, bool noRnd, bool avg) {
    for (var j = 0; j < h; ++j) {
      for (var i = 0; i < width; ++i) {
        var s = srcOff + i;
        int v = dxy switch {
          0 => src[s],
          1 => noRnd ? _NoRndAvg(src[s], src[s + 1]) : _RndAvg(src[s], src[s + 1]),
          2 => noRnd ? _NoRndAvg(src[s], src[s + stride]) : _RndAvg(src[s], src[s + stride]),
          _ => (src[s] + src[s + 1] + src[s + stride] + src[s + stride + 1] + (noRnd ? 1 : 2)) >> 2,
        };
        dst[dstOff + i] = avg ? _RndAvg(dst[dstOff + i], v) : (byte)v;
      }
      srcOff += stride;
      dstOff += stride;
    }
  }

  private static int _HpelWidth(int size, int dxy) {
    if ((uint)size > 1 || (uint)dxy > 3)
      throw new ArgumentOutOfRangeException(nameof(size), "No such half-sample motion compensation function.");
    return size == 0 ? 16 : 8;
  }

  /// <summary>
  /// Half-sample prediction with rounding, stored: FFmpeg hdsp.put_pixels_tab[size][dxy] (put_pixels16/8_8_c,
  /// put_pixels16/8_x2_8_c, put_pixels16/8_y2_8_c, put_pixels16/8_xy2_8_c).
  /// </summary>
  /// <param name="size">0 for 16 wide, 1 for 8 wide.</param>
  /// <param name="dxy">Horizontal half-sample flag plus twice the vertical one.</param>
  /// <param name="dst">Destination plane.</param>
  /// <param name="dstOff">Offset of the block in <paramref name="dst"/>.</param>
  /// <param name="src">Reference plane.</param>
  /// <param name="srcOff">Offset of the integer-position sample in <paramref name="src"/>.</param>
  /// <param name="stride">Row distance in both planes.</param>
  /// <param name="h">Number of rows.</param>
  public static void PutPixels(int size, int dxy, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int h)
    => _Hpel(_HpelWidth(size, dxy), dxy, dst, dstOff, src, srcOff, stride, h, false, false);

  /// <summary>
  /// Half-sample prediction with downward rounding, stored: FFmpeg hdsp.put_no_rnd_pixels_tab[size][dxy]
  /// (entry 0 is put_pixels16/8_8_c, then put_no_rnd_pixels16/8_x2/y2/xy2_8_c).
  /// </summary>
  /// <inheritdoc cref="PutPixels(int, int, byte[], int, byte[], int, int, int)"/>
  public static void PutNoRndPixels(int size, int dxy, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int h)
    => _Hpel(_HpelWidth(size, dxy), dxy, dst, dstOff, src, srcOff, stride, h, true, false);

  /// <summary>
  /// Half-sample prediction with rounding, averaged: FFmpeg hdsp.avg_pixels_tab[size][dxy] (avg_pixels16/8_8_c,
  /// avg_pixels16/8_x2_8_c, avg_pixels16/8_y2_8_c, avg_pixels16/8_xy2_8_c).
  /// </summary>
  /// <inheritdoc cref="PutPixels(int, int, byte[], int, byte[], int, int, int)"/>
  public static void AvgPixels(int size, int dxy, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int h)
    => _Hpel(_HpelWidth(size, dxy), dxy, dst, dstOff, src, srcOff, stride, h, false, true);

  /// <summary>
  /// Half-sample prediction with downward rounding, averaged: FFmpeg hdsp.avg_no_rnd_pixels_tab[dxy]. FFmpeg has
  /// this table for 16 wide blocks only, so <paramref name="size"/> must be 0; entry 0 is avg_pixels16_8_c
  /// (a rounding average), entries 1 to 3 avg_no_rnd_pixels16_x2/y2/xy2_8_c.
  /// </summary>
  /// <inheritdoc cref="PutPixels(int, int, byte[], int, byte[], int, int, int)"/>
  public static void AvgNoRndPixels(int size, int dxy, byte[] dst, int dstOff, byte[] src, int srcOff, int stride, int h) {
    if (size != 0)
      throw new ArgumentOutOfRangeException(nameof(size), "The downward-rounding averaging table exists for 16 wide blocks only.");
    _Hpel(_HpelWidth(size, dxy), dxy, dst, dstOff, src, srcOff, stride, h, true, true);
  }

  #endregion

  #region clamped block stores (idctdsp.c)

  /// <summary>Stores an 8x8 block of samples clamped to 0..255 (FFmpeg ff_put_pixels_clamped_c).</summary>
  public static void PutPixelsClamped(short[] block, int off, byte[] dst, int dstOff, int stride) {
    for (var i = 0; i < 8; ++i) {
      for (var k = 0; k < 8; ++k)
        dst[dstOff + k] = _ClipUint8(block[off + k]);
      dstOff += stride;
      off += 8;
    }
  }

  /// <summary>Stores an 8x8 block of signed samples offset by 128 and clamped (FFmpeg put_signed_pixels_clamped_c).</summary>
  public static void PutSignedPixelsClamped(short[] block, int off, byte[] dst, int dstOff, int stride) {
    for (var i = 0; i < 8; ++i) {
      for (var k = 0; k < 8; ++k) {
        int v = block[off + k];
        dst[dstOff + k] = v < -128 ? (byte)0 : v > 127 ? (byte)255 : (byte)(v + 128);
      }
      dstOff += stride;
      off += 8;
    }
  }

  /// <summary>Adds an 8x8 block of residuals to the destination with clamping (FFmpeg ff_add_pixels_clamped_c).</summary>
  public static void AddPixelsClamped(short[] block, int off, byte[] dst, int dstOff, int stride) {
    for (var i = 0; i < 8; ++i) {
      for (var k = 0; k < 8; ++k)
        dst[dstOff + k] = _ClipUint8(dst[dstOff + k] + block[off + k]);
      dstOff += stride;
      off += 8;
    }
  }

  #endregion

  #region simple IDCT (simple_idct_template.c, simple_idct.c)

  private const int _W1 = 22725;
  private const int _W2 = 21407;
  private const int _W3 = 19266;
  private const int _W4 = 16383;
  private const int _W5 = 12873;
  private const int _W6 = 8867;
  private const int _W7 = 4520;
  private const int _ROW_SHIFT = 11;
  private const int _COL_SHIFT = 20;
  private const int _DC_SHIFT = 3;

  /// <summary>One row of the 8-bit simple IDCT with its DC-only shortcut (FFmpeg idctRowCondDC_int16_8bit).</summary>
  private static void _IdctRowCondDc(Span<short> row) {
    if (row[1] == 0 && row[2] == 0 && row[3] == 0 && row[4] == 0 && row[5] == 0 && row[6] == 0 && row[7] == 0) {
      var temp = (short)((row[0] * (1 << _DC_SHIFT)) & 0xffff);
      row.Fill(temp);
      return;
    }

    var a0 = (_W4 * row[0]) + (1 << (_ROW_SHIFT - 1));
    var a1 = a0;
    var a2 = a0;
    var a3 = a0;

    a0 += _W2 * row[2];
    a1 += _W6 * row[2];
    a2 -= _W6 * row[2];
    a3 -= _W2 * row[2];

    var b0 = _W1 * row[1] + _W3 * row[3];
    var b1 = _W3 * row[1] + -_W7 * row[3];
    var b2 = _W5 * row[1] + -_W1 * row[3];
    var b3 = _W7 * row[1] + -_W5 * row[3];

    if (row[4] != 0 || row[5] != 0 || row[6] != 0 || row[7] != 0) {
      a0 += _W4 * row[4] + _W6 * row[6];
      a1 += -_W4 * row[4] - _W2 * row[6];
      a2 += -_W4 * row[4] + _W2 * row[6];
      a3 += _W4 * row[4] - _W6 * row[6];

      b0 += _W5 * row[5];
      b0 += _W7 * row[7];

      b1 += -_W1 * row[5];
      b1 += -_W5 * row[7];

      b2 += _W7 * row[5];
      b2 += _W3 * row[7];

      b3 += _W3 * row[5];
      b3 += -_W1 * row[7];
    }

    row[0] = (short)((a0 + b0) >> _ROW_SHIFT);
    row[7] = (short)((a0 - b0) >> _ROW_SHIFT);
    row[1] = (short)((a1 + b1) >> _ROW_SHIFT);
    row[6] = (short)((a1 - b1) >> _ROW_SHIFT);
    row[2] = (short)((a2 + b2) >> _ROW_SHIFT);
    row[5] = (short)((a2 - b2) >> _ROW_SHIFT);
    row[3] = (short)((a3 + b3) >> _ROW_SHIFT);
    row[4] = (short)((a3 - b3) >> _ROW_SHIFT);
  }

  /// <summary>
  /// The column pass of the simple IDCT before the final shift (FFmpeg IDCT_COLS); fills <paramref name="o"/> with
  /// <c>a0+b0, a1+b1, a2+b2, a3+b3, a3-b3, a2-b2, a1-b1, a0-b0</c>.
  /// </summary>
  private static void _IdctCols(ReadOnlySpan<short> col, int off, Span<int> o) {
    var a0 = _W4 * (col[off] + ((1 << (_COL_SHIFT - 1)) / _W4));
    var a1 = a0;
    var a2 = a0;
    var a3 = a0;

    a0 += _W2 * col[off + 8 * 2];
    a1 += _W6 * col[off + 8 * 2];
    a2 += -_W6 * col[off + 8 * 2];
    a3 += -_W2 * col[off + 8 * 2];

    var b0 = _W1 * col[off + 8 * 1];
    var b1 = _W3 * col[off + 8 * 1];
    var b2 = _W5 * col[off + 8 * 1];
    var b3 = _W7 * col[off + 8 * 1];

    b0 += _W3 * col[off + 8 * 3];
    b1 += -_W7 * col[off + 8 * 3];
    b2 += -_W1 * col[off + 8 * 3];
    b3 += -_W5 * col[off + 8 * 3];

    if (col[off + 8 * 4] != 0) {
      a0 += _W4 * col[off + 8 * 4];
      a1 += -_W4 * col[off + 8 * 4];
      a2 += -_W4 * col[off + 8 * 4];
      a3 += _W4 * col[off + 8 * 4];
    }

    if (col[off + 8 * 5] != 0) {
      b0 += _W5 * col[off + 8 * 5];
      b1 += -_W1 * col[off + 8 * 5];
      b2 += _W7 * col[off + 8 * 5];
      b3 += _W3 * col[off + 8 * 5];
    }

    if (col[off + 8 * 6] != 0) {
      a0 += _W6 * col[off + 8 * 6];
      a1 += -_W2 * col[off + 8 * 6];
      a2 += _W2 * col[off + 8 * 6];
      a3 += -_W6 * col[off + 8 * 6];
    }

    if (col[off + 8 * 7] != 0) {
      b0 += _W7 * col[off + 8 * 7];
      b1 += -_W5 * col[off + 8 * 7];
      b2 += _W3 * col[off + 8 * 7];
      b3 += -_W1 * col[off + 8 * 7];
    }

    o[0] = a0 + b0;
    o[1] = a1 + b1;
    o[2] = a2 + b2;
    o[3] = a3 + b3;
    o[4] = a3 - b3;
    o[5] = a2 - b2;
    o[6] = a1 - b1;
    o[7] = a0 - b0;
  }

  /// <summary>Adds one column of the simple IDCT to the destination (FFmpeg idctSparseColAdd_int16_8bit).</summary>
  private static void _IdctSparseColAdd(byte[] dest, int destOff, int stride, ReadOnlySpan<short> col, int off) {
    Span<int> o = stackalloc int[8];
    _IdctCols(col, off, o);
    for (var k = 0; k < 8; ++k) {
      dest[destOff] = _ClipUint8(dest[destOff] + (o[k] >> _COL_SHIFT));
      destOff += stride;
    }
  }

  /// <summary>
  /// The in-place 8-bit simple IDCT of an 8x8 coefficient block (FFmpeg ff_simple_idct_int16_8bit), the
  /// transform FFmpeg substitutes for VC-1's when the IDCT algorithm is forced to the simple one.
  /// </summary>
  public static void SimpleIdctInt16(short[] block, int off) {
    var blk = block.AsSpan(off);
    Span<int> o = stackalloc int[8];
    for (var i = 0; i < 8; ++i)
      _IdctRowCondDc(blk.Slice(i * 8, 8));

    for (var i = 0; i < 8; ++i) {
      _IdctCols(blk, i, o);
      for (var k = 0; k < 8; ++k)
        blk[i + 8 * k] = (short)(o[k] >> _COL_SHIFT);
    }
  }

  /// <summary>Adds the 8-bit simple IDCT of an 8x8 block to the destination (FFmpeg ff_simple_idct_add_int16_8bit).</summary>
  public static void SimpleIdctAddInt16(byte[] dest, int destOff, int stride, short[] block, int off) {
    var blk = block.AsSpan(off);
    for (var i = 0; i < 8; ++i)
      _IdctRowCondDc(blk.Slice(i * 8, 8));

    for (var i = 0; i < 8; ++i)
      _IdctSparseColAdd(dest, destOff + i, stride, blk, i);
  }

  // The WMV2 4-point transforms of simple_idct.c: C_FIX(x) = (int)(x * sqrt(2) * (1 << 12) + 0.5),
  // R_FIX(x) = (int)(x * sqrt(2) * (1 << 15) + 0.5).
  private const int _C1 = 3784;
  private const int _C2 = 1567;
  private const int _C3 = 2896;
  private const int _C_SHIFT = 4 + 1 + 12;
  private const int _R1 = 30274;
  private const int _R2 = 12540;
  private const int _R3 = 23170;
  private const int _R_SHIFT = 11;

  /// <summary>Adds a 4-point column transform to the destination (FFmpeg idct4col_add in simple_idct.c).</summary>
  private static void _Idct4ColAdd(byte[] dest, int destOff, int stride, ReadOnlySpan<short> col, int off) {
    int a0 = col[off + 8 * 0];
    int a1 = col[off + 8 * 1];
    int a2 = col[off + 8 * 2];
    int a3 = col[off + 8 * 3];
    var c0 = (a0 + a2) * _C3 + (1 << (_C_SHIFT - 1));
    var c2 = (a0 - a2) * _C3 + (1 << (_C_SHIFT - 1));
    var c1 = a1 * _C1 + a3 * _C2;
    var c3 = a1 * _C2 - a3 * _C1;
    dest[destOff] = _ClipUint8(dest[destOff] + ((c0 + c1) >> _C_SHIFT));
    destOff += stride;
    dest[destOff] = _ClipUint8(dest[destOff] + ((c2 + c3) >> _C_SHIFT));
    destOff += stride;
    dest[destOff] = _ClipUint8(dest[destOff] + ((c2 - c3) >> _C_SHIFT));
    destOff += stride;
    dest[destOff] = _ClipUint8(dest[destOff] + ((c0 - c1) >> _C_SHIFT));
  }

  /// <summary>The in-place 4-point row transform (FFmpeg idct4row in simple_idct.c).</summary>
  private static void _Idct4Row(Span<short> row) {
    int a0 = row[0];
    int a1 = row[1];
    int a2 = row[2];
    int a3 = row[3];
    var c0 = unchecked((uint)((a0 + a2) * _R3 + (1 << (_R_SHIFT - 1))));
    var c2 = unchecked((uint)((a0 - a2) * _R3 + (1 << (_R_SHIFT - 1))));
    var c1 = unchecked((uint)(a1 * _R1 + a3 * _R2));
    var c3 = unchecked((uint)(a1 * _R2 - a3 * _R1));
    row[0] = unchecked((short)((c0 + c1) >> _R_SHIFT));
    row[1] = unchecked((short)((c2 + c3) >> _R_SHIFT));
    row[2] = unchecked((short)((c2 - c3) >> _R_SHIFT));
    row[3] = unchecked((short)((c0 - c1) >> _R_SHIFT));
  }

  /// <summary>Adds the simple IDCT of an 8 wide, 4 high block (FFmpeg ff_simple_idct84_add).</summary>
  public static void SimpleIdct84Add(byte[] dest, int destOff, int stride, short[] block, int off) {
    var blk = block.AsSpan(off);
    for (var i = 0; i < 4; ++i)
      _IdctRowCondDc(blk.Slice(i * 8, 8));

    for (var i = 0; i < 8; ++i)
      _Idct4ColAdd(dest, destOff + i, stride, blk, i);
  }

  /// <summary>Adds the simple IDCT of a 4 wide, 8 high block (FFmpeg ff_simple_idct48_add).</summary>
  public static void SimpleIdct48Add(byte[] dest, int destOff, int stride, short[] block, int off) {
    var blk = block.AsSpan(off);
    for (var i = 0; i < 8; ++i)
      _Idct4Row(blk.Slice(i * 8, 4));

    for (var i = 0; i < 4; ++i)
      _IdctSparseColAdd(dest, destOff + i, stride, blk, i);
  }

  /// <summary>Adds the simple IDCT of a 4x4 block (FFmpeg ff_simple_idct44_add).</summary>
  public static void SimpleIdct44Add(byte[] dest, int destOff, int stride, short[] block, int off) {
    var blk = block.AsSpan(off, 28);
    for (var i = 0; i < 4; ++i)
      _Idct4Row(blk.Slice(i * 8, 4));

    for (var i = 0; i < 4; ++i)
      _Idct4ColAdd(dest, destOff + i, stride, blk, i);
  }

  #endregion

  #region edge emulation (videodsp_template.c)

  /// <summary>
  /// Copies a block_w x block_h area of a plane to a buffer, replicating the plane's edge samples for the parts
  /// that lie outside the w x h picture (FFmpeg emulated_edge_mc_8).
  /// </summary>
  /// <param name="dst">The buffer written.</param>
  /// <param name="dstOff">Offset of the block's top-left sample in <paramref name="dst"/>.</param>
  /// <param name="src">The plane read.</param>
  /// <param name="srcOff">Offset in <paramref name="src"/> of the sample at (<paramref name="srcX"/>, <paramref name="srcY"/>); may lie outside the array.</param>
  /// <param name="dstLinesize">Row distance in <paramref name="dst"/>.</param>
  /// <param name="srcLinesize">Row distance in <paramref name="src"/>.</param>
  /// <param name="blockW">Block width.</param>
  /// <param name="blockH">Block height.</param>
  /// <param name="srcX">Horizontal position of the block in the picture.</param>
  /// <param name="srcY">Vertical position of the block in the picture.</param>
  /// <param name="w">Picture width.</param>
  /// <param name="h">Picture height.</param>
  public static void EmulatedEdgeMc(byte[] dst, int dstOff, byte[] src, int srcOff, int dstLinesize, int srcLinesize,
    int blockW, int blockH, int srcX, int srcY, int w, int h) {
    if (w == 0 || h == 0)
      return;

    if (srcY >= h) {
      srcOff -= srcY * srcLinesize;
      srcOff += (h - 1) * srcLinesize;
      srcY = h - 1;
    } else if (srcY <= -blockH) {
      srcOff -= srcY * srcLinesize;
      srcOff += (1 - blockH) * srcLinesize;
      srcY = 1 - blockH;
    }
    if (srcX >= w) {
      srcOff -= 1 + srcX - w;
      srcX = w - 1;
    } else if (srcX <= -blockW) {
      srcOff += 1 - blockW - srcX;
      srcX = 1 - blockW;
    }

    var startY = Math.Max(0, -srcY);
    var startX = Math.Max(0, -srcX);
    var endY = Math.Min(blockH, h - srcY);
    var endX = Math.Min(blockW, w - srcX);

    var width = endX - startX;
    srcOff += startY * srcLinesize + startX;
    dstOff += startX;

    // top
    int y;
    for (y = 0; y < startY; ++y) {
      Buffer.BlockCopy(src, srcOff, dst, dstOff, width);
      dstOff += dstLinesize;
    }

    // copy existing part
    for (; y < endY; ++y) {
      Buffer.BlockCopy(src, srcOff, dst, dstOff, width);
      srcOff += srcLinesize;
      dstOff += dstLinesize;
    }

    // bottom
    srcOff -= srcLinesize;
    for (; y < blockH; ++y) {
      Buffer.BlockCopy(src, srcOff, dst, dstOff, width);
      dstOff += dstLinesize;
    }

    dstOff -= blockH * dstLinesize + startX;
    while (blockH-- != 0) {
      // left
      for (var x = 0; x < startX; ++x)
        dst[dstOff + x] = dst[dstOff + startX];

      // right
      for (var x = endX; x < blockW; ++x)
        dst[dstOff + x] = dst[dstOff + endX - 1];
      dstOff += dstLinesize;
    }
  }

  #endregion
}
