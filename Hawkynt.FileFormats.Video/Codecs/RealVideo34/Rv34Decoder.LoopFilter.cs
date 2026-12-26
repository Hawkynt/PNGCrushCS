using System;

namespace FileFormat.Codecs.RealVideo34;

internal sealed partial class Rv34Decoder {

  // ---------------------------------------------------------------- RealVideo 3 (rv30.c)

  private static void _Rv30WeakFilter(byte[] p, int at, int step, int stride, int limit) {
    for (var i = 0; i < 4; ++i, at += stride) {
      var diff = ((p[at - 2 * step] - p[at + step]) - (p[at - step] - p[at]) * 4) >> 3;
      diff = Math.Clamp(diff, -limit, limit);
      p[at - step] = Rv34Dsp.Clip(p[at - step] + diff);
      p[at] = Rv34Dsp.Clip(p[at] - diff);
    }
  }

  private void _Rv30LoopFilter(Rv34Picture picture) {
    for (var row = 0; row < this._mbHeight; ++row)
      this._Rv30LoopFilterRow(picture, row);
  }

  /// <summary><c>rv30_loop_filter</c> for one macroblock row: vertical edges first, then horizontal ones.</summary>
  private void _Rv30LoopFilterRow(Rv34Picture picture, int row) {
    var limits = Rv30Tables.LoopFiltLim;
    var mbw = this._mbWidth;
    var coefs = this._deblockCoefs;
    var cbpChroma = this._cbpChroma;
    var mbPos = row * mbw;

    for (var mbX = 0; mbX < mbw; ++mbX) {
      var type = picture.MbType[mbPos + mbX];
      if (Rv34MbFlags.IsIntra(type) || (type & Rv34MbFlags.SeparateDc) != 0)
        coefs[mbPos + mbX] = 0xFFFF;
      if (Rv34MbFlags.IsIntra(type))
        cbpChroma[mbPos + mbX] = 0xFF;
    }

    int leftLim = 0, topLim = 0;
    for (var mbX = 0; mbX < mbw; ++mbX) {
      var pos = mbPos + mbX;
      var curLim = limits[picture.Qscale[pos]];
      if (mbX != 0)
        leftLim = limits[picture.Qscale[pos - 1]];
      for (var j = 0; j < 16; j += 4) {
        var y = picture.LumaOrigin + mbX * 16 + (row * 16 + j) * picture.LumaStride + (mbX == 0 ? 4 : 0);
        for (var i = mbX == 0 ? 1 : 0; i < 4; ++i, y += 4) {
          var ij = i + j;
          var lim = 0;
          if ((coefs[pos] & (1 << ij)) != 0)
            lim = curLim;
          else if (i == 0 && (coefs[pos - 1] & (1 << (ij + 3))) != 0)
            lim = leftLim;
          else if (i != 0 && (coefs[pos] & (1 << (ij - 1))) != 0)
            lim = curLim;
          if (lim != 0)
            _Rv30WeakFilter(picture.Luma, y, 1, picture.LumaStride, lim);
        }
      }

      for (var k = 0; k < 2; ++k) {
        var plane = k == 0 ? picture.Cb : picture.Cr;
        var curCbp = (cbpChroma[pos] >> (k * 4)) & 0xF;
        var leftCbp = mbX != 0 ? (cbpChroma[pos - 1] >> (k * 4)) & 0xF : 0;
        for (var j = 0; j < 8; j += 4) {
          var c = picture.ChromaOrigin + mbX * 8 + (row * 8 + j) * picture.ChromaStride + (mbX == 0 ? 4 : 0);
          for (var i = mbX == 0 ? 1 : 0; i < 2; ++i, c += 4) {
            var ij = i + (j >> 1);
            var lim = 0;
            if ((curCbp & (1 << ij)) != 0)
              lim = curLim;
            else if (i == 0 && (leftCbp & (1 << (ij + 1))) != 0)
              lim = leftLim;
            else if (i != 0 && (curCbp & (1 << (ij - 1))) != 0)
              lim = curLim;
            if (lim != 0)
              _Rv30WeakFilter(plane, c, 1, picture.ChromaStride, lim);
          }
        }
      }
    }

    for (var mbX = 0; mbX < mbw; ++mbX) {
      var pos = mbPos + mbX;
      var curLim = limits[picture.Qscale[pos]];
      if (row != 0)
        topLim = limits[picture.Qscale[pos - mbw]];
      for (var j = row == 0 ? 4 : 0; j < 16; j += 4) {
        var y = picture.LumaOrigin + mbX * 16 + (row * 16 + j) * picture.LumaStride;
        for (var i = 0; i < 4; ++i, y += 4) {
          var ij = i + j;
          var lim = 0;
          if ((coefs[pos] & (1 << ij)) != 0)
            lim = curLim;
          else if (j == 0 && (coefs[pos - mbw] & (1 << (ij + 12))) != 0)
            lim = topLim;
          else if (j != 0 && (coefs[pos] & (1 << (ij - 4))) != 0)
            lim = curLim;
          if (lim != 0)
            _Rv30WeakFilter(picture.Luma, y, picture.LumaStride, 1, lim);
        }
      }

      for (var k = 0; k < 2; ++k) {
        var plane = k == 0 ? picture.Cb : picture.Cr;
        var curCbp = (cbpChroma[pos] >> (k * 4)) & 0xF;
        var topCbp = row != 0 ? (cbpChroma[pos - mbw] >> (k * 4)) & 0xF : 0;
        for (var j = row == 0 ? 4 : 0; j < 8; j += 4) {
          var c = picture.ChromaOrigin + mbX * 8 + (row * 8 + j) * picture.ChromaStride;
          for (var i = 0; i < 2; ++i, c += 4) {
            var ij = i + (j >> 1);
            var lim = 0;
            // FFmpeg tests the whole chroma pattern here, not the plane's nibble; kept as it is.
            if ((cbpChroma[pos] & (1 << ij)) != 0)
              lim = curLim;
            else if (j == 0 && (topCbp & (1 << (ij + 2))) != 0)
              lim = topLim;
            else if (j != 0 && (curCbp & (1 << (ij - 2))) != 0)
              lim = curLim;
            if (lim != 0)
              _Rv30WeakFilter(plane, c, picture.ChromaStride, 1, lim);
          }
        }
      }
    }
  }

  // ---------------------------------------------------------------- RealVideo 4 (rv40.c, rv40dsp.c)

  private static ReadOnlySpan<byte> _DitherLeft => [
    0x40, 0x50, 0x20, 0x60, 0x30, 0x50, 0x40, 0x30,
    0x50, 0x40, 0x50, 0x30, 0x60, 0x20, 0x50, 0x40,
  ];

  private static ReadOnlySpan<byte> _DitherRight => [
    0x40, 0x30, 0x60, 0x20, 0x50, 0x30, 0x30, 0x40,
    0x40, 0x40, 0x50, 0x30, 0x20, 0x60, 0x30, 0x40,
  ];

  private const int _MASK_CUR = 0x0001;
  private const int _MASK_RIGHT = 0x0008;
  private const int _MASK_BOTTOM = 0x0010;
  private const int _MASK_TOP = 0x1000;
  private const int _MASK_Y_TOP_ROW = 0x000F;
  private const int _MASK_Y_LAST_ROW = 0xF000;
  private const int _MASK_Y_LEFT_COL = 0x1111;
  private const int _MASK_Y_RIGHT_COL = 0x8888;
  private const int _MASK_C_TOP_ROW = 0x0003;
  private const int _MASK_C_LAST_ROW = 0x000C;
  private const int _MASK_C_LEFT_COL = 0x0005;
  private const int _MASK_C_RIGHT_COL = 0x000A;

  private const int _POS_CUR = 0;
  private const int _POS_TOP = 1;
  private const int _POS_LEFT = 2;
  private const int _POS_BOTTOM = 3;

  private static void _Rv40WeakFilter(
    byte[] p, int at, int step, int stride, bool filterP1, bool filterQ1, int alpha, int beta, int limP0Q0, int limQ1, int limP1) {
    for (var i = 0; i < 4; ++i, at += stride) {
      var diffP1P0 = p[at - 2 * step] - p[at - step];
      var diffQ1Q0 = p[at + step] - p[at];
      var diffP1P2 = p[at - 2 * step] - p[at - 3 * step];
      var diffQ1Q2 = p[at + step] - p[at + 2 * step];

      var t = p[at] - p[at - step];
      if (t == 0)
        continue;

      var u = (alpha * Math.Abs(t)) >> 7;
      if (u > 3 - (filterP1 && filterQ1 ? 1 : 0))
        continue;

      t <<= 2;
      if (filterP1 && filterQ1)
        t += p[at - 2 * step] - p[at + step];

      var diff = Math.Clamp((t + 4) >> 3, -limP0Q0, limP0Q0);
      p[at - step] = Rv34Dsp.Clip(p[at - step] + diff);
      p[at] = Rv34Dsp.Clip(p[at] - diff);

      if (filterP1 && Math.Abs(diffP1P2) <= beta) {
        t = (diffP1P0 + diffP1P2 - diff) >> 1;
        p[at - 2 * step] = Rv34Dsp.Clip(p[at - 2 * step] - Math.Clamp(t, -limP1, limP1));
      }

      if (filterQ1 && Math.Abs(diffQ1Q2) <= beta) {
        t = (diffQ1Q0 + diffQ1Q2 + diff) >> 1;
        p[at + step] = Rv34Dsp.Clip(p[at + step] - Math.Clamp(t, -limQ1, limQ1));
      }
    }
  }

  private static void _Rv40StrongFilter(byte[] p, int at, int step, int stride, int alpha, int lims, int dmode, bool chroma) {
    for (var i = 0; i < 4; ++i, at += stride) {
      var t = p[at] - p[at - step];
      if (t == 0)
        continue;

      var sflag = (alpha * Math.Abs(t)) >> 7;
      if (sflag > 1)
        continue;

      var p0 = (25 * p[at - 3 * step] + 26 * p[at - 2 * step] + 26 * p[at - step]
                + 26 * p[at] + 25 * p[at + step] + _DitherLeft[dmode + i]) >> 7;
      var q0 = (25 * p[at - 2 * step] + 26 * p[at - step] + 26 * p[at]
                + 26 * p[at + step] + 25 * p[at + 2 * step] + _DitherRight[dmode + i]) >> 7;
      if (sflag != 0) {
        p0 = Math.Clamp(p0, p[at - step] - lims, p[at - step] + lims);
        q0 = Math.Clamp(q0, p[at] - lims, p[at] + lims);
      }

      var p1 = (25 * p[at - 4 * step] + 26 * p[at - 3 * step] + 26 * p[at - 2 * step] + 26 * p0
                + 25 * p[at] + _DitherLeft[dmode + i]) >> 7;
      var q1 = (25 * p[at - step] + 26 * q0 + 26 * p[at + step] + 26 * p[at + 2 * step]
                + 25 * p[at + 3 * step] + _DitherRight[dmode + i]) >> 7;
      if (sflag != 0) {
        p1 = Math.Clamp(p1, p[at - 2 * step] - lims, p[at - 2 * step] + lims);
        q1 = Math.Clamp(q1, p[at + step] - lims, p[at + step] + lims);
      }

      p[at - 2 * step] = (byte)p1;
      p[at - step] = (byte)p0;
      p[at] = (byte)q0;
      p[at + step] = (byte)q1;

      if (!chroma) {
        p[at - 3 * step] = (byte)((25 * p[at - step] + 26 * p[at - 2 * step] + 51 * p[at - 3 * step] + 26 * p[at - 4 * step] + 64) >> 7);
        p[at + 2 * step] = (byte)((25 * p[at] + 26 * p[at + step] + 51 * p[at + 2 * step] + 26 * p[at + 3 * step] + 64) >> 7);
      }
    }
  }

  private static bool _Rv40Strength(byte[] p, int at, int step, int stride, int beta, int beta2, bool edge, out bool p1, out bool q1) {
    int sumP1P0 = 0, sumQ1Q0 = 0, sumP1P2 = 0, sumQ1Q2 = 0;
    for (int i = 0, s = at; i < 4; ++i, s += stride) {
      sumP1P0 += p[s - 2 * step] - p[s - step];
      sumQ1Q0 += p[s + step] - p[s];
    }

    p1 = Math.Abs(sumP1P0) < beta << 2;
    q1 = Math.Abs(sumQ1Q0) < beta << 2;
    if (!p1 && !q1)
      return false;
    if (!edge)
      return false;

    for (int i = 0, s = at; i < 4; ++i, s += stride) {
      sumP1P2 += p[s - 2 * step] - p[s - 3 * step];
      sumQ1Q2 += p[s + step] - p[s + 2 * step];
    }

    return p1 && Math.Abs(sumP1P2) < beta2 && q1 && Math.Abs(sumQ1Q2) < beta2;
  }

  /// <summary><c>rv40_adaptive_loop_filter</c>; <paramref name="vertical"/> is FFmpeg's <c>dir</c> 1 (a vertical edge).</summary>
  private static void _Rv40AdaptiveFilter(
    byte[] p, int at, int stride, int dmode, int limQ1, int limP1, int alpha, int beta, int beta2, bool chroma, bool edge, bool vertical) {
    var step = vertical ? 1 : stride;
    var along = vertical ? stride : 1;
    var strong = _Rv40Strength(p, at, step, along, beta, beta2, edge, out var filterP1, out var filterQ1);
    var lims = (filterP1 ? 1 : 0) + (filterQ1 ? 1 : 0) + ((limQ1 + limP1) >> 1) + 1;

    if (strong)
      _Rv40StrongFilter(p, at, step, along, alpha, lims, dmode, chroma);
    else if (filterP1 && filterQ1)
      _Rv40WeakFilter(p, at, step, along, true, true, alpha, beta, lims, limQ1, limP1);
    else if (filterP1 || filterQ1)
      _Rv40WeakFilter(p, at, step, along, filterP1, filterQ1, alpha, beta, lims >> 1, limQ1 >> 1, limP1 >> 1);
  }

  private void _Rv40LoopFilter(Rv34Picture picture) {
    for (var row = 0; row < this._mbHeight; ++row)
      this._Rv40LoopFilterRow(picture, row);
  }

  /// <summary><c>rv40_loop_filter</c> for one macroblock row.</summary>
  private void _Rv40LoopFilterRow(Rv34Picture picture, int row) {
    var mbw = this._mbWidth;
    var coefs = this._deblockCoefs;
    var cbpLuma = this._cbpLuma;
    var cbpChroma = this._cbpChroma;
    var mbPos = row * mbw;

    for (var mbX = 0; mbX < mbw; ++mbX) {
      var type = picture.MbType[mbPos + mbX];
      if (Rv34MbFlags.IsIntra(type) || (type & Rv34MbFlags.SeparateDc) != 0)
        cbpLuma[mbPos + mbX] = coefs[mbPos + mbX] = 0xFFFF;
      if (Rv34MbFlags.IsIntra(type))
        cbpChroma[mbPos + mbX] = 0xFF;
    }

    Span<int> mvmasks = stackalloc int[4];
    Span<int> mbType = stackalloc int[4];
    Span<bool> strongMb = stackalloc bool[4];
    Span<int> clip = stackalloc int[4];
    Span<int> cbp = stackalloc int[4];
    Span<int> uvcbp = stackalloc int[8];
    Span<int> cToDeblock = stackalloc int[2];
    Span<int> cVDeblock = stackalloc int[2];
    Span<int> cHDeblock = stackalloc int[2];
    ReadOnlySpan<int> offsX = [0, 0, -1, 0];
    ReadOnlySpan<int> offsY = [0, -1, 0, 1];
    var small = this._width * this._height <= 176 * 144;
    var ls = picture.LumaStride;
    var cs = picture.ChromaStride;

    for (var mbX = 0; mbX < mbw; ++mbX) {
      var pos0 = mbPos + mbX;
      var q = picture.Qscale[pos0];
      int alpha = Rv40Tables.AlphaTab[q];
      int beta = Rv40Tables.BetaTab[q];
      var betaY = beta * 3;
      var betaC = beta * 3;
      if (small)
        betaY += beta;

      for (var i = 0; i < 4; ++i) {
        var available = i switch {
          0 => true,
          1 => row != 0,
          2 => mbX != 0,
          _ => row < this._mbHeight - 1,
        };
        if (available) {
          var pos = pos0 + offsX[i] + offsY[i] * mbw;
          mvmasks[i] = coefs[pos];
          mbType[i] = picture.MbType[pos];
          cbp[i] = cbpLuma[pos];
          uvcbp[i * 2] = cbpChroma[pos] & 0xF;
          uvcbp[i * 2 + 1] = cbpChroma[pos] >> 4;
        } else {
          mvmasks[i] = 0;
          mbType[i] = mbType[0];
          cbp[i] = 0;
          uvcbp[i * 2] = uvcbp[i * 2 + 1] = 0;
        }

        strongMb[i] = Rv34MbFlags.IsIntra(mbType[i]) || (mbType[i] & Rv34MbFlags.SeparateDc) != 0;
        clip[i] = Rv40Tables.FilterClipTbl[(strongMb[i] ? 2 : 1) * 32 + q];
      }

      var yToDeblock = mvmasks[_POS_CUR] | (mvmasks[_POS_BOTTOM] << 16);
      var yHDeblock = yToDeblock
                      | ((cbp[_POS_CUR] << 4) & ~_MASK_Y_TOP_ROW)
                      | ((cbp[_POS_TOP] & _MASK_Y_LAST_ROW) >> 12);
      var yVDeblock = yToDeblock
                      | ((cbp[_POS_CUR] << 1) & ~_MASK_Y_LEFT_COL)
                      | ((cbp[_POS_LEFT] & _MASK_Y_RIGHT_COL) >> 3);
      if (mbX == 0)
        yVDeblock &= ~_MASK_Y_LEFT_COL;
      if (row == 0)
        yHDeblock &= ~_MASK_Y_TOP_ROW;
      var strongCurOrBottom = strongMb[_POS_CUR] || strongMb[_POS_BOTTOM];
      if (row == this._mbHeight - 1 || strongCurOrBottom)
        yHDeblock &= ~(_MASK_Y_TOP_ROW << 16);

      for (var i = 0; i < 2; ++i) {
        cToDeblock[i] = (uvcbp[_POS_BOTTOM * 2 + i] << 4) | uvcbp[_POS_CUR * 2 + i];
        cVDeblock[i] = cToDeblock[i]
                       | ((uvcbp[_POS_CUR * 2 + i] << 1) & ~_MASK_C_LEFT_COL)
                       | ((uvcbp[_POS_LEFT * 2 + i] & _MASK_C_RIGHT_COL) >> 1);
        cHDeblock[i] = cToDeblock[i]
                       | ((uvcbp[_POS_TOP * 2 + i] & _MASK_C_LAST_ROW) >> 2)
                       | (uvcbp[_POS_CUR * 2 + i] << 2);
        if (mbX == 0)
          cVDeblock[i] &= ~_MASK_C_LEFT_COL;
        if (row == 0)
          cHDeblock[i] &= ~_MASK_C_TOP_ROW;
        if (row == this._mbHeight - 1 || strongCurOrBottom)
          cHDeblock[i] &= ~(_MASK_C_TOP_ROW << 4);
      }

      var strongCurOrLeft = strongMb[_POS_CUR] || strongMb[_POS_LEFT];
      var strongCurOrTop = strongMb[_POS_CUR] || strongMb[_POS_TOP];

      for (var j = 0; j < 16; j += 4) {
        var y = picture.LumaOrigin + mbX * 16 + (row * 16 + j) * ls;
        for (var i = 0; i < 4; ++i, y += 4) {
          var ij = i + j;
          var clipCur = (yToDeblock & (_MASK_CUR << ij)) != 0 ? clip[_POS_CUR] : 0;
          var dither = j != 0 ? ij : i * 4;

          if ((yHDeblock & (_MASK_BOTTOM << ij)) != 0)
            _Rv40AdaptiveFilter(picture.Luma, y + 4 * ls, ls, dither,
              (yToDeblock & (_MASK_BOTTOM << ij)) != 0 ? clip[_POS_CUR] : 0,
              clipCur, alpha, beta, betaY, false, false, false);

          int clipLeft;
          if ((yVDeblock & (_MASK_CUR << ij)) != 0 && (i != 0 || !strongCurOrLeft)) {
            clipLeft = i == 0
              ? ((mvmasks[_POS_LEFT] & (_MASK_RIGHT << j)) != 0 ? clip[_POS_LEFT] : 0)
              : ((yToDeblock & (_MASK_CUR << (ij - 1))) != 0 ? clip[_POS_CUR] : 0);
            _Rv40AdaptiveFilter(picture.Luma, y, ls, dither, clipCur, clipLeft, alpha, beta, betaY, false, false, true);
          }

          if (j == 0 && (yHDeblock & (_MASK_CUR << i)) != 0 && strongCurOrTop)
            _Rv40AdaptiveFilter(picture.Luma, y, ls, dither, clipCur,
              (mvmasks[_POS_TOP] & (_MASK_TOP << i)) != 0 ? clip[_POS_TOP] : 0,
              alpha, beta, betaY, false, true, false);

          if ((yVDeblock & (_MASK_CUR << ij)) != 0 && i == 0 && strongCurOrLeft) {
            clipLeft = (mvmasks[_POS_LEFT] & (_MASK_RIGHT << j)) != 0 ? clip[_POS_LEFT] : 0;
            _Rv40AdaptiveFilter(picture.Luma, y, ls, dither, clipCur, clipLeft, alpha, beta, betaY, false, true, true);
          }
        }
      }

      for (var k = 0; k < 2; ++k) {
        var plane = k == 0 ? picture.Cb : picture.Cr;
        for (var j = 0; j < 2; ++j) {
          var c = picture.ChromaOrigin + mbX * 8 + (row * 8 + j * 4) * cs;
          for (var i = 0; i < 2; ++i, c += 4) {
            var ij = i + j * 2;
            var clipCur = (cToDeblock[k] & (_MASK_CUR << ij)) != 0 ? clip[_POS_CUR] : 0;
            if ((cHDeblock[k] & (_MASK_CUR << (ij + 2))) != 0) {
              var clipBottom = (cToDeblock[k] & (_MASK_CUR << (ij + 2))) != 0 ? clip[_POS_CUR] : 0;
              _Rv40AdaptiveFilter(plane, c + 4 * cs, cs, i * 8, clipBottom, clipCur, alpha, beta, betaC, true, false, false);
            }

            int clipLeft;
            if ((cVDeblock[k] & (_MASK_CUR << ij)) != 0 && (i != 0 || !strongCurOrLeft)) {
              clipLeft = i == 0
                ? ((uvcbp[_POS_LEFT * 2 + k] & (_MASK_CUR << (2 * j + 1))) != 0 ? clip[_POS_LEFT] : 0)
                : ((cToDeblock[k] & (_MASK_CUR << (ij - 1))) != 0 ? clip[_POS_CUR] : 0);
              _Rv40AdaptiveFilter(plane, c, cs, j * 8, clipCur, clipLeft, alpha, beta, betaC, true, false, true);
            }

            if (j == 0 && (cHDeblock[k] & (_MASK_CUR << ij)) != 0 && strongCurOrTop) {
              var clipTop = (uvcbp[_POS_TOP * 2 + k] & (_MASK_CUR << (ij + 2))) != 0 ? clip[_POS_TOP] : 0;
              _Rv40AdaptiveFilter(plane, c, cs, i * 8, clipCur, clipTop, alpha, beta, betaC, true, true, false);
            }

            if ((cVDeblock[k] & (_MASK_CUR << ij)) != 0 && i == 0 && strongCurOrLeft) {
              clipLeft = (uvcbp[_POS_LEFT * 2 + k] & (_MASK_CUR << (2 * j + 1))) != 0 ? clip[_POS_LEFT] : 0;
              _Rv40AdaptiveFilter(plane, c, cs, j * 8, clipCur, clipLeft, alpha, beta, betaC, true, true, true);
            }
          }
        }
      }
    }
  }
}
