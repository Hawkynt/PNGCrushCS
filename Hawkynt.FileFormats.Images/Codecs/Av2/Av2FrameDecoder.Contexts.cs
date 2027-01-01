using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxUseIntrabc() {
    var ctx = 0;
    for (var n = 0; n < this._nNum; ++n) {
      if (this._refFrames[this._nPos[n][0]][this._nPos[n][1] * 2] == IntraFrame && this._isInters[this._nPos[n][0]][this._nPos[n][1]] != 0) {
        ctx += 1;
      }
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxMorphPred() {
    var ctx = 0;
    for (var n = 0; n < this._nNum; ++n) {
      ctx += this._morphPreds[this._nPos[n][0]][this._nPos[n][1]];
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxYMode() {
    var ctx = ((this._GetJointMode(0) >= NonDirectionalModesCount ? 1 : 0)) + ((this._GetJointMode(1) >= NonDirectionalModesCount ? 1 : 0));
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxIsCfl() {
    var ctx = 0;
    if (this._availUChroma && this._uvCfls[this._chromaMiRow - 1][this._chromaMiCol] != 0) {
      ctx += 1;
    }
    if (this._availLChroma && this._uvCfls[this._chromaMiRow][this._chromaMiCol - 1] != 0) {
      ctx += 1;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxFscMode() {
    var ctx = 0;
    if (this._frameIsIntra || this._regionType == IntraRegion) {
      ctx = 0;
      for (var n = 0; n < this._nNum; ++n) {
        ctx += this._fscModes[this._nPos[n][0]][this._nPos[n][1]];
      }
    } else {
      ctx = 3;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxMrlIndex() {
    var ctx = 0;
    for (var n = 0; n < this._nNum; ++n) {
      ctx += (this._usesMrls[this._nPos[n][0]][this._nPos[n][1]] > 0 ? 1 : 0);
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxMrlSecIndex() {
    var ctx = 0;
    for (var n = 0; n < this._nNum; ++n) {
      ctx += (this._usesMrls[this._nPos[n][0]][this._nPos[n][1]] == 2 ? 1 : 0);
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxRegionType(int num4x4wide, int num4x4high) {
    var ctx = 0;
    var numSamples = (num4x4wide * 4) * (num4x4high * 4);
    if (numSamples <= 128) {
      ctx = 0;
    } else if (numSamples <= 512) {
      ctx = 1;
    } else if (numSamples <= 1024) {
      ctx = 2;
    } else {
      ctx = 3;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxCdefIndex0(int cdefSize4, int cdefMask4) {
    var ctx = 0;
    var cnt = 0;
    var leftCol = (this._miCol - cdefSize4) & cdefMask4;
    var leftRow = this._miRow & cdefMask4;
    if (leftCol >= this._miColStart) {
      ctx += (this._cdefIdx[leftRow][leftCol] == 0 ? 1 : 0);
      cnt += 1;
    }
    var aboveCol = this._miCol & cdefMask4;
    var aboveRow = (this._miRow - cdefSize4) & cdefMask4;
    var shift = MiWidthLog2[this._sbSize];
    var curSbRow = this._miRow >> shift;
    var aboveSbRow = aboveRow >> shift;
    if (aboveRow >= this._miRowStart && aboveSbRow == curSbRow) {
      ctx += (this._cdefIdx[aboveRow][aboveCol] == 0 ? 1 : 0);
      cnt += 1;
    }
    if (ctx != 0 && cnt == ctx) {
      ctx += 1;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxDoSplit(int r, int c, int bSize) {
    var bsw = Math.Max(MiWidthLog2[bSize], 1);
    var bsh = Math.Max(MiHeightLog2[bSize], 1);
    var ctx1 = MiHeightLog2[this._leftMiSizes[this._planeStart][r]] < bsh;
    var ctx2 = MiWidthLog2[this._aboveMiSizes[this._planeStart][c]] < bsw;
    var ctx = PartitionSizeAdjust[bSize] * 4 + (ctx1 ? 1 : 0) * 2 + (ctx2 ? 1 : 0);
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxDoSquareSplit(int r, int c, int bSize) {
    var bsw = MiWidthLog2[bSize];
    var bsh = MiHeightLog2[bSize];
    var above = this._availU && (MiWidthLog2[this._miSizes[this._planeStart][r - 1][c]] < bsw);
    var left = this._availL && (MiHeightLog2[this._miSizes[this._planeStart][r][c - 1]] < bsh);
    var ctx = (bSize == Block256x256 ? 4 : 0) + (left ? 1 : 0) * 2 + (above ? 1 : 0);
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxRectType(int r, int c, int bSize) {
    var bsw = Math.Max(MiWidthLog2[bSize], 1);
    var bsh = Math.Max(MiHeightLog2[bSize], 1);
    var ctx1 = MiHeightLog2[this._leftMiSizes[this._planeStart][r]] < bsh;
    var ctx2 = MiWidthLog2[this._aboveMiSizes[this._planeStart][c]] < bsw;
    var ctx = PartitionSizeAdjustRectType[bSize] * 4 + (ctx1 ? 1 : 0) * 2 + (ctx2 ? 1 : 0);
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxDoExtPartition(int r, int c, int bSize, int rectType) {
    var ctx1 = false;
    var ctx2 = false;
    if (rectType == RectHorz) {
      var bsh = Math.Max(MiHeightLog2[bSize] - 1, 1);
      ctx1 = MiHeightLog2[this._leftMiSizes[this._planeStart][r]] < bsh;
      ctx2 = MiHeightLog2[this._leftMiSizes[this._planeStart][r + (Num4x4BlocksHigh[bSize] >> 1)]] < bsh;
    } else {
      var bsw = Math.Max(MiWidthLog2[bSize] - 1, 1);
      ctx1 = MiWidthLog2[this._aboveMiSizes[this._planeStart][c]] < bsw;
      ctx2 = MiWidthLog2[this._aboveMiSizes[this._planeStart][c + (Num4x4BlocksWide[bSize] >> 1)]] < bsw;
    }
    var adjSize = PartitionSizeAdjust[bSize];
    var ctx = adjSize * 4 + (ctx1 ? 1 : 0) * 2 + (ctx2 ? 1 : 0);
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxSegmentId(int prevUL, int prevU, int prevL) {
    var ctx = 0;
    if (prevUL < 0) {
      ctx = 0;
    } else if ((prevUL == prevU) && (prevUL == prevL)) {
      ctx = 2;
    } else if ((prevUL == prevU) || (prevUL == prevL) || (prevU == prevL)) {
      ctx = 1;
    } else {
      ctx = 0;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxUseMostProbablePrecision() {
    var ctx = 0;
    for (var n = 0; n < this._nNum; ++n) {
      if (this._useMostProbablePrecisions[this._nPos[n][0]][this._nPos[n][1]] != 0) {
        ctx += 1;
      }
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxPbMvPrecision() {
    var ctx = 0;
    for (var n = 0; n < this._nNum; ++n) {
      if (this._mvPrecisions[this._nPos[n][0]][this._nPos[n][1]] < this._frameMvPrecision) {
        ctx = 1;
      }
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxUseAmvd() {
    var index = 0;
    if (this._yMode == NearNewmv) {
      index = this._useOptflow ? 2 : 0;
    } else if (this._yMode == NewNearmv) {
      index = this._useOptflow ? 3 : 1;
    } else if (this._yMode == Newmv) {
      index = 4;
    } else if (this._yMode == JointNewmv) {
      index = this._useOptflow ? 6 : 5;
    } else {
      index = this._useOptflow ? 8 : 7;
    }
    var ctx = 0;
    for (var n = 0; n < this._nNumBuf; ++n) {
      ctx += (this._nRefFrame[n][0] == this._refFrame[0] && this._usesAmvds[this._nPosBuf[n][0]][this._nPosBuf[n][1]] != 0 ? 1 : 0);
    }
    return index * 3 + ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxIsInter() {
    var ctx = 0;
    if (this._nNumBuf == 2) {
      ctx = (this._nIntra[0] != 0 && this._nIntra[1] != 0) ? 3 : (this._nIntra[0] != 0 || this._nIntra[1] != 0 ? 1 : 0);
    } else if (this._nNumBuf == 1) {
      ctx = 2 * this._nIntra[0];
    } else {
      ctx = 0;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxUseDip() {
    var ctx = 0;
    for (var n = 0; n < this._nNum; ++n) {
      ctx += this._useDip[this._nPos[n][0]][this._nPos[n][1]];
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxTipMode() {
    var ctx = 0;
    for (var n = 0; n < this._nNumBuf; ++n) {
      ctx += (this._nRefFrame[n][0] == TipFrame ? 1 : 0);
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxCompMode() {
    var ctx = 0;
    if (this._nNumBuf == 2) {
      if (this._nSingle[0] != 0 && this._nSingle[1] != 0) {
        ctx = (this._CheckBackward(this._nRefFrame[0][0]) ^ this._CheckBackward(this._nRefFrame[1][0]) ? 1 : 0);
      } else if (this._nSingle[0] != 0) {
        ctx = 2 + ((this._CheckBackward(this._nRefFrame[0][0]) || this._nIntra[0] != 0 ? 1 : 0));
      } else if (this._nSingle[1] != 0) {
        ctx = 2 + ((this._CheckBackward(this._nRefFrame[1][0]) || this._nIntra[1] != 0 ? 1 : 0));
      } else {
        ctx = 4;
      }
    } else if (this._nNumBuf == 1) {
      if (this._nSingle[0] != 0) {
        ctx = (this._CheckBackward(this._nRefFrame[0][0]) ? 1 : 0);
      } else {
        ctx = 3;
      }
    } else {
      ctx = 1;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxSkipMode() {
    var ctx = 0;
    for (var n = 0; n < this._nNumBuf; ++n) {
      ctx += this._skipModes[this._nPosBuf[n][0]][this._nPosBuf[n][1]];
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxSkipFlag() {
    var ctx = 0;
    for (var n = 0; n < this._nNumBuf; ++n) {
      ctx += this._skips[this._nPosBuf[n][0]][this._nPosBuf[n][1]];
    }
    if (this._skipMode) {
      ctx += (SkipContexts >> 1);
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxCompRef(int reference) {
    var ctx = 0;
    var thisRefCount = this._CountRefs(reference);
    var nextRefsCount = 0;
    for (var i = reference + 1; i < this._numTotalRefs; ++i) {
      nextRefsCount += this._CountRefs(i);
    }
    if (thisRefCount == nextRefsCount) {
      ctx = 1;
    } else if (thisRefCount < nextRefsCount) {
      ctx = 0;
    } else {
      ctx = 2;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private bool _CtxIsJoint() {
    var firstDist = Math.Abs(this._GetRelativeDist(this._orderHints[this._refFrame[0]], this._orderHint));
    var secondDist = Math.Abs(this._GetRelativeDist(this._orderHints[this._refFrame[1]], this._orderHint));
    var ctx = this._IsSameSide() || firstDist != secondDist || (this._orderHints[this._refFrame[0]] == RestrictedOh) != (this._orderHints[this._refFrame[1]] == RestrictedOh);
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxUseRefinemv() {
    var ctx = 1 + (this._yMode - NearNearmv) + 6 * (this._useOptflow ? 1 : 0);
    if (this._useOptflow && this._yMode > GlobalGlobalmv) {
      ctx -= 1;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxInterpFilter() {
    var ctx = (this._IsInterRefFrame(this._refFrame[1]) ? 1 : 0) * 4;
    var leftType = 3;
    var aboveType = 3;
    if (this._nNum > 0) {
      if (this._refFrames[this._nPos[0][0]][this._nPos[0][1] * 2] == this._refFrame[0] || this._refFrames[this._nPos[0][0]][this._nPos[0][1] * 2 + 1] == this._refFrame[0]) {
        leftType = this._interpFilters[this._nPos[0][0]][this._nPos[0][1]];
      }
    }
    if (this._nNum > 1) {
      if (this._refFrames[this._nPos[1][0]][this._nPos[1][1] * 2] == this._refFrame[0] || this._refFrames[this._nPos[1][0]][this._nPos[1][1] * 2 + 1] == this._refFrame[0]) {
        aboveType = this._interpFilters[this._nPos[1][0]][this._nPos[1][1]];
      }
    }
    if (leftType == aboveType) {
      ctx += leftType;
    } else if (leftType == 3) {
      ctx += aboveType;
    } else if (aboveType == 3) {
      ctx += leftType;
    } else {
      ctx += 3;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxUseLocalWarp() {
    var ctx = 0;
    var hasWarp = 0;
    for (var n = 0; n < this._nNum; ++n) {
      var m = this._motionModes[this._nPos[n][0]][this._nPos[n][1]];
      if (m >= Localwarp) {
        hasWarp = 1;
      }
      if (m == Localwarp) {
        ctx += 1;
      }
    }
    ctx += hasWarp;
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxUseExtendWarp() {
    var ctx = 0;
    for (var n = 0; n < this._nNum; ++n) {
      if (this._motionModes[this._nPos[n][0]][this._nPos[n][1]] >= Localwarp) {
        ctx += 1;
      }
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxAllZero(int plane, int txSz, int x4, int y4, int w4, int h4) {
    var ctx = 0;
    var maxX4 = this._miCols;
    var maxY4 = this._miRows;
    if (plane > 0) {
      maxX4 = maxX4 >> this._subsamplingX;
      maxY4 = maxY4 >> this._subsamplingY;
    }
    var w = TxWidth[txSz];
    var h = TxHeight[txSz];
    var bsize = this._GetPlaneResidualSize(plane > 0 ? this._chromaMiSize : this._miSize, plane);
    var bw = BlockWidth[bsize];
    var bh = BlockHeight[bsize];
    if (plane == 0) {
      var top = 0;
      var left = 0;
      for (var k = 0; k < w4; ++k) {
        if (x4 + k < maxX4) {
          top |= this._aboveLevelContext[plane][x4 + k];
        }
      }
      for (var k = 0; k < h4; ++k) {
        if (y4 + k < maxY4) {
          left |= this._leftLevelContext[plane][y4 + k];
        }
      }
      top = Math.Min(top, 4);
      left = Math.Min(left, 4);
      if (this._fscMode && this._enableFsc) {
        ctx = TxbSkipContexts - 1;
      } else if (bw == w && bh == h) {
        ctx = 0;
      } else {
        ctx = (top + left + 3) >> 1;
      }
    } else {
      var above = 0;
      var left = 0;
      for (var i = 0; i < w4; ++i) {
        if (x4 + i < maxX4) {
          above |= this._aboveLevelContext[plane][x4 + i];
          above |= this._aboveDcContext[plane][x4 + i];
        }
      }
      for (var i = 0; i < h4; ++i) {
        if (y4 + i < maxY4) {
          left |= this._leftLevelContext[plane][y4 + i];
          left |= this._leftDcContext[plane][y4 + i];
        }
      }
      ctx = ((above != 0 ? 1 : 0)) + ((left != 0 ? 1 : 0));
      if (plane == 2) {
        if (bw * bh > w * h) {
          ctx += 3;
        }
        if (this._eobU != 0) {
          ctx += 6;
        }
      } else {
        ctx += 6;
      }
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxCoeffBase(int plane, int txSz, int txClass, int row, int col, int c, int isLf, int isHidden) {
    var uvCtx = 0;
    var lfCtx = 0;
    var hfCtx = 0;
    var adjTxSz = AdjustedTxSize[txSz];
    var width = TxWidth[adjTxSz];
    var height = TxHeight[adjTxSz];
    var mag = 0;
    var num = SigRefDiffOffsetNum;
    if (plane > 0) {
      num = txClass == TxClass2d ? 3 : 2;
    }
    for (var idx = 0; idx < num; ++idx) {
      var refRow = row + SigRefDiffOffset[txClass][idx][0];
      var refCol = col + SigRefDiffOffset[txClass][idx][1];
      var magLimit = (isLf != 0 && (txClass == TxClass2d || idx < 2) && !(isHidden != 0 && c == 0)) ? 5 : 3;
      if (refRow < height && refCol < width) {
        mag += Math.Min(this._level[refRow][refCol], magLimit);
      }
    }
    var ctx = (mag + 1) >> 1;
    if (plane > 0) {
      var ctx2 = Math.Min(ctx, 3);
      if (txClass != TxClass2d) {
        uvCtx = ctx2 + LfSigCoefContexts2dUv;
      } else {
        uvCtx = (plane == 1) ? ctx2 : ctx2 + 4;
      }
    } else if (isLf != 0) {
      if (txClass == TxClass2d) {
        if (c == 0) {
          lfCtx = Math.Min(ctx, 8);
        } else if (row + col < 2) {
          lfCtx = Math.Min(ctx, 6) + 9;
        } else {
          lfCtx = Math.Min(ctx, 4) + 16;
        }
      } else {
        var idx = txClass == TxClassHoriz ? col : row;
        if (idx == 0) {
          lfCtx = LfSigCoefContexts2d + Math.Min(ctx, 6);
        } else {
          lfCtx = LfSigCoefContexts2d + 7 + Math.Min(ctx, 4);
        }
      }
    } else {
      var ctx2 = Math.Min(ctx, 4);
      if (txClass == TxClass2d) {
        if (row + col < 6) {
          hfCtx = ctx2;
        } else if (row + col < 8) {
          hfCtx = ctx2 + 5;
        } else {
          hfCtx = ctx2 + 10;
        }
      } else {
        hfCtx = ctx2 + 15;
      }
    }
    if (isHidden != 0 && c == 0) {
      return Math.Min(ctx, 4);
    }
    if (plane > 0) {
      return uvCtx;
    }
    return isLf != 0 ? lfCtx : hfCtx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxCoeffBaseEob(int txSz, int c) {
    var ctx = 0;
    var adjTxSz = AdjustedTxSize[txSz];
    var bwl = TxWidthLog2[adjTxSz];
    var height = TxHeight[adjTxSz];
    if (c == 0) {
      ctx = SigCoefContextsEob - 4;
    } else if (c <= (height << bwl) / 8) {
      ctx = SigCoefContextsEob - 3;
    } else if (c <= (height << bwl) / 4) {
      ctx = SigCoefContextsEob - 2;
    } else {
      ctx = SigCoefContextsEob - 1;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxCoeffBaseBob(int bob, int segEob) {
    var ctx = 0;
    if (bob <= (segEob >> 3)) {
      ctx = 0;
    } else if (bob <= (segEob >> 2)) {
      ctx = 1;
    } else {
      ctx = 2;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxCoeffBaseIdtx(int row, int col) {
    var mag = 0;
    if (col > 0) {
      mag += Math.Min(3, this._level[row][col - 1]);
    }
    if (row > 0) {
      mag += Math.Min(3, this._level[row - 1][col]);
    }
    return mag;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxCoeffBrIdtx(int row, int col) {
    var mag = 0;
    if (col > 0) {
      mag += Math.Min(MaxBaseBrRange - 1, this._level[row][col - 1]);
    }
    if (row > 0) {
      mag += Math.Min(MaxBaseBrRange - 1, this._level[row - 1][col]);
    }
    mag = Math.Min(mag, 6);
    return mag;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxIdtxSign(int txSz, int row, int col) {
    var ctx = 0;
    var adjTxSz = AdjustedTxSize[txSz];
    var txw = TxWidth[adjTxSz];
    var signc = 0;
    if (col > 0) {
      signc += this._quantSign[row * txw + col - 1];
    }
    if (row > 0) {
      signc += this._quantSign[(row - 1) * txw + col];
    }
    if (col > 0 && row > 0) {
      signc += this._quantSign[(row - 1) * txw + col - 1];
    }
    if (signc > 2) {
      ctx = 5;
    } else if (signc < -2) {
      ctx = 6;
    } else if (signc > 0) {
      ctx = 1;
    } else if (signc < 0) {
      ctx = 2;
    } else {
      ctx = 0;
    }
    if (this._level[row][col] > CoeffBaseRange && ctx != 0) {
      ctx += 2;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxDcSign(int plane, int x4, int y4, int w4, int h4) {
    var ctx = 0;
    var maxX4 = this._miCols;
    var maxY4 = this._miRows;
    var dcSign = 0;
    for (var k = 0; k < w4; ++k) {
      if (x4 + k < maxX4) {
        var sign = this._aboveDcContext[plane][x4 + k];
        if (sign == 1) {
          --dcSign;
        } else if (sign == 2) {
          ++dcSign;
        }
      }
    }
    for (var k = 0; k < h4; ++k) {
      if (y4 + k < maxY4) {
        var sign = this._leftDcContext[plane][y4 + k];
        if (sign == 1) {
          --dcSign;
        } else if (sign == 2) {
          ++dcSign;
        }
      }
    }
    if (dcSign < 0) {
      ctx = 1;
    } else if (dcSign > 0) {
      ctx = 2;
    } else {
      ctx = 0;
    }
    return ctx;
  }

  /// <summary>8.3.2, CDF selection process.</summary>
  private int _CtxCoeffBr(int plane, int txSz, int txClass, int pos, int isLf) {
    var adjTxSz = AdjustedTxSize[txSz];
    var bwl = TxWidthLog2[adjTxSz];
    var txw = TxWidth[adjTxSz];
    var txh = TxHeight[adjTxSz];
    var row = pos >> bwl;
    var col = pos - (row << bwl);
    var mag = 0;
    var num = txClass != TxClass2d && plane > 0 ? 2 : 3;
    for (var idx = 0; idx < num; ++idx) {
      var refRow = row + MagRefOffsetWithTxClass[txClass][idx][0];
      var refCol = col + MagRefOffsetWithTxClass[txClass][idx][1];
      if (refRow < txh && refCol < txw) {
        mag += Math.Min(this._level[refRow][refCol], MaxBaseBrRange - 1);
      }
    }
    mag = Math.Min((mag + 1) >> 1, 6);
    if (plane > 0) {
      return Math.Min(mag, 3);
    }
    if (pos == 0) {
      return txClass != 0 ? mag + 7 : mag;
    }
    return isLf != 0 ? mag + 7 : mag;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxInterTxType(int txSz, int eob) {
    var bwl = Math.Min(TxWidthLog2[txSz], 5);
    var eoby = (eob - 1) >> bwl;
    var eobx = (eob - 1) - (eoby << bwl);
    var diag = eobx + eoby;
    var ctx = 0;
    if (diag < 2) {
      ctx = 1;
    } else if (diag > (Math.Min(TxWidth[txSz], 32) + Math.Min(TxHeight[txSz], 32) - 4)) {
      ctx = 2;
    }
    var sqrSz = TxSizeSqr[txSz];
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxInterTxTypeOffset(int txSz, int eob) {
    var bwl = Math.Min(TxWidthLog2[txSz], 5);
    var eoby = (eob - 1) >> bwl;
    var eobx = (eob - 1) - (eoby << bwl);
    var diag = eobx + eoby;
    var ctx = 0;
    if (diag < 2) {
      ctx = 1;
    } else if (diag > (TxWidth[txSz] + TxHeight[txSz] - 4)) {
      ctx = 2;
    }
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxCompGroupIdx() {
    var bckOrderHint = this._orderHints[this._refFrame[0]];
    var fwdOrderHint = this._orderHints[this._refFrame[1]];
    var bck = Math.Abs(this._GetRelativeDist(this._orderHint, fwdOrderHint));
    var fwd = Math.Abs(this._GetRelativeDist(bckOrderHint, this._orderHint));
    var offset = (fwd == bck);
    this._ctxCompGroupIdxCtxs[0] = 0;
    this._ctxCompGroupIdxCtxs[1] = 0;
    for (var n = 0; n < this._nNumBuf; ++n) {
      if (!(this._nSingle[n] != 0)) {
        this._ctxCompGroupIdxCtxs[n] = this._compGroupIdxs[this._nPosBuf[n][0]][this._nPosBuf[n][1]];
      } else if (this._nRefFrame[n][0] == this._furthestFuture) {
        this._ctxCompGroupIdxCtxs[n] = 2;
      }
    }
    var ctx0 = this._ctxCompGroupIdxCtxs[0];
    var ctx1 = this._ctxCompGroupIdxCtxs[1];
    var ctx = ctx1 + ctx0 + ((Math.Min(ctx1, ctx0) > 0 ? 1 : 0)) + (offset ? 1 : 0) * 6;
    return ctx;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CtxCcsoBlk(int plane, int blkW4, int shiftRow, int shiftCol) {
    var ctx = 0;
    if (this._miCol - blkW4 >= this._miColStart) {
      ctx = 2 * this._ccsoBlks[plane][this._miRow >> shiftRow][(this._miCol - blkW4) >> shiftCol];
    } else {
      ctx = 0;
    }
    return ctx;
  }
}
