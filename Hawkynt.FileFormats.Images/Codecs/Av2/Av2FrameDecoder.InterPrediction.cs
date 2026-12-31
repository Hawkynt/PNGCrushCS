using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  /// <summary>7.13.3.1, General.</summary>
  private void _PredictInter(int plane, int x, int y, int w, int h, int candRow, int candCol, int fromBuildTip, bool sub8x8Inter) {
    var isCompound = false;
    var tipSize = 0;
    var useOptflowRefinement = false;
    var useRefinemv = false;
    this._puWidth = w;
    this._puHeight = h;
    var tipPred = this._refFrames[candRow][candCol * 2] == TipFrame;
    if (tipPred) {
      this._predictInterRefFrames[0] = this._closestPast;
      this._predictInterRefFrames[1] = TipWeightingFactor[this._tipGlobalWtdIndex] == 16 ? None : this._closestFuture;
    } else {
      this._predictInterRefFrames[0] = this._refFrames[candRow][candCol * 2];
      this._predictInterRefFrames[1] = fromBuildTip != 0 && this._cwpIdx == 16 ? None : this._refFrames[candRow][candCol * 2 + 1];
    }
    this._blockInterp = this._interpFilters[candRow][candCol];
    var subX = plane > 0 ? this._subsamplingX : 0;
    var subY = plane > 0 ? this._subsamplingY : 0;
    if (sub8x8Inter) {
      isCompound = false;
    } else if (plane > 0 && !tipPred && !(fromBuildTip != 0) && this._IsThin4xnNx4Block()) {
      isCompound = false;
    } else {
      isCompound = this._IsInterRefFrame(this._predictInterRefFrames[1]);
    }
    if (tipPred) {
      this._lumaUseOptflowRefinement = this._opflRefineType != RefineNone && TipWeightingFactor[this._tipGlobalWtdIndex] == CwpEqual && this._OpflAllowedForRefs(this._predictInterRefFrames) && this._enableTipRefinemv;
      if (this._enableTipRefinemv ? (w << subX) == 256 && (h << subY) == 256 : (w << subX) >= 16 && (h << subY) >= 16) {
        tipSize = Block16x16;
        this._lumaUseOptflowRefinement = false;
      } else {
        tipSize = Block8x8;
      }
    } else if (isCompound && this._OpflAllowedForRefs(this._refFrame)) {
      this._lumaUseOptflowRefinement = this._useOptflow;
    } else {
      this._lumaUseOptflowRefinement = false;
    }
    if (tipPred || fromBuildTip != 0) {
      useOptflowRefinement = (plane == 0) && this._lumaUseOptflowRefinement;
    } else {
      useOptflowRefinement = this._lumaUseOptflowRefinement;
    }
    if (tipPred) {
      useRefinemv = this._numFutureRefs > 0 && this._numPastRefs > 0 && this._enableRefinemv && this._enableTipRefinemv;
    } else if (fromBuildTip != 0) {
      useRefinemv = false;
    } else {
      useRefinemv = this._useRefinemv;
    }
    if (plane == 0) {
      if (this._motionMode == Localwarp) {
        this._WarpEstimation(0);
      }
      if (this._motionMode == Localwarp && isCompound) {
        this._WarpEstimation(1);
      }
      if (this._motionMode == Extendwarp) {
        this._ExtendWarpEstimation(this._blockMvs[0]);
      }
    }
    if (tipPred) {
      var sw = BlockWidth[tipSize] >> subX;
      var sh = BlockHeight[tipSize] >> subY;
      for (var i = 0; i < h; i += sh) {
        for (var j = 0; j < w; j += sw) {
          this._PredictTip(plane, x + j, y + i, j, i, sw, sh, this._predictInterRefFrames, useRefinemv, useOptflowRefinement);
        }
      }
    } else if (useRefinemv) {
      var tw = Math.Min(w, 16 >> subX);
      var th = Math.Min(h, 16 >> subY);
      for (var i = 0; i < h; i += th) {
        for (var j = 0; j < w; j += tw) {
          this._PredictRefinemv(plane, x + j, y + i, j, i, tw, th, this._mvs[candRow].AsSpan(candCol * 2, 2), this._predictInterRefFrames, useOptflowRefinement, true, 0);
        }
      }
    } else {
      var mvs = this._mvs[candRow].AsSpan(candCol * 2, 2);
      var useRefArea = fromBuildTip != 0 && plane > 0 && this._enableTipRefinemv && this._numFutureRefs > 0 && this._numPastRefs > 0 && (this._lumaUseOptflowRefinement || this._tipInterpFilter == EighttapSharp);
      if (useRefArea) {
        this._GetRefArea(plane, x, y, w, h, mvs, this._predictInterRefFrames);
      }
      this._PredictBlock(plane, x, y, w, h, 0, 0, mvs, this._predictInterRefFrames, isCompound, 0, useOptflowRefinement, 0, fromBuildTip, useRefArea);
    }
    if (this._useBawp && (plane == 0 || this._useBawpChroma)) {
      this._BlockAdaptiveWeightedPrediction(plane, x, y, w, h, this._blockMvs[0], 0);
    }
    if (plane == 0 && this._useIntrabc && this._morphPred) {
      this._BlockAdaptiveWeightedPrediction(0, x, y, w, h, this._mvs[candRow][candCol * 2], 1);
    }
  }

  /// <summary>7.13.3.2, Predict TIP process.</summary>
  private void _PredictTip(int plane, int x, int y, int j, int i, int w, int h, Span<int> refFrames, bool useRefinemv, bool useOptflowRefinement) {
    var subX = (plane > 0) ? this._subsamplingX : 0;
    var subY = (plane > 0) ? this._subsamplingY : 0;
    var lumaRow = y >> (2 - subY);
    var lumaCol = x >> (2 - subX);
    var candMvs = this._GetTipCand(lumaRow, lumaCol);
    if (useRefinemv) {
      var useSearch = this._enableRefinemv && this._IsRefinemvAllowedReference(refFrames);
      this._PredictRefinemv(plane, x, y, j, i, w, h, candMvs, refFrames, useOptflowRefinement, useSearch, 1);
    } else {
      if (plane == 0) {
        for (var i2 = i; i2 < i + h; i2 += MiSize) {
          for (var j2 = j; j2 < j + w; j2 += MiSize) {
            Copy(candMvs, this._refineMvs[i2 >> 2][j2 >> 2]);
          }
        }
      }
      this._PredictBlock(plane, x, y, w, h, j, i, candMvs, refFrames, refFrames[1] != None, 0, useOptflowRefinement, 1, 0, false);
    }
  }

  /// <summary>7.13.3.3, Predict refine mv process.</summary>
  private void _PredictRefinemv(int plane, int x, int y, int j, int i, int w, int h, Span<Av2Mv> candMvs, Span<int> refFrames, bool useOptflowRefinement, bool useSearch, int tipPred) {
    var useRefArea = false;
    var dx = 0;
    var dy = 0;
    var offsetMvs = new Av2Mv[2];
    if (tipPred != 0) {
      if (plane == 0) {
        useRefArea = useSearch;
      } else {
        useRefArea = (useSearch || this._lumaUseOptflowRefinement);
      }
    } else {
      useRefArea = true;
    }
    if (useRefArea) {
      this._GetRefArea(plane, x, y, w, h, candMvs, refFrames);
    }
    if (plane == 0) {
      if (useSearch) {
        (dx, dy) = this._SearchRefinemv(x, y, w, h, tipPred, candMvs, refFrames);
      } else {
        dx = 0;
        dy = 0;
      }
      offsetMvs = this._OffsetRefinemv(candMvs, dx, dy);
      for (var i2 = i; i2 < i + h; i2 += MiSize) {
        for (var j2 = j; j2 < j + w; j2 += MiSize) {
          Copy(offsetMvs, this._refineMvs[i2 >> 2][j2 >> 2]);
        }
      }
    } else {
      offsetMvs = this._refineMvs[i >> (2 - this._subsamplingY)][j >> (2 - this._subsamplingX)];
    }
    this._PredictBlock(plane, x, y, w, h, j, i, offsetMvs, refFrames, true, 1, useOptflowRefinement, tipPred, 0, useRefArea);
  }

  private void _GetRefArea(int plane, int x, int y, int w, int h, Span<Av2Mv> candMvs, Span<int> refFrames) {
    this._GetRefAreaSingle(plane, x, y, w, h, candMvs, refFrames, 0);
    if (this._IsInterRefFrame(refFrames[1])) {
      this._GetRefAreaSingle(plane, x, y, w, h, candMvs, refFrames, 1);
    }
  }

  /// <summary>7.13.3.5, Get ref area single process.</summary>
  private void _GetRefAreaSingle(int plane, int x, int y, int w, int h, Span<Av2Mv> candMvs, Span<int> refFrames, int refList) {
    var startX = 0L;
    var startY = 0L;
    var stepX = 0L;
    var stepY = 0L;
    var subX = (plane > 0) ? this._subsamplingX : 0;
    var subY = (plane > 0) ? this._subsamplingY : 0;
    var refIdx = this._refFrameIdx[refFrames[refList]];
    (startX, startY, stepX, stepY) = this._MotionVectorScaling(plane, refIdx, x, y, candMvs[refList], 0);
    var lastX = ((this._refMiCols[refIdx] * MiSize) >> subX) - 1;
    var lastY = ((this._refMiRows[refIdx] * MiSize) >> subY) - 1;
    if (w == 4) {
      this._refFirstX[refList] = (int)Clip3((long)0, (long)lastX, (startX >> 10) - 1);
      this._refLastX[refList] = (int)Clip3((long)0, (long)lastX, ((startX + stepX * (w - 1)) >> 10) + 2);
    } else {
      this._refFirstX[refList] = (int)Clip3((long)0, (long)lastX, (startX >> 10) - 3);
      this._refLastX[refList] = (int)Clip3((long)0, (long)lastX, ((startX + stepX * (w - 1)) >> 10) + 4);
    }
    if (h == 4) {
      this._refFirstY[refList] = (int)Clip3((long)0, (long)lastY, (startY >> 10) - 1);
      this._refLastY[refList] = (int)Clip3((long)0, (long)lastY, ((startY + stepY * (h - 1)) >> 10) + 2);
    } else {
      this._refFirstY[refList] = (int)Clip3((long)0, (long)lastY, (startY >> 10) - 3);
      this._refLastY[refList] = (int)Clip3((long)0, (long)lastY, ((startY + stepY * (h - 1)) >> 10) + 4);
    }
  }

  /// <summary>7.13.3.6, Search refine mv process.</summary>
  private (int, int) _SearchRefinemv(int x, int y, int w, int h, int tipPred, Span<Av2Mv> candMvs, Span<int> refFrames) {
    for (var i = 0; i < 2; ++i) {
      for (var comp = 0; comp < 2; ++comp) {
        var t = candMvs[i][comp];
        if (t - 4 * 8 < MvLow + 1 || t + 2 * 8 > MvUpp - 1) {
          return (0, 0);
        }
      }
    }
    x -= 2;
    y -= 2;
    w += 4;
    h += 4;
    var allowCentre = tipPred != 0 || !(this._IsSwitchableRefinemv() != 0);
    var bestDy = 0;
    var bestDx = 0;
    var bestSad = 0;
    var th = (w * h) << 1;
    if (allowCentre) {
      bestSad = this._SadRefinemv(x, y, w, h, 0, 0, candMvs, refFrames);
      bestSad = bestSad - (bestSad >> 3);
      if (bestSad < th) {
        return (0, 0);
      }
    }
    for (var idx = 0; idx < 24; ++idx) {
      var tryDy = RefinemvNeighbors[idx][0];
      var tryDx = RefinemvNeighbors[idx][1];
      var sad = this._SadRefinemv(x, y, w, h, tryDx, tryDy, candMvs, refFrames);
      if ((idx == 0 && !allowCentre) || sad < bestSad) {
        bestDy = tryDy;
        bestDx = tryDx;
        bestSad = sad;
      }
    }
    return (bestDx, bestDy);
  }

  /// <summary>7.13.3.7, Predict block process.</summary>
  private void _PredictBlock(int plane, int x, int y, int w, int h, int j, int i, Span<Av2Mv> mvs, Span<int> refFrames, bool isCompound, int useRefinemv, bool useOptflowRefinement, int tipPred, int fromBuildTip, bool useRefArea) {
    if (plane == 0 && useOptflowRefinement) {
      for (var i2 = 0; i2 < h; i2 += 4) {
        for (var j2 = 0; j2 < w; j2 += 4) {
          for (var list = 0; list < 2; ++list) {
            for (var comp = 0; comp < 2; ++comp) {
              this._opflMvs[(i2 + i) >> 2][(j2 + j) >> 2][list][comp] = mvs[list][comp] * 2;
              this._mvDeltas[(i2 + i) >> 2][((j2 + j) >> 2) * 2 + list][comp] = 0;
            }
          }
        }
      }
    }
    if (plane > 0 && !useOptflowRefinement && this._lumaUseOptflowRefinement && (tipPred != 0 || fromBuildTip != 0) && !useRefArea) {
      this._GetRefArea(plane, x, y, w, h, mvs, refFrames);
      useRefArea = true;
    }
    if (useOptflowRefinement) {
      this._PredictOptflowBlock(plane, x, y, w, h, j, i, mvs, refFrames, useRefinemv, tipPred, fromBuildTip, useRefArea);
    } else if (plane > 0 && this._lumaUseOptflowRefinement && (tipPred != 0 || fromBuildTip != 0)) {
      this._PredictSubblock(plane, x, y, w, h, this._opflMvs[i >> (2 - this._subsamplingY)][j >> (2 - this._subsamplingX)], 1, refFrames, isCompound, useRefinemv, 0, tipPred, fromBuildTip, useRefArea);
    } else {
      this._PredictSubblock(plane, x, y, w, h, mvs, 0, refFrames, isCompound, useRefinemv, 0, tipPred, fromBuildTip, useRefArea);
    }
  }

  /// <summary>7.13.3.8, Predict optflow block process.</summary>
  private void _PredictOptflowBlock(int plane, int x, int y, int w, int h, int j, int i, Span<Av2Mv> mvs, Span<int> refFrames, int useRefinemv, int tipPred, int fromBuildTip, bool useRefArea) {
    if (plane == 0) {
      this._MakeInterPredictions(x, y, w, h, mvs, refFrames, useRefArea);
    }
    if (tipPred != 0 || fromBuildTip != 0) {
      var sad = this._GetSad(w, h, 0) >> (this._bitDepth - 8);
      var sadThresh = this._tipFrameMode == TipFrameAsOutput ? 15 : 6;
      if (sad < sadThresh) {
        this._PredictSubblock(plane, x, y, w, h, mvs, 0, refFrames, true, useRefinemv, 0, tipPred, fromBuildTip, useRefArea);
        return;
      }
    }
    var subX = (plane > 0) ? this._subsamplingX : 0;
    var subY = (plane > 0) ? this._subsamplingY : 0;
    var use4x4 = (!(tipPred != 0) && !(fromBuildTip != 0));
    var lumaN = ((h << subY) <= 8 && (w << subX) <= 8 && use4x4) ? 4 : 8;
    var sw = Math.Max(4, lumaN >> subX);
    var sh = Math.Max(4, lumaN >> subY);
    if (plane == 0) {
      this._GetOptflowBasedMv(j, i, w, h, lumaN, mvs, refFrames);
    }
    if (!useRefArea && tipPred != 0 && useRefinemv != 0) {
      this._GetRefArea(0, x, y, w, h, mvs, refFrames);
      useRefArea = true;
    }
    if (!useRefArea && fromBuildTip != 0) {
      this._GetRefArea(0, x, y, w, h, mvs, refFrames);
      useRefArea = true;
    }
    var setRefArea = !useRefArea && !(fromBuildTip != 0) && (tipPred != 0 || plane > 0 || (sh == 8 && sw == 8));
    for (var i2 = 0; i2 < h; i2 += sh) {
      for (var j2 = 0; j2 < w; j2 += sw) {
        if (setRefArea) {
          this._GetRefArea(plane, x + j2, y + i2, sw, sh, mvs, refFrames);
        }
        for (var refList = 0; refList < 2; ++refList) {
          this._predictOptflowBlockOpflMvs[refList] = this._PrepareOptflowTransl(plane, refList, j + j2, i + i2);
        }
        this._PredictSubblock(plane, x + j2, y + i2, sw, sh, this._predictOptflowBlockOpflMvs, 1, refFrames, true, useRefinemv, 1, tipPred, fromBuildTip, useRefArea || setRefArea);
      }
    }
  }

  /// <summary>7.13.3.9, Get optflow based mv process.</summary>
  private void _GetOptflowBasedMv(int optX, int optY, int w, int h, int n, Span<Av2Mv> mvs, Span<int> refFrames) {
    for (var i = 0; i < 2; ++i) {
      this._getOptflowBasedMvDist[i] = this._GetRelativeDist(this._orderHint, this._orderHints[refFrames[i]]);
    }
    if (this._getOptflowBasedMvDist[0] == 0 || this._getOptflowBasedMvDist[1] == 0) {
      return;
    }
    if (Math.Abs(this._getOptflowBasedMvDist[0]) == Math.Abs(this._getOptflowBasedMvDist[1])) {
      this._getOptflowBasedMvDist[0] = this._getOptflowBasedMvDist[0] < 0 ? -1 : 1;
      this._getOptflowBasedMvDist[1] = this._getOptflowBasedMvDist[1] < 0 ? -1 : 1;
    } else if (Math.Abs(this._getOptflowBasedMvDist[0]) > Math.Abs(this._getOptflowBasedMvDist[1])) {
      this._getOptflowBasedMvDist[0] = this._getOptflowBasedMvDist[0] < 0 ? -2 : 2;
      this._getOptflowBasedMvDist[1] = this._getOptflowBasedMvDist[1] < 0 ? -1 : 1;
    } else {
      this._getOptflowBasedMvDist[0] = this._getOptflowBasedMvDist[0] < 0 ? -1 : 1;
      this._getOptflowBasedMvDist[1] = this._getOptflowBasedMvDist[1] < 0 ? -2 : 2;
    }
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        var src0 = this._Clip1(this._preds[0][i][j]);
        var src1 = this._Clip1(this._preds[1][i][j]);
        this._getOptflowBasedMvTmp[i][j] = Round2Signed(this._getOptflowBasedMvDist[0] * src0 - this._getOptflowBasedMvDist[1] * src1, this._bitDepth - 8);
        this._getOptflowBasedMvPDiff[i][j] = Round2Signed(src0 - src1, this._bitDepth - 8);
      }
    }
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        var jStart = (j >> OpflGradUnitLog2) << OpflGradUnitLog2;
        var jEnd = Math.Min(jStart + OpflGradUnit, w) - 1;
        var iStart = (i >> OpflGradUnitLog2) << OpflGradUnitLog2;
        var iEnd = Math.Min(iStart + OpflGradUnit, h) - 1;
        var jPrev = Math.Max(j - 1, jStart);
        var jPrev2 = Math.Max(j - 2, jStart);
        var jNext = Math.Min(j + 1, jEnd);
        var jNext2 = Math.Min(j + 2, jEnd);
        var temp = 42 * (this._getOptflowBasedMvTmp[i][jNext] - this._getOptflowBasedMvTmp[i][jPrev]) - 5 * (this._getOptflowBasedMvTmp[i][jNext2] - this._getOptflowBasedMvTmp[i][jPrev2]);
        if (j + 1 > jEnd || j - 1 < jStart) {
          temp = temp << 1;
        }
        this._getOptflowBasedMvXGrad[i][j] = Round2Signed(temp, 7);
        var iPrev = Math.Max(i - 1, iStart);
        var iPrev2 = Math.Max(i - 2, iStart);
        var iNext = Math.Min(i + 1, iEnd);
        var iNext2 = Math.Min(i + 2, iEnd);
        temp = 42 * (this._getOptflowBasedMvTmp[iNext][j] - this._getOptflowBasedMvTmp[iPrev][j]) - 5 * (this._getOptflowBasedMvTmp[iNext2][j] - this._getOptflowBasedMvTmp[iPrev2][j]);
        if (i + 1 > iEnd || i - 1 < iStart) {
          temp = temp << 1;
        }
        this._getOptflowBasedMvYGrad[i][j] = Round2Signed(temp, 7);
      }
    }
    for (var i = 0; i < h; i += n) {
      for (var j = 0; j < w; j += n) {
        this._ComputeOpflMv(optX, optY, i, j, n, this._getOptflowBasedMvXGrad, this._getOptflowBasedMvYGrad, this._getOptflowBasedMvPDiff, this._getOptflowBasedMvDist, mvs);
      }
    }
  }

  /// <summary>7.13.3.12, Compute optflow motion vector process.</summary>
  private void _ComputeOpflMv(int optX, int optY, int iBase, int jBase, int n, int[][] xGrad, int[][] yGrad, int[][] pDiff, Span<int> dist, Span<Av2Mv> mvs) {
    long su2 = 0;
    long sv2 = 0;
    long suv = 0;
    long suw = 0;
    long svw = 0;
    for (var i = 0; i < n; ++i) {
      for (var j = 0; j < n; ++j) {
        long u = xGrad[iBase + i][jBase + j];
        long v = yGrad[iBase + i][jBase + j];
        var w = pDiff[iBase + i][jBase + j];
        su2 += u * u;
        suv += u * v;
        sv2 += v * v;
        suw += u * w;
        svw += v * w;
      }
    }
    su2 += (long)n * n;
    sv2 += (long)n * n;
    long msbSu2 = 1 + FloorLog2(su2);
    long msbSv2 = 1 + FloorLog2(sv2);
    long msbSuv = 1 + FloorLog2(Math.Abs(suv));
    long msbSuw = 1 + FloorLog2(Math.Abs(suw));
    long msbSvw = 1 + FloorLog2(Math.Abs(svw));
    long maxMultMsb = Math.Max(msbSu2 + msbSv2, Math.Max(Math.Max(msbSv2 + msbSuw, msbSuv + msbSvw), Math.Max(msbSu2 + msbSvw, msbSuv + msbSuw)));
    long redbit = Math.Max((long)0, maxMultMsb - MaxLsBits + 3) >> 1;
    su2 = Round2Signed(su2, (int)redbit);
    sv2 = Round2Signed(sv2, (int)redbit);
    suv = Round2Signed(suv, (int)redbit);
    suw = Round2Signed(suw, (int)redbit);
    svw = Round2Signed(svw, (int)redbit);
    long det = su2 * sv2 - suv * suv;
    if (det <= 0) {
      return;
    }
    long bits = MvRefinePrecBits - 1;
    this._computeOpflMvSol[0] = (int)(sv2 * suw - suv * svw);
    this._computeOpflMvSol[1] = (int)(su2 * svw - suv * suw);
    Copy(this._DivideAndRoundArray(this._computeOpflMvSol, det, bits), this._computeOpflMvSol);
    long vx0 = -this._computeOpflMvSol[0];
    long vy0 = -this._computeOpflMvSol[1];
    long vx1 = vx0 * dist[1];
    long vy1 = vy0 * dist[1];
    vx0 = vx0 * dist[0];
    vy0 = vy0 * dist[0];
    this._computeOpflMvMvDelta[0][0] = (int)Clip3((long)(-OpflMvDeltaLimit), (long)OpflMvDeltaLimit, vy0);
    this._computeOpflMvMvDelta[0][1] = (int)Clip3((long)(-OpflMvDeltaLimit), (long)OpflMvDeltaLimit, vx0);
    this._computeOpflMvMvDelta[1][0] = (int)Clip3((long)(-OpflMvDeltaLimit), (long)OpflMvDeltaLimit, vy1);
    this._computeOpflMvMvDelta[1][1] = (int)Clip3((long)(-OpflMvDeltaLimit), (long)OpflMvDeltaLimit, vx1);
    for (var list = 0; list < 2; ++list) {
      for (var comp = 0; comp < 2; ++comp) {
        this._mvDeltas[(optY + iBase) >> 2][((optX + jBase) >> 2) * 2 + list][comp] = this._computeOpflMvMvDelta[list][comp];
        long newComp = (long)mvs[list][comp] * 2 + this._computeOpflMvMvDelta[list][comp];
        this._opflMvs[(optY + iBase) >> 2][(optX + jBase) >> 2][list][comp] = (int)Clip3((long)(-(1 << 17)), (long)((1 << 17) - 1), newComp);
      }
    }
  }

  /// <summary>7.13.3.13, Make inter predictions process.</summary>
  private void _MakeInterPredictions(int x, int y, int w, int h, Span<Av2Mv> mvs, Span<int> refFrames, bool useRefArea) {
    var startX = 0L;
    var startY = 0L;
    var stepX = 0L;
    var stepY = 0L;
    this._RoundingVariables(false);
    for (var refList = 0; refList < 2; ++refList) {
      var refFrame = refFrames[refList];
      var refIdx = this._refFrameIdx[refFrame];
      (startX, startY, stepX, stepY) = this._MotionVectorScaling(0, refIdx, x, y, mvs[refList], 0);
      this._BlockInterPrediction(0, refList, refIdx, (int)startX, (int)startY, (int)stepX, (int)stepY, w, h, useRefArea, Bilinear);
    }
  }

  /// <summary>7.13.3.14, Predict subblock process.</summary>
  private void _PredictSubblock(int plane, int x, int y, int w, int h, Span<Av2Mv> candMvs, int prescaled, Span<int> refFrames, bool isCompound, int useRefinemv, int useOptflowRefinement, int tipPred, int fromBuildTip, bool useRefArea) {
    var useWarp = 0;
    var refIdx = 0;
    var startX = 0L;
    var startY = 0L;
    var stepX = 0L;
    var stepY = 0L;
    int[] parameters = null!;
    var shearValid = 0L;
    var interp = 0;
    this._RoundingVariables(isCompound);
    this._SaveSubpuSize(plane, x, y, w, h);
    for (var refList = 0; refList < (isCompound ? 2 : 1); ++refList) {
      var refFrame = refFrames[refList];
      var mv = candMvs[refList];
      if (useRefinemv != 0 || useOptflowRefinement != 0 || tipPred != 0 || fromBuildTip != 0 || this._forceIntegerMv != 0) {
        useWarp = 0;
      } else if (this._motionMode == Localwarp || this._motionMode == Extendwarp || this._motionMode == Deltawarp) {
        useWarp = 1;
      } else if ((this._yMode == Globalmv || this._yMode == GlobalGlobalmv) && this._gmType[refFrame] > Identity && Math.Min(BlockHeight[this._miSize], BlockWidth[this._miSize]) >= 8) {
        useWarp = 2;
      } else {
        useWarp = 0;
      }
      if (!this._useIntrabc) {
        refIdx = this._refFrameIdx[refFrame];
      } else {
        refIdx = -1;
      }
      (startX, startY, stepX, stepY) = this._MotionVectorScaling(plane, refIdx, x, y, mv, prescaled);
      if (useWarp != 0) {
        if (useWarp == 1) {
          parameters = this._localWarpParams[refList];
        } else {
          parameters = this._gmParams[refFrame];
        }
        (shearValid, _, _, _, _) = this._SetupShear(parameters);
        var skipPred = !(shearValid != 0) || w < 8 || h < 8 || this._IsScaled(refFrame, 0);
        for (var y8 = 0; y8 <= ((h - 1) >> 3); ++y8) {
          for (var x8 = 0; x8 <= ((w - 1) >> 3); ++x8) {
            this._BlockWarp(useWarp, parameters, plane, refList, x, y, y8, x8, skipPred);
          }
        }
        if (skipPred) {
          for (var y4 = 0; y4 < (h >> 2); ++y4) {
            for (var x4 = 0; x4 < (w >> 2); ++x4) {
              this._ExtBlockWarp(parameters, plane, refList, x, y, y4, x4, w, h);
            }
          }
        }
      } else {
        if (this._motionMode >= Localwarp) {
          for (var y8 = 0; y8 <= ((h - 1) >> 3); ++y8) {
            for (var x8 = 0; x8 <= ((w - 1) >> 3); ++x8) {
              this._BlockWarp(1, this._localWarpParams[refList], plane, refList, x, y, y8, x8, true);
            }
          }
        }
        if (fromBuildTip != 0) {
          interp = this._tipInterpFilter;
        } else if (tipPred != 0 || useOptflowRefinement != 0 || useRefinemv != 0) {
          interp = EighttapSharp;
        } else {
          interp = this._blockInterp;
        }
        this._BlockInterPrediction(plane, refList, refIdx, (int)startX, (int)startY, (int)stepX, (int)stepY, w, h, useRefArea, interp);
      }
      this._refStartX[refList] = (int)(startX >> ScaleSubpelBits);
      this._refStartY[refList] = (int)(startY >> ScaleSubpelBits);
    }
    if (isCompound && this._compoundType == CompoundWedge && plane == 0) {
      this._WedgeMask(w, h);
    } else if (isCompound && this._compoundType == CompoundDiffwtd && plane == 0) {
      this._DifferenceWeightMask(w, h);
    }
    var cwpWeight = tipPred != 0 ? TipWeightingFactor[this._tipGlobalWtdIndex] : this._cwpIdx;
    var compoundWarp = this._yMode == NewNewmv && this._motionMode == Localwarp;
    if (!isCompound) {
      for (var i = 0; i < h; ++i) {
        for (var j = 0; j < w; ++j) {
          this._currFrame[plane][y + i][x + j] = (ushort)this._Clip1(this._preds[0][i][j]);
        }
      }
    } else if (this._compoundType == CompoundAverage && this._enableImpMskBld && cwpWeight == CwpEqual && this._yMode != GlobalGlobalmv && !this._IsScaled(refFrames[0], 0) && !this._IsScaled(refFrames[1], 0) && !compoundWarp) {
      for (var i = 0; i < h; ++i) {
        for (var j = 0; j < w; ++j) {
          var maskValue = this._GetMask(plane, i, j);
          this._currFrame[plane][y + i][x + j] = (ushort)this._Clip1(Round2(maskValue * this._preds[0][i][j] + (2 - maskValue) * this._preds[1][i][j], 1 + this._interPostRound));
        }
      }
    } else if (this._compoundType == CompoundAverage) {
      for (var i = 0; i < h; ++i) {
        for (var j = 0; j < w; ++j) {
          this._currFrame[plane][y + i][x + j] = (ushort)this._Clip1(Round2(cwpWeight * this._preds[0][i][j] + (16 - cwpWeight) * this._preds[1][i][j], 4 + this._interPostRound));
        }
      }
    } else {
      this._MaskBlend(plane, x, y, w, h);
    }
  }

  /// <summary>7.13.3.15, Save subpu size process.</summary>
  private void _SaveSubpuSize(int plane, int x, int y, int w, int h) {
    if (w == this._puWidth && h == this._puHeight) {
      return;
    }
    var subX = (plane > 0) ? this._subsamplingX : 0;
    var subY = (plane > 0) ? this._subsamplingY : 0;
    var subPuSz = this._FindTxSize(w, h);
    var lumaRow = y >> (2 - subY);
    var lumaCol = x >> (2 - subX);
    for (var r = 0; r < h >> (MiSizeLog2 - subY); ++r) {
      for (var c = 0; c < w >> (MiSizeLog2 - subX); ++c) {
        this._subPuColBase[(plane > 0 ? 1 : 0)][lumaRow + r][lumaCol + c] = lumaCol;
        this._subPuRowBase[(plane > 0 ? 1 : 0)][lumaRow + r][lumaCol + c] = lumaRow;
        this._subPuSize[(plane > 0 ? 1 : 0)][lumaRow + r][lumaCol + c] = subPuSz;
      }
    }
  }

  private void _RoundingVariables(bool isCompound) {
    this._interRound0 = 3;
    this._interRound1 = isCompound ? 7 : 11;
    this._interPostRound = 2 * FilterBits - (this._interRound0 + this._interRound1);
  }

  /// <summary>7.13.3.17, Motion vector scaling process.</summary>
  private (long, long, long, long) _MotionVectorScaling(int plane, int refIdx, long x, long y, Av2Mv mv, int prescaled) {
    var origX = 0L;
    var origY = 0L;
    long refWidth = refIdx < 0 ? this._frameWidth : this._refFrameWidth[refIdx];
    long refHeight = refIdx < 0 ? this._frameHeight : this._refFrameHeight[refIdx];
    long xScale = ((refWidth << RefScaleShift) + (this._frameWidth / 2)) / this._frameWidth;
    long yScale = ((refHeight << RefScaleShift) + (this._frameHeight / 2)) / this._frameHeight;
    var subX = plane > 0 ? this._subsamplingX : 0;
    var subY = plane > 0 ? this._subsamplingY : 0;
    long halfSample = 1 << (SubpelBits - 1);
    if (prescaled != 0) {
      origX = ((x << SubpelBits) + Round2Signed(mv[1], subX) + halfSample);
      origY = ((y << SubpelBits) + Round2Signed(mv[0], subY) + halfSample);
    } else {
      origX = ((x << SubpelBits) + (((long)2 * mv[1]) >> subX) + halfSample);
      origY = ((y << SubpelBits) + (((long)2 * mv[0]) >> subY) + halfSample);
    }
    long wideX = origX;
    long wideY = origY;
    long baseX = wideX * xScale - (halfSample << RefScaleShift);
    long baseY = wideY * yScale - (halfSample << RefScaleShift);
    long off = (1 << (ScaleSubpelBits - SubpelBits)) / 2;
    long startX = Round2Signed(baseX, RefScaleShift + SubpelBits - ScaleSubpelBits) + off;
    long startY = Round2Signed(baseY, RefScaleShift + SubpelBits - ScaleSubpelBits) + off;
    long stepX = Round2Signed(xScale, RefScaleShift - ScaleSubpelBits);
    long stepY = Round2Signed(yScale, RefScaleShift - ScaleSubpelBits);
    return (startX, startY, stepX, stepY);
  }

  /// <summary>7.13.3.19, Block warp process.</summary>
  private void _BlockWarp(int useWarp, Span<int> warpParams, int plane, int refList, int x, int y, int i8, int j8, bool skipPred) {
    var mv = default(Av2Mv);
    var warpValid = 0L;
    var alpha = 0L;
    var beta = 0L;
    var gamma = 0L;
    var delta = 0L;
    var refIdx = this._refFrameIdx[this._refFrame[refList]];
    var refPlane = this._frameStore[refIdx][plane];
    var subX = plane > 0 ? this._subsamplingX : 0;
    var subY = plane > 0 ? this._subsamplingY : 0;
    long firstX = 0;
    long firstY = 0;
    long lastX = (((long)this._refMiCols[refIdx] * MiSize) >> subX) - 1;
    long lastY = (((long)this._refMiRows[refIdx] * MiSize) >> subY) - 1;
    long srcX = (x + (long)j8 * 8 + 4) << subX;
    long srcY = (y + (long)i8 * 8 + 4) << subY;
    long dstX = warpParams[2] * srcX + warpParams[3] * srcY + warpParams[0];
    long dstY = warpParams[4] * srcX + warpParams[5] * srcY + warpParams[1];
    if (plane == 0 && useWarp == 1) {
      mv[0] = (int)Round2Signed(dstY - (srcY << WarpedmodelPrecBits), WarpedmodelPrecBits - 3);
      mv[1] = (int)Round2Signed(dstX - (srcX << WarpedmodelPrecBits), WarpedmodelPrecBits - 3);
      mv[0] = Clip3(MvLow + 1, MvUpp - 1, mv[0]);
      mv[1] = Clip3(MvLow + 1, MvUpp - 1, mv[1]);
      var row = y >> MiSizeLog2;
      var col = x >> MiSizeLog2;
      for (var i = 0; i < 2; ++i) {
        for (var j = 0; j < 2; ++j) {
          this._subMvs[(int)(row + (long)i8 * 2 + i)][((int)(col + (long)j8 * 2 + j)) * 2 + refList] = mv;
        }
      }
    }
    if (skipPred) {
      return;
    }
    (warpValid, alpha, beta, gamma, delta) = this._SetupShear(warpParams);
    long x4 = dstX >> subX;
    long y4 = dstY >> subY;
    long ix4 = x4 >> WarpedmodelPrecBits;
    long sx4 = x4 & ((1 << WarpedmodelPrecBits) - 1);
    long iy4 = y4 >> WarpedmodelPrecBits;
    long sy4 = y4 & ((1 << WarpedmodelPrecBits) - 1);
    for (var i1 = -7; i1 < 8; ++i1) {
      for (var i2 = -4; i2 < 4; ++i2) {
        long sx = sx4 + alpha * i2 + beta * i1;
        long offs = Round2(sx, WarpeddiffPrecBits) + (long)3 * WarpedpixelPrecShifts;
        long s = 0;
        for (long i3 = 0; i3 < 8; ++i3) {
          s += (long)WarpedFilters[(int)offs][(int)i3] * refPlane[(int)Clip3(firstY, lastY, iy4 + i1)][(int)Clip3(firstX, lastX, ix4 + i2 - 3 + i3)];
        }
        this._blockWarpIntermediate[(i1 + 7)][(i2 + 4)] = (int)Round2(s, this._interRound0);
      }
    }
    for (var i1 = -4; i1 < 4; ++i1) {
      for (var i2 = -4; i2 < 4; ++i2) {
        long sy = sy4 + gamma * i2 + delta * i1;
        long offs = Round2(sy, WarpeddiffPrecBits) + (long)3 * WarpedpixelPrecShifts;
        long s = 0;
        for (long i3 = 0; i3 < 8; ++i3) {
          s += (long)WarpedFilters[(int)offs][(int)i3] * this._blockWarpIntermediate[((int)(i1 + i3 + 4))][(i2 + 4)];
        }
        this._preds[refList][(int)((long)i8 * 8 + i1 + 4)][(int)((long)j8 * 8 + i2 + 4)] = (int)Round2(s, this._interRound1);
      }
    }
  }

  /// <summary>7.13.3.20, Extended block warp process.</summary>
  private void _ExtBlockWarp(Span<int> warpParams, int plane, int refList, int x, int y, int i4, int j4, int w, int h) {
    var startX = 0L;
    var startY = 0L;
    var stepX = 0L;
    var stepY = 0L;
    var refIdx = this._refFrameIdx[this._refFrame[refList]];
    var subX = plane > 0 ? this._subsamplingX : 0;
    var subY = plane > 0 ? this._subsamplingY : 0;
    long firstX = 0;
    long firstY = 0;
    long lastX = (((long)this._refMiCols[refIdx] * MiSize) >> subX) - 1;
    long lastY = (((long)this._refMiRows[refIdx] * MiSize) >> subY) - 1;
    long scaled = (this._IsScaled(this._refFrame[refList], 0) ? 1 : 0);
    var i8 = i4 >> 1;
    var j8 = j4 >> 1;
    long bboxW = Math.Min(w, 8);
    long bboxH = Math.Min(h, 8);
    var mv = this._GetSubBlockWarpMv(warpParams, plane, x + (long)j8 * 8, y + (long)i8 * 8, bboxW, bboxH, 0);
    mv[0] = this._ClampMvRow(mv[0]);
    mv[1] = this._ClampMvCol(mv[1]);
    (startX, startY, stepX, stepY) = this._MotionVectorScaling(plane, refIdx, x + (long)j8 * 8, y + (long)i8 * 8, mv, 0);
    firstX = Clip3((long)0, lastX, (startX >> 10) - 3);
    firstY = Clip3((long)0, lastY, (startY >> 10) - 3);
    lastX = Clip3((long)0, lastX, ((startX + stepX * (bboxW - 1)) >> 10) + 4);
    lastY = Clip3((long)0, lastY, ((startY + stepY * (bboxH - 1)) >> 10) + 4);
    long srcX = (x + (long)j4 * 4 + 2) << subX;
    long srcY = (y + (long)i4 * 4 + 2) << subY;
    long dstX = warpParams[2] * srcX + warpParams[3] * srcY + warpParams[0];
    long dstY = warpParams[4] * srcX + warpParams[5] * srcY + warpParams[1];
    long x4 = dstX >> subX;
    long y4 = dstY >> subY;
    if (scaled != 0) {
      long xScale = ((this._refFrameWidth[refIdx] << RefScaleShift) + (this._frameWidth / 2)) / this._frameWidth;
      long yScale = ((this._refFrameHeight[refIdx] << RefScaleShift) + (this._frameHeight / 2)) / this._frameHeight;
      x4 -= 2 << WarpedmodelPrecBits;
      y4 -= 2 << WarpedmodelPrecBits;
      x4 = Round2Signed(x4 * xScale, RefScaleShift);
      y4 = Round2Signed(y4 * yScale, RefScaleShift);
      stepX = Round2Signed(xScale, RefScaleShift - ScaleSubpelBits) << (WarpedmodelPrecBits - ScaleSubpelBits);
      stepY = Round2Signed(yScale, RefScaleShift - ScaleSubpelBits) << (WarpedmodelPrecBits - ScaleSubpelBits);
      long iy4 = y4 >> WarpedmodelPrecBits;
      long sy4 = y4 & ((1 << WarpedmodelPrecBits) - 1);
      long intermediateHeight = ((y4 + stepY * 3) >> WarpedmodelPrecBits) - iy4 + ExtWarpTaps;
      for (var k = 0; k < intermediateHeight; ++k) {
        for (var l = 0; l < 4; ++l) {
          long ix4 = (x4 + stepX * l) >> WarpedmodelPrecBits;
          long sx4 = (x4 + stepX * l) & ((1 << WarpedmodelPrecBits) - 1);
          long offsX = Round2(sx4, ExtWarpRoundBits);
          long intX = ix4;
          long intY = iy4 + k - 2;
          long s = 0;
          for (long m = 0; m < ExtWarpTaps; ++m) {
            s += (long)ExtWarpedFilters[(int)offsX][(int)m] * this._frameStore[refIdx][plane][(int)Clip3(firstY, lastY, intY)][(int)Clip3(firstX, lastX, intX - 2 + m)];
          }
          this._extBlockWarpIntermediate[k][l] = (int)Round2(s, this._interRound0);
        }
      }
      for (var l = 0; l < 4; ++l) {
        for (var k = 0; k < 4; ++k) {
          long iy4off = ((y4 + stepY * k) >> WarpedmodelPrecBits) - iy4;
          sy4 = (y4 + stepY * k) & ((1 << WarpedmodelPrecBits) - 1);
          long offsY = Round2(sy4, ExtWarpRoundBits);
          long s = 0;
          for (long m = 0; m < ExtWarpTaps; ++m) {
            s += (long)ExtWarpedFilters[(int)offsY][(int)m] * this._extBlockWarpIntermediate[(int)(iy4off + m)][l];
          }
          this._preds[refList][(int)((long)i4 * 4 + k)][(int)((long)j4 * 4 + l)] = (int)Round2(s, this._interRound1);
        }
      }
    } else {
      long ix4 = x4 >> WarpedmodelPrecBits;
      long sx4 = x4 & ((1 << WarpedmodelPrecBits) - 1);
      long iy4 = y4 >> WarpedmodelPrecBits;
      long sy4 = y4 & ((1 << WarpedmodelPrecBits) - 1);
      long offsX = Round2(sx4, ExtWarpRoundBits);
      for (var k = -4; k < 5; ++k) {
        for (var l = -2; l < 2; ++l) {
          long s = 0;
          for (long m = 0; m < ExtWarpTaps; ++m) {
            s += (long)ExtWarpedFilters[(int)offsX][(int)m] * this._frameStore[refIdx][plane][(int)Clip3(firstY, lastY, iy4 + k)][(int)Clip3(firstX, lastX, ix4 + l - 2 + m)];
          }
          this._extBlockWarpIntermediate[(k + 4)][(l + 2)] = (int)Round2(s, this._interRound0);
        }
      }
      long offsY = Round2(sy4, ExtWarpRoundBits);
      for (var k = -2; k < 2; ++k) {
        for (var l = -2; l < 2; ++l) {
          long s = 0;
          for (long m = 0; m < ExtWarpTaps; ++m) {
            s += (long)ExtWarpedFilters[(int)offsY][(int)m] * this._extBlockWarpIntermediate[((int)(k + m + 2))][(l + 2)];
          }
          this._preds[refList][(int)((long)i4 * 4 + k + 2)][(int)((long)j4 * 4 + l + 2)] = (int)Round2(s, this._interRound1);
        }
      }
    }
  }

  /// <summary>7.13.3.21, Setup shear process.</summary>
  private (long, long, long, long, long) _SetupShear(Span<int> warpParams) {
    var divShift = 0;
    var divFactor = 0L;
    long maxValue = 32767 - (1 << (WarpParamReduceBits - 1));
    long alpha0 = Clip3((long)(-32768), maxValue, (long)(warpParams[2] - (1 << WarpedmodelPrecBits)));
    long beta0 = Clip3((long)(-32768), maxValue, (long)warpParams[3]);
    (divShift, divFactor) = this._ResolveDivisor(warpParams[2]);
    long wideV = warpParams[4];
    long v = wideV << WarpedmodelPrecBits;
    long gamma0 = Clip3((long)(-32768), maxValue, Round2Signed(v * divFactor, divShift));
    long w = wideV * warpParams[3];
    long delta0 = Clip3((long)(-32768), maxValue, warpParams[5] - Round2Signed(w * divFactor, divShift) - (1 << WarpedmodelPrecBits));
    long alpha = Round2Signed(alpha0, WarpParamReduceBits) << WarpParamReduceBits;
    long beta = Round2Signed(beta0, WarpParamReduceBits) << WarpParamReduceBits;
    long gamma = Round2Signed(gamma0, WarpParamReduceBits) << WarpParamReduceBits;
    long delta = Round2Signed(delta0, WarpParamReduceBits) << WarpParamReduceBits;
    long warpValid = 1;
    if (4 * Math.Abs(alpha) + 7 * Math.Abs(beta) >= (3 << WarpedmodelPrecBits)) {
      warpValid = 0;
    }
    if (4 * Math.Abs(gamma) + 4 * Math.Abs(delta) >= (3 << WarpedmodelPrecBits)) {
      warpValid = 0;
    }
    return (warpValid, alpha, beta, gamma, delta);
  }

  private (int, long) _ResolveDivisor(long d) {
    var f = 0L;
    var n = FloorLog2(Math.Abs(d));
    long e = Math.Abs(d) - (this._OneLong() << n);
    if (n > DivLutBits) {
      f = Round2(e, n - DivLutBits);
    } else {
      f = e << (DivLutBits - n);
    }
    var divShift = n + DivLutPrecBits;
    long divFactor = d < 0 ? -DivLut[(int)f] : DivLut[(int)f];
    return (divShift, divFactor);
  }

  /// <summary>7.13.3.23, Warp estimation process.</summary>
  private void _WarpEstimation(int reference) {
    var divShift = 0L;
    var divFactor = 0L;
    this._FindWarpSamples(reference);
    for (var i = 0; i < 2; ++i) {
      for (var j = 0; j < 2; ++j) {
        this._warpEstimationSums[i][j] = 0;
      }
      this._bx[i] = 0;
      this._by[i] = 0;
    }
    long w4 = Num4x4BlocksWide[this._miSize];
    long h4 = Num4x4BlocksHigh[this._miSize];
    long midY = (long)this._miRow * 4 + h4 * 2 - 1;
    long midX = (long)this._miCol * 4 + w4 * 2 - 1;
    long suy = midY * 8;
    long sux = midX * 8;
    long duy = suy + this._blockMvs[reference][0];
    long dux = sux + this._blockMvs[reference][1];
    for (var i = 0; i < this._numSamples[reference]; ++i) {
      long sy = this._candList[reference][i][0] - suy;
      long sx = this._candList[reference][i][1] - sux;
      long dy = this._candList[reference][i][2] - duy;
      long dx = this._candList[reference][i][3] - dux;
      if (Math.Abs(sx - dx) < LsMvMax && Math.Abs(sy - dy) < LsMvMax) {
        this._warpEstimationSums[0][0] += (int)(this._LsProduct(sx, sx) + 8);
        this._warpEstimationSums[0][1] += (int)(this._LsProduct(sx, sy) + 4);
        this._warpEstimationSums[1][1] += (int)(this._LsProduct(sy, sy) + 8);
        this._bx[0] += (int)(this._LsProduct(sx, dx) + 8);
        this._bx[1] += (int)(this._LsProduct(sy, dx) + 4);
        this._by[0] += (int)(this._LsProduct(sx, dy) + 4);
        this._by[1] += (int)(this._LsProduct(sy, dy) + 8);
      }
    }
    long det = (long)this._warpEstimationSums[0][0] * this._warpEstimationSums[1][1] - (long)this._warpEstimationSums[0][1] * this._warpEstimationSums[0][1];
    if (det == 0) {
      for (var i = 2; i < 6; ++i) {
        this._localWarpParams[reference][i] = (i == 2 || i == 5) ? 1 << WarpedmodelPrecBits : 0;
      }
      var result1 = this._GetWarpTranslation(this._localWarpParams[reference], reference);
      this._localWarpParams[reference][0] = (int)result1.Item1;
      this._localWarpParams[reference][1] = (int)result1.Item2;
    }
    if (det == 0) {
      return;
    }
    var result2 = this._ResolveDivisor(det);
    divShift = result2.Item1;
    divFactor = result2.Item2;
    divShift -= WarpedmodelPrecBits;
    if (divShift < 0) {
      divFactor = divFactor << ((int)(-divShift));
      divShift = 0;
    }
    this._localWarpParams[reference][2] = (int)this._Diag(divFactor, (int)divShift, (long)this._warpEstimationSums[1][1] * this._bx[0] - (long)this._warpEstimationSums[0][1] * this._bx[1]);
    this._localWarpParams[reference][3] = (int)this._Diag(divFactor, (int)divShift, (long)(-this._warpEstimationSums[0][1]) * this._bx[0] + (long)this._warpEstimationSums[0][0] * this._bx[1]);
    this._localWarpParams[reference][4] = (int)this._Diag(divFactor, (int)divShift, (long)this._warpEstimationSums[1][1] * this._by[0] - (long)this._warpEstimationSums[0][1] * this._by[1]);
    this._localWarpParams[reference][5] = (int)this._Diag(divFactor, (int)divShift, (long)(-this._warpEstimationSums[0][1]) * this._by[0] + (long)this._warpEstimationSums[0][0] * this._by[1]);
    Copy(this._ReduceWarpModel(this._localWarpParams[reference]), this._localWarpParams[reference]);
    var result3 = this._GetWarpTranslation(this._localWarpParams[reference], reference);
    this._localWarpParams[reference][0] = (int)result3.Item1;
    this._localWarpParams[reference][1] = (int)result3.Item2;
  }

  /// <summary>7.13.3.24, Extend warp estimation process.</summary>
  private void _ExtendWarpEstimation(Av2Mv mv) {
    long deltaRow = this._refStackRowOffset[this._refMvIdx];
    long deltaCol = this._refStackColOffset[this._refMvIdx];
    if (deltaRow != -1 && deltaCol != -1) {
      deltaRow = this._extendDeltaRow;
      deltaCol = this._extendDeltaCol;
    }
    long mvRow = this._miRow + deltaRow;
    long mvCol = this._miCol + deltaCol;
    var reference = this._refFrame[0];
    long neighborRef = this._refFrames[(int)mvRow][(int)mvCol * 2] == reference ? 0 : 1;
    if (this._motionModes[(int)mvRow][(int)mvCol] >= Localwarp) {
      Copy(this._warpParams[(int)mvRow][(int)mvCol * 2], this._extendWarpEstimationParameters);
    } else if (this._IsGlobalMvBlock((int)mvRow, (int)mvCol, (int)neighborRef)) {
      Copy(this._gmParams[this._refFrames[(int)mvRow][(int)mvCol * 2 + (int)neighborRef]], this._extendWarpEstimationParameters);
    } else {
      for (var i = 0; i < 6; ++i) {
        this._extendWarpEstimationParameters[i] = DefaultWarpParams[i];
      }
      this._extendWarpEstimationParameters[0] = this._mvs[(int)mvRow][(int)mvCol * 2 + (int)neighborRef][1] << (WarpedmodelPrecBits - 3);
      this._extendWarpEstimationParameters[1] = this._mvs[(int)mvRow][(int)mvCol * 2 + (int)neighborRef][0] << (WarpedmodelPrecBits - 3);
    }
    long w4 = Num4x4BlocksWide[this._miSize];
    long h4 = Num4x4BlocksHigh[this._miSize];
    long midY = (long)this._miRow * 4 + h4 * 2 - 1;
    long midX = (long)this._miCol * 4 + w4 * 2 - 1;
    long mvx = mv[1];
    long mvy = mv[0];
    long projMidX = (midX << WarpedmodelPrecBits) + (mvx << (WarpedmodelPrecBits - 3));
    long projMidY = (midY << WarpedmodelPrecBits) + (mvy << (WarpedmodelPrecBits - 3));
    long neighborIsAbove = (deltaRow == -1 && deltaCol >= 0 ? 1 : 0);
    this._extendWarpEstimationExtendWarpParams[0] = 0;
    this._extendWarpEstimationExtendWarpParams[1] = 0;
    if (neighborIsAbove != 0) {
      this._extendWarpEstimationExtendWarpParams[2] = this._extendWarpEstimationParameters[2];
      this._extendWarpEstimationExtendWarpParams[4] = this._extendWarpEstimationParameters[4];
      long aboveX = midX;
      long aboveY = (long)this._miRow * 4 - 1;
      long projAboveX = this._extendWarpEstimationParameters[2] * aboveX + this._extendWarpEstimationParameters[3] * aboveY + this._extendWarpEstimationParameters[0];
      long projAboveY = this._extendWarpEstimationParameters[4] * aboveX + this._extendWarpEstimationParameters[5] * aboveY + this._extendWarpEstimationParameters[1];
      this._extendWarpEstimationExtendWarpParams[3] = (int)Round2(projMidX - projAboveX, MiHeightLog2[this._miSize] + MiSizeLog2 - 1);
      this._extendWarpEstimationExtendWarpParams[5] = (int)Round2(projMidY - projAboveY, MiHeightLog2[this._miSize] + MiSizeLog2 - 1);
    } else {
      this._extendWarpEstimationExtendWarpParams[3] = this._extendWarpEstimationParameters[3];
      this._extendWarpEstimationExtendWarpParams[5] = this._extendWarpEstimationParameters[5];
      long leftX = (long)this._miCol * 4 - 1;
      long leftY = midY;
      long projLeftX = this._extendWarpEstimationParameters[2] * leftX + this._extendWarpEstimationParameters[3] * leftY + this._extendWarpEstimationParameters[0];
      long projLeftY = this._extendWarpEstimationParameters[4] * leftX + this._extendWarpEstimationParameters[5] * leftY + this._extendWarpEstimationParameters[1];
      this._extendWarpEstimationExtendWarpParams[2] = (int)Round2(projMidX - projLeftX, MiWidthLog2[this._miSize] + MiSizeLog2 - 1);
      this._extendWarpEstimationExtendWarpParams[4] = (int)Round2(projMidY - projLeftY, MiWidthLog2[this._miSize] + MiSizeLog2 - 1);
    }
    Copy(this._ReduceWarpModel(this._extendWarpEstimationExtendWarpParams), this._localWarpParams[0]);
    var result1 = this._GetWarpTranslation(this._localWarpParams[0], 0);
    this._localWarpParams[0][0] = (int)result1.Item1;
    this._localWarpParams[0][1] = (int)result1.Item2;
  }

  /// <summary>7.13.3.25, Block adaptive weighted prediction process.</summary>
  private void _BlockAdaptiveWeightedPrediction(int plane, int x, int y, int w, int h, Av2Mv mv, int morphPred) {
    var subX = 0;
    var subY = 0;
    ushort[][][] prevFrame = null!;
    var bw2 = 0L;
    var bh2 = 0L;
    if (plane == 0) {
      plane = 0;
      subX = 0;
      subY = 0;
    } else {
      subX = this._subsamplingX;
      subY = this._subsamplingY;
    }
    long planeWidth = (long)this._miCols * MiSize >> subX;
    long planeHeight = (long)this._miRows * MiSize >> subY;
    long bw = Math.Min(planeWidth - x, (long)w);
    long bh = Math.Min(planeHeight - y, (long)h);
    long dy = this._ToFullmv(mv[0]);
    long dx = this._ToFullmv(mv[1]);
    long refY = ((long)this._miRow * MiSize + dy) >> subY;
    long refX = ((long)this._miCol * MiSize + dx) >> subX;
    if (morphPred != 0) {
      prevFrame = this._currFrame;
    } else {
      var refIdx = this._refFrameIdx[this._refFrame[0]];
      prevFrame = this._frameStore[refIdx];
    }
    var shift = 8;
    long alpha = 1 << 8;
    long beta = -(1 << 7);
    long sumX = 0;
    long sumY = 0;
    long sumXX = 0;
    long sumXY = 0;
    long count = 0;
    if (plane == 0) {
      bw2 = Math.Min((long)16, bw);
      bh2 = Math.Min((long)16, bh);
    } else {
      bw2 = Math.Min((long)8, bw);
      bh2 = Math.Min((long)8, bh);
    }
    long width = bw2 == 12 ? 8 : bw2;
    long height = bh2 == 12 ? 8 : bh2;
    long numUp = 0;
    long numLeft = 0;
    if (this._availU && this._availL) {
      if (width == 16 && height == 16) {
        numUp = 16;
        numLeft = 16;
      } else if (width > 4 && height > 4) {
        numUp = 8;
        numLeft = 8;
      } else if (width < 16 && height < 16) {
        numUp = 4;
        numLeft = 4;
      } else if (width == 16) {
        numUp = 16;
      } else {
        numLeft = 16;
      }
    } else if (this._availU) {
      numUp = width;
    } else if (this._availL) {
      numLeft = height;
    }
    if (numUp > 0) {
      long upStep = width / numUp;
      for (long i = upStep >> 1; i < width; i += upStep) {
        long recon = this._currFrame[plane][y - 1][(int)(x + i)];
        int reference = prevFrame[plane][(int)(refY - 1)][(int)(refX + i)];
        sumX += reference;
        sumY += recon;
        sumXY += reference * recon;
        sumXX += (long)reference * reference;
      }
      count += numUp;
    }
    if (numLeft > 0) {
      long leftStep = height / numLeft;
      for (long i = leftStep >> 1; i < height; i += leftStep) {
        long recon = this._currFrame[plane][(int)(y + i)][x - 1];
        int reference = prevFrame[plane][(int)(refY + i)][(int)(refX - 1)];
        sumX += reference;
        sumY += recon;
        sumXY += reference * recon;
        sumXX += (long)reference * reference;
      }
      count += numLeft;
    }
    if (plane > 0) {
      alpha = this._bawpAlpha;
      if (count == 0) {
        alpha = 1 << 8;
      }
    } else if (this._explicitBawp && !(morphPred != 0)) {
      long firstRefDist = Math.Abs(this._GetRelativeDist(this._orderHints[this._refFrame[0]], this._orderHint));
      long listIndex = (this._yMode == Nearmv) ? 0 : ((this._yMode == Newmv && this._useAmvd) ? 1 : 2);
      long scale = listIndex + 1;
      if (firstRefDist > 4) {
        scale += 1;
      }
      if (!this._explicitBawpScale) {
        scale = -scale;
      }
      alpha = 256 + 16 * scale;
    } else if (count > 0) {
      long nor = sumXY - sumX * sumY / count;
      long der = sumXX - sumX * sumX / count;
      if (der != 0 && nor != 0) {
        alpha = this._ResolveDivision(nor, der, shift);
        if (alpha == 0) {
          alpha = 1 << shift;
        }
      } else {
        alpha = 1 << shift;
      }
    }
    if (count > 0) {
      beta = ((sumY << shift) - sumX * alpha) / count;
    }
    if (plane == 0 && !(morphPred != 0)) {
      this._bawpAlpha = alpha;
    }
    for (long i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        long orig = this._currFrame[plane][(int)(y + i)][x + j];
        this._currFrame[plane][(int)(y + i)][x + j] = (ushort)this._Clip1((orig * alpha + beta) >> shift);
      }
    }
  }

  /// <summary>7.13.3.28, Difference weight mask process.</summary>
  private void _DifferenceWeightMask(int w, int h) {
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        var diff = Math.Abs(this._preds[0][i][j] - this._preds[1][i][j]);
        diff = Round2(diff, (this._bitDepth - 8) + this._interPostRound);
        var m = Clip3(0, 64, 38 + diff / 16);
        if (this._maskType) {
          this._mask[i][j] = 64 - m;
        } else {
          this._mask[i][j] = m;
        }
      }
    }
  }

  /// <summary>7.13.3.29, Intra mode variant mask process.</summary>
  private void _IntraModeVariantMask(int w, int h) {
    var sizeScale = 128 / Math.Max(h, w);
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        if (this._interintraMode == IiVPred) {
          this._mask[i][j] = IiWeights1d[i * sizeScale];
        } else if (this._interintraMode == IiHPred) {
          this._mask[i][j] = IiWeights1d[j * sizeScale];
        } else if (this._interintraMode == IiSmoothPred) {
          this._mask[i][j] = IiWeights1d[Math.Min(i, j) * sizeScale];
        } else {
          this._mask[i][j] = 32;
        }
      }
    }
  }

  /// <summary>7.13.3.30, Mask blend process.</summary>
  private void _MaskBlend(int plane, int dstX, int dstY, int w, int h) {
    var m = 0;
    var subX = plane > 0 ? this._subsamplingX : 0;
    var subY = plane > 0 ? this._subsamplingY : 0;
    for (var y = 0; y < h; ++y) {
      for (var x = 0; x < w; ++x) {
        if ((!(subX != 0)) || (this._interIntra && !this._wedgeInterintra)) {
          m = this._mask[y][x];
        } else if (!(subY != 0)) {
          m = Round2(this._mask[y][2 * x] + this._mask[y][2 * x + 1], 1);
        } else {
          m = Round2(this._mask[2 * y][2 * x] + this._mask[2 * y][2 * x + 1] + this._mask[2 * y + 1][2 * x] + this._mask[2 * y + 1][2 * x + 1], 2);
        }
        if (this._interIntra) {
          var pred0 = this._intraPred[y][x];
          int pred1 = this._currFrame[plane][y + dstY][x + dstX];
          this._currFrame[plane][y + dstY][x + dstX] = (ushort)Round2(m * pred0 + (64 - m) * pred1, 6);
        } else {
          var pred0 = this._preds[0][y][x];
          var pred1 = this._preds[1][y][x];
          this._currFrame[plane][y + dstY][x + dstX] = (ushort)this._Clip1(Round2(m * pred0 + (64 - m) * pred1, 6 + this._interPostRound));
        }
      }
    }
  }

  private void _PredictPalette(int startX, int startY, int x, int y, int txSz) {
    var w = TxWidth[txSz];
    var h = TxHeight[txSz];
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        this._currFrame[0][startY + i][startX + j] = (ushort)this._paletteColorsY[this._colorMapY[y * 4 + i][x * 4 + j]];
      }
    }
  }

  /// <summary>7.13.5, Predict chroma from luma process.</summary>
  private void _PredictChromaFromLuma(int plane, int startX, int startY, int txSz) {
    var numLeft = 0;
    var numAbove = 0;
    var alpha = 0L;
    if (this._cflIndex == CflMulti) {
      this._Mhccp(plane, startX, startY, txSz);
      return;
    }
    var w = TxWidth[txSz];
    var h = TxHeight[txSz];
    var subX = this._subsamplingX;
    var subY = this._subsamplingY;
    var stepW = w > 32 ? 2 : 1;
    var stepH = h > 32 ? 2 : 1;
    var x = startX << subX;
    var y = startY << subY;
    var filterIdx = this._cflDsFilterIndex;
    if (filterIdx == 3) {
      filterIdx = 0;
    }
    var lumaSum = 0;
    var lumaCount = 0;
    for (var i = 0; i < w; ++i) {
      this._predictChromaFromLumaLumaAbove[i] = 0;
    }
    for (var j = 0; j < h; ++j) {
      this._predictChromaFromLumaLumaLeft[j] = 0;
    }
    if (this._availUChroma) {
      var prevSample = (1 << (this._bitDepth - 1));
      var log2SbH = MiHeightLog2[this._sbSize];
      var sbTop = (this._miRow >> log2SbH) << (log2SbH + MiSizeLog2);
      for (var i = 0; i < w; ++i) {
        var t = 0;
        if (i >= (this._miCols * MiSize - x) >> subX) {
          t = prevSample;
        } else {
          for (var dy = -subY; dy <= subY; ++dy) {
            for (var dx = -subX; dx <= subX; ++dx) {
              int v = this._currFrame[0][Math.Max(sbTop - 1, y - 1 - subY + dy)][x + Math.Max(0, (i << subX) + dx)];
              if (subX != 0 && subY != 0) {
                t += CflFilters420[filterIdx][dy + subY][dx + subX] * v;
              } else if (subX != 0) {
                t += CflFilters422[filterIdx][dx + subX] * v;
              } else {
                t += 8 * v;
              }
            }
          }
        }
        if (i % stepW == 0) {
          lumaSum += t;
          this._predictChromaFromLumaLumaAbove[i] = t >> 3;
        }
        prevSample = t;
      }
      lumaCount += w / stepW;
    }
    if (this._availLChroma) {
      var prevSample = (1 << (this._bitDepth - 1));
      for (var j = 0; j < h; ++j) {
        var t = 0;
        if (j >= (this._miRows * MiSize - y) >> subY) {
          t = prevSample;
        } else {
          for (var dy = -subY; dy <= subY; ++dy) {
            for (var dx = -subX; dx <= subX; ++dx) {
              int v = this._currFrame[0][y + Math.Max(0, (j << subY) + dy)][x - 1 - subX + dx];
              if (subX != 0 && subY != 0) {
                t += CflFilters420[filterIdx][dy + subY][dx + subX] * v;
              } else if (subX != 0) {
                t += CflFilters422[filterIdx][dx + subX] * v;
              } else {
                t += 8 * v;
              }
            }
          }
        }
        if (j % stepH == 0) {
          lumaSum += t;
          this._predictChromaFromLumaLumaLeft[j] = t >> 3;
        }
        prevSample = t;
      }
      lumaCount += h / stepH;
    }
    long lumaAvg = 8 << (this._bitDepth - 1);
    if (lumaCount > 0) {
      lumaAvg = Math.Min((long)((8 << this._bitDepth) - 1), this._ApproxDivide(lumaSum, lumaCount));
    }
    long implicitAlpha = 0;
    if (this._cflIndex == CflDerivedAlpha) {
      var count = 0;
      long sumX = 0;
      long sumY = 0;
      long sumXY = 0;
      long sumXX = 0;
      if (this._availUChroma && this._availLChroma) {
        if (w > h * 2) {
          numLeft = 0;
          numAbove = NumRefSamCfl;
        } else if (h > w * 2) {
          numAbove = 0;
          numLeft = NumRefSamCfl;
        } else {
          numAbove = NumRefSamCfl >> 1;
          numLeft = NumRefSamCfl >> 1;
        }
      } else {
        numAbove = this._availUChroma ? NumRefSamCfl : 0;
        numLeft = this._availLChroma ? NumRefSamCfl : 0;
      }
      numAbove = Math.Min(numAbove, w);
      numLeft = Math.Min(numLeft, h);
      if (numAbove > 0) {
        var step = w / numAbove;
        var prevSample = 1 << (this._bitDepth - 1);
        for (var i = 0; i < w; ++i) {
          var sample = prevSample;
          if (startX + i < (this._miCols * MiSize >> subX)) {
            sample = this._currFrame[plane][startY - 1][startX + i];
          }
          this._predictChromaFromLumaSamples[i] = sample;
          prevSample = sample;
        }
        for (var i = step >> 1; i < w; i += step) {
          var sample = this._predictChromaFromLumaSamples[i];
          sumX += this._predictChromaFromLumaLumaAbove[i];
          sumY += sample;
          sumXY += this._predictChromaFromLumaLumaAbove[i] * sample;
          sumXX += this._predictChromaFromLumaLumaAbove[i] * this._predictChromaFromLumaLumaAbove[i];
          ++count;
        }
      }
      if (numLeft > 0) {
        var step = h / numLeft;
        var prevSample = 1 << (this._bitDepth - 1);
        for (var j = 0; j < h; ++j) {
          var sample = prevSample;
          if (j + startY < (this._miRows * MiSize >> subY)) {
            sample = this._currFrame[plane][startY + j][startX - 1];
          }
          this._predictChromaFromLumaSamples[j] = sample;
          prevSample = sample;
        }
        for (var j = step >> 1; j < h; j += step) {
          var sample = this._predictChromaFromLumaSamples[j];
          sumX += this._predictChromaFromLumaLumaLeft[j];
          sumY += sample;
          sumXY += this._predictChromaFromLumaLumaLeft[j] * sample;
          sumXX += this._predictChromaFromLumaLumaLeft[j] * this._predictChromaFromLumaLumaLeft[j];
          ++count;
        }
      }
      if (count > 0) {
        long der = sumXX - (sumX * sumX) / count;
        long nor = sumXY - (sumX * sumY) / count;
        var shift = 8;
        if (der != 0 && nor != 0) {
          implicitAlpha = this._ResolveDivision(nor, der, shift);
        }
      }
    }
    for (var i = 0; i < h; ++i) {
      var lumaY = (startY + i) << subY;
      var clampY = i == 0 || lumaY % 64 == 0;
      for (var j = 0; j < w; ++j) {
        var lumaX = (startX + j) << subX;
        var clampX = j == 0 || lumaX % 64 == 0;
        var t = 0;
        for (var dy = -subY; dy <= subY; ++dy) {
          for (var dx = -subX; dx <= subX; ++dx) {
            int v = this._currFrame[0][lumaY + (clampY ? Math.Max(dy, 0) : dy)][lumaX + (clampX ? Math.Max(dx, 0) : dx)];
            if (subX != 0 && subY != 0) {
              t += CflFilters420[filterIdx][dy + subY][dx + subX] * v;
            } else if (subX != 0) {
              t += CflFilters422[filterIdx][dx + subX] * v;
            } else {
              t = 8 * v;
            }
          }
        }
        this._predictChromaFromLumaLuma[i][j] = t;
      }
    }
    if (this._cflIndex == CflDerivedAlpha) {
      alpha = implicitAlpha;
    } else if (plane == 1) {
      alpha = this._cflAlphaU * 32;
    } else {
      alpha = this._cflAlphaV * 32;
    }
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        int dc = this._currFrame[plane][startY + i][startX + j];
        long scaledLuma = Round2Signed(alpha * (this._predictChromaFromLumaLuma[i][j] - lumaAvg), 11);
        this._currFrame[plane][startY + i][startX + j] = (ushort)this._Clip1(dc + scaledLuma);
      }
    }
  }

  /// <summary>7.13.6, MHCCP process.</summary>
  private void _Mhccp(int plane, int startX, int startY, int txSz) {
    var w = TxWidth[txSz];
    var h = TxHeight[txSz];
    Copy(this._DeriveMultiParam(plane, w, h), this._mhccpMultiParams);
    this._mhccpVec[2] = 1 << (this._bitDepth - 1);
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        long a = this._cflRef[0][this._cflAbove + i][this._cflLeft + j];
        if (this._cflMhDir == 0) {
          this._mhccpVec[0] = (int)a;
        } else if (this._cflMhDir == 1) {
          this._mhccpVec[0] = this._cflRef[0][Math.Max(0, this._cflAbove + i - 1)][this._cflLeft + j];
        } else {
          this._mhccpVec[0] = this._cflRef[0][this._cflAbove + i][Math.Max(0, this._cflLeft + j - 1)];
        }
        this._mhccpVec[1] = (int)Round2(a * a, this._bitDepth);
        long t = 0;
        for (var k = 0; k < 3; ++k) {
          t += this._MulFixed32Adapt(this._mhccpMultiParams[k], this._mhccpVec[k], MhccpBits);
        }
        this._currFrame[plane][startY + i][startX + j] = (ushort)this._Clip1(t);
      }
    }
  }

  /// <summary>7.13.7, Derive multi param process.</summary>
  private int[] _DeriveMultiParam(int plane, int w, int h) {
    var leftShift = 0L;
    var rightShift = 0L;
    for (var i = 0; i < 3; ++i) {
      this._deriveMultiParamB[i] = 0;
      for (var j = 0; j < 3; ++j) {
        this._deriveMultiParamAta[i][j] = 0;
      }
    }
    this._deriveMultiParamV[2] = 1 << (this._bitDepth - 1);
    long count = 0;
    for (var i = 1; i < (this._cflRefHeight >> this._subsamplingY) - 1; ++i) {
      for (var j = 1; j < (this._cflRefWidth >> this._subsamplingX) - 1; ++j) {
        if (i < this._cflAbove || j < this._cflLeft) {
          if (this._cflMhDir == 0) {
            this._deriveMultiParamV[0] = this._cflRef[0][i][j];
          } else if (this._cflMhDir == 1) {
            this._deriveMultiParamV[0] = this._cflRef[0][i - 1][j];
          } else {
            this._deriveMultiParamV[0] = this._cflRef[0][i][j - 1];
          }
          this._deriveMultiParamV[1] = (int)Round2((long)this._cflRef[0][i][j] * this._cflRef[0][i][j], this._bitDepth);
          long target = this._cflRef[1][i][j];
          for (var i0 = 0; i0 < 3; ++i0) {
            for (var i1 = i0; i1 < 3; ++i1) {
              this._deriveMultiParamAta[i0][i1] += (int)((long)this._deriveMultiParamV[i0] * this._deriveMultiParamV[i1]);
            }
            this._deriveMultiParamB[i0] += (int)(this._deriveMultiParamV[i0] * target);
          }
          ++count;
        }
      }
    }
    for (var i = 0; i < 2; ++i) {
      this._deriveMultiParamNewParams[i] = 0;
    }
    this._deriveMultiParamNewParams[2] = 1 << MhccpBits;
    if (count == 0) {
      return this._deriveMultiParamNewParams;
    }
    long matrixShift = MhccpBits + 6 - (long)2 * this._bitDepth - CeilLog2(count);
    if (matrixShift > 0) {
      leftShift = matrixShift;
      rightShift = 0;
    } else {
      leftShift = 0;
      rightShift = -matrixShift;
    }
    for (var i0 = 0; i0 < 3; ++i0) {
      for (var i1 = i0; i1 < 3; ++i1) {
        this._deriveMultiParamAta[i0][i1] = (this._deriveMultiParamAta[i0][i1] << (int)leftShift) >> (int)rightShift;
      }
      this._deriveMultiParamB[i0] = (this._deriveMultiParamB[i0] << (int)leftShift) >> (int)rightShift;
    }
    Copy(this._GaussianElimination(this._deriveMultiParamAta, this._deriveMultiParamB), this._deriveMultiParamNewParams);
    return this._deriveMultiParamNewParams;
  }

  /// <summary>7.13.8, Gaussian elimination process.</summary>
  private int[] _GaussianElimination(int[][] ata, Span<int> b) {
    var scale = 0L;
    var shift = 0;
    for (var i = 0; i < 3; ++i) {
      for (var j = 0; j < 3; ++j) {
        this._gaussianEliminationC[i][j] = j >= i ? ata[i][j] : ata[j][i];
      }
      this._gaussianEliminationC[i][i] += 2 << (this._bitDepth - 8);
      this._gaussianEliminationC[i][3] = b[i];
    }
    for (var i = 0; i < 3; ++i) {
      long diag = Math.Max(1, Math.Abs(this._gaussianEliminationC[i][i]));
      (scale, shift) = this._GetDivisionScaleShift(diag);
      for (var j = i + 1; j < 4; ++j) {
        this._gaussianEliminationC[i][j] = this._MulFixed32Adapt(this._gaussianEliminationC[i][j], (int)scale, shift);
      }
      for (var j = i + 1; j < 3; ++j) {
        long scaleFactor = this._gaussianEliminationC[j][i];
        for (var k = i + 1; k < 4; ++k) {
          this._gaussianEliminationC[j][k] -= this._MulFixed32Adapt((int)scaleFactor, this._gaussianEliminationC[i][k], MhccpBits);
        }
      }
    }
    for (var i = 0; i < 2; ++i) {
      this._gaussianEliminationParameters[i] = 0;
    }
    this._gaussianEliminationParameters[2] = this._gaussianEliminationC[2][3];
    for (var i = 2; i >= 0; --i) {
      this._gaussianEliminationParameters[i] = this._gaussianEliminationC[i][3];
      for (var j = i + 1; j < 3; ++j) {
        this._gaussianEliminationParameters[i] -= this._MulFixed32Adapt(this._gaussianEliminationC[i][j], this._gaussianEliminationParameters[j], MhccpBits);
      }
    }
    return this._gaussianEliminationParameters;
  }

  private int _GetQindex(int ignoreDeltaQ, int segmentId) {
    if (this._SegFeatureActiveIdx(segmentId, SegLvlAltQ)) {
      var data = this._featureData[segmentId][SegLvlAltQ];
      var qindex = this._baseQIdx + data;
      if (!(ignoreDeltaQ != 0) && this._deltaQPresent) {
        qindex = this._currentQIndex + data;
      }
      return Clip3(0, this._maxQ, qindex);
    }
    if (!(ignoreDeltaQ != 0) && this._deltaQPresent) {
      return this._currentQIndex;
    }
    return this._baseQIdx;
  }

  /// <summary>7.13.3.3, Predict refine mv process.</summary>
  private Av2Mv[] _OffsetRefinemv(Span<Av2Mv> srcMvs, int dx, int dy) {
    this._offsetRefinemvDstMvs[0][0] = srcMvs[0][0] + dy * 8;
    this._offsetRefinemvDstMvs[0][1] = srcMvs[0][1] + dx * 8;
    this._offsetRefinemvDstMvs[1][0] = srcMvs[1][0] - dy * 8;
    this._offsetRefinemvDstMvs[1][1] = srcMvs[1][1] - dx * 8;
    return this._offsetRefinemvDstMvs;
  }

  /// <summary>7.13.3.6, Search refine mv process.</summary>
  private int _GetSad(int w, int h, int ds) {
    var sad = 0;
    for (var i = 0; i < h; i += 1 + ds) {
      for (var j = 0; j < w; ++j) {
        sad += Math.Abs(this._Clip1(this._preds[0][i][j]) - this._Clip1(this._preds[1][i][j]));
      }
    }
    return sad;
  }

  /// <summary>7.13.3.6, Search refine mv process.</summary>
  private int _SadRefinemv(int x, int y, int w, int h, int dx, int dy, Span<Av2Mv> candMvs, Span<int> refFrames) {
    var mvs = this._OffsetRefinemv(candMvs, dx, dy);
    this._MakeInterPredictions(x, y, w, h, mvs, refFrames, true);
    return this._GetSad(w, h, 1) >> (this._bitDepth - 8);
  }

  /// <summary>7.13.3.8, Predict optflow block process.</summary>
  private Av2Mv _PrepareOptflowTransl(int plane, int refList, int j, int i) {
    var subX = (plane > 0) ? this._subsamplingX : 0;
    var subY = (plane > 0) ? this._subsamplingY : 0;
    var r = i >> (2 - subY);
    var c = j >> (2 - subX);
    return this._opflMvs[r][c][refList];
  }

  /// <summary>7.13.3.12, Compute optflow motion vector process.</summary>
  private int[] _DivideAndRoundArray(Span<int> sol, long den, long shift) {
    var invDen = 0L;
    var denShift = 0L;
    if (den == 1) {
      invDen = 1;
      denShift = 0;
    } else {
      var result1 = this._ResolveDivisor(den);
      denShift = result1.Item1;
      invDen = result1.Item2;
    }
    long invDenMsb = FloorLog2(invDen);
    for (var i = 0; i < 2; ++i) {
      this._divideAndRoundArrayResult[i] = 0;
      if (sol[i] != 0) {
        long sgn = (sol[i] > 0 ? 1 : 0);
        long tmp = sgn != 0 ? sol[i] : -sol[i];
        long numRedBits = Math.Max((long)0, FloorLog2(tmp) + invDenMsb + 4 - MaxLsBits);
        if (numRedBits > 0) {
          tmp = Round2Signed(tmp, (int)numRedBits);
        }
        long incBits = shift + numRedBits - denShift;
        if (incBits <= -31) {
          tmp = Round2Signed(tmp, (int)(-incBits - 30));
          long mult = tmp * invDen;
          tmp = Round2Signed(mult, 30);
        } else {
          long mult = tmp * invDen;
          if (incBits >= 0) {
            tmp = mult << (int)incBits;
          } else {
            tmp = Round2Signed(mult, (int)(-incBits));
          }
        }
        this._divideAndRoundArrayResult[i] = sgn != 0 ? (int)tmp : (int)(-tmp);
      }
    }
    return this._divideAndRoundArrayResult;
  }

  /// <summary>7.13.3.14, Predict subblock process.</summary>
  private int _GetMask(int plane, int i, int j) {
    var m = 0;
    var subX = (plane > 0) ? this._subsamplingX : 0;
    var subY = (plane > 0) ? this._subsamplingY : 0;
    var lastX = (this._miCols * MiSize >> subX) - 1;
    var lastY = (this._miRows * MiSize >> subY) - 1;
    var refY0 = this._refStartY[0] + i;
    var refY1 = this._refStartY[1] + i;
    var refX0 = this._refStartX[0] + j;
    var refX1 = this._refStartX[1] + j;
    var ref0Onscreen = refX0 >= 0 && refX0 <= lastX && refY0 >= 0 && refY0 <= lastY;
    var ref1Onscreen = refX1 >= 0 && refX1 <= lastX && refY1 >= 0 && refY1 <= lastY;
    if (ref0Onscreen && !ref1Onscreen) {
      m = 2;
    } else if (ref1Onscreen && !ref0Onscreen) {
      m = 0;
    } else {
      m = 1;
    }
    return m;
  }

  /// <summary>7.13.3.23, Warp estimation process.</summary>
  private long _LsProduct(long a, long b) {
    return ((a * b) >> 2) + (a + b);
  }

  /// <summary>7.13.3.23, Warp estimation process.</summary>
  private (long, long) _GetWarpTranslation(Span<int> parameters, int refList) {
    long w4 = Num4x4BlocksWide[this._miSize];
    long h4 = Num4x4BlocksHigh[this._miSize];
    long midY = (long)this._miRow * 4 + h4 * 2 - 1;
    long midX = (long)this._miCol * 4 + w4 * 2 - 1;
    long mvx = this._blockMvs[refList][1];
    long mvy = this._blockMvs[refList][0];
    long vx = mvx * (1 << (WarpedmodelPrecBits - 3)) - (midX * (parameters[2] - (1 << WarpedmodelPrecBits)) + midY * parameters[3]);
    long vy = mvy * (1 << (WarpedmodelPrecBits - 3)) - (midX * parameters[4] + midY * (parameters[5] - (1 << WarpedmodelPrecBits)));
    long cx = Clip3((long)(-WarpedmodelTransClamp), (long)(WarpedmodelTransClamp - (1 << WarpParamReduceBits)), vx);
    long cy = Clip3((long)(-WarpedmodelTransClamp), (long)(WarpedmodelTransClamp - (1 << WarpParamReduceBits)), vy);
    return (cx, cy);
  }

  /// <summary>7.13.3.23, Warp estimation process.</summary>
  private int[] _ReduceWarpModel(Span<int> parameters) {
    var maxValue = (1 << (WarpedmodelPrecBits - 1)) - (1 << WarpParamReduceBits);
    var minValue = -maxValue;
    this._reduceWarpModelReducedParams[0] = parameters[0];
    this._reduceWarpModelReducedParams[1] = parameters[1];
    for (var i = 2; i < 6; ++i) {
      var offset = (i == 2 || i == 5) ? (1 << WarpedmodelPrecBits) : 0;
      var original = parameters[i] - offset;
      var clamped = Clip3(minValue, maxValue, original);
      var rounded = Round2Signed(clamped, WarpParamReduceBits) << WarpParamReduceBits;
      this._reduceWarpModelReducedParams[i] = rounded + offset;
    }
    return this._reduceWarpModelReducedParams;
  }

  /// <summary>7.13.3.24, Extend warp estimation process.</summary>
  private bool _IsGlobalMvBlock(int mvRow, int mvCol, int mvList) {
    var candMode = this._yModes[mvRow][mvCol];
    var candSize = this._miSizes[this._planeStart][mvRow][mvCol];
    return this._IsGlobalMvCand(candMode, candSize, this._refFrames[mvRow][mvCol * 2 + mvList]);
  }

  /// <summary>7.13.3.24, Extend warp estimation process.</summary>
  private bool _IsGlobalMvCand(int candMode, int candSize, int candRef) {
    var large = (Math.Min(BlockWidth[candSize], BlockHeight[candSize]) >= 8);
    return (candMode == Globalmv || candMode == GlobalGlobalmv) && this._gmType[candRef] > Identity && large;
  }

  /// <summary>7.13.3.25, Block adaptive weighted prediction process.</summary>
  private long _ResolveDivision(long N, long D, int shift) {
    var fD = 0L;
    var fN = 0L;
    var ret = 0L;
    long signN = (N < 0 ? 1 : 0);
    N = Math.Abs(N);
    long shiftN = FloorLog2(N);
    long shiftD = FloorLog2(D);
    long eD = D - (1 << (int)shiftD);
    if (shiftD > DivLutBits) {
      fD = Round2(eD, (int)(shiftD - DivLutBits));
    } else {
      fD = eD << ((int)(DivLutBits - shiftD));
    }
    if (shiftN > DivLutBits) {
      fN = Round2(N, (int)(shiftN - DivLutBits));
    } else {
      fN = N << ((int)(DivLutBits - shiftN));
    }
    long shiftAdd = shiftD - shiftN - shift;
    if (shiftAdd <= 1) {
      long shift0 = (DivLutPrecBits + DivLutBits + shiftAdd);
      if (shift0 >= 0) {
        ret = (DivLut[(int)fD] * fN) >> (int)shift0;
      } else {
        ret = (2 << shift) - 1;
      }
    } else {
      ret = 0;
    }
    ret = Math.Min((long)((2 << shift) - 1), ret);
    if (signN != 0) {
      ret = -ret;
    }
    return ret;
  }

  /// <summary>7.13.6, MHCCP process.</summary>
  private int _MulFixed32Adapt(int a, int b, int shift) {
    var bitsA = FloorLog2(Math.Abs(a)) + 1;
    var bitsB = FloorLog2(Math.Abs(b)) + 1;
    var need = Math.Max(0, bitsA + bitsB - 29);
    var s1 = need >> 1;
    var s2 = need - s1;
    var adj = shift - (s1 + s2);
    var prod = (a >> s1) * (b >> s2);
    if (adj <= 0) {
      return prod;
    } else if (adj > 29) {
      return 0;
    } else {
      return Round2Signed(prod, adj);
    }
  }

  /// <summary>7.13.7, Derive multi param process.</summary>
  private bool _CflRefLumaAvail(int i, int j, int w, int h) {
    return (i < this._cflAbove || j < this._cflLeft + w) && (i < this._cflAbove + h || j < this._cflLeft);
  }

  /// <summary>7.13.8, Gaussian elimination process.</summary>
  private (long, int) _GetDivisionScaleShift(long denom) {
    var shift = FloorLog2(denom);
    long normDiff = Clip3((long)1, (long)32767, Round2(denom << DivPrecBits, shift)) & ((1 << DivPrecBits) - 1);
    long index = normDiff >> (DivPrecBits - DivSlotBits);
    long normDiff2 = normDiff - DivisionPow2O[(int)index];
    long scale = ((DivisionPow2W[(int)index] * ((normDiff2 * normDiff2) >> DivPrecBits)) >> DivPrecBitsPow2) - (normDiff2 >> 1) + DivisionPow2B[(int)index];
    scale = scale << (MhccpBits - DivPrecBits);
    return (scale, shift);
  }

  /// <summary>7.14.2, Dequantization functions.</summary>
  private int _Qlookup(int q) {
    if (q < 25) {
      return AcQlookup[q];
    } else {
      return AcQlookup[((q - 1) % 24) + 1] << ((q - 1) / 24);
    }
  }

  /// <summary>7.14.2, Dequantization functions.</summary>
  private int _GetQ(int qindex, int delta) {
    if ((qindex == 0) && (delta <= 0)) {
      return AcQlookup[0];
    }
    var qClamped = Clip3(1, this._maxQ, qindex + delta);
    return this._Qlookup(qClamped);
  }
}
