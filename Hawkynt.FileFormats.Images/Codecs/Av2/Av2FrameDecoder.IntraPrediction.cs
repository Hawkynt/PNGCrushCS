using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  /// <summary>7.12.2.3, Generate points from corners process.</summary>
  private void _GeneratePointsFromCorners(int iter) {
    long bw4 = Num4x4BlocksWide[this._miSize];
    long bh4 = Num4x4BlocksHigh[this._miSize];
    this._cornersFound = 0;
    this._WarpCorner(-1, -1, iter);
    this._WarpCorner(-1, (int)(bw4 - 1), iter);
    this._WarpCorner((int)(bh4 - 1), -1, 0);
    if (this._cornersFound != 3) {
      return;
    }
    long allMvsSame = 1;
    for (var n = 0; n < this._cornersFound; ++n) {
      for (var c = 0; c < 2; ++c) {
        this._generatePointsFromCornersRefPts[n][c] = (this._cornerPts[n][c] << WarpedmodelPrecBits) + (this._cornerMvs[n][c] << GmTransOnlyPrecDiff);
        if (this._cornerMvs[n][c] != this._cornerMvs[0][c]) {
          allMvsSame = 0;
        }
      }
    }
    if (allMvsSame != 0) {
      return;
    }
    for (var n = 0; n < this._cornersFound; ++n) {
      if (this._generatePointsFromCornersRefPts[n][0] < 0 || this._generatePointsFromCornersRefPts[n][1] < 0) {
        return;
      }
    }
    long widthLog2 = MiWidthLog2[this._miSize] + MiSizeLog2;
    long heightLog2 = MiHeightLog2[this._miSize] + MiSizeLog2;
    long y0 = this._cornerPts[0][0];
    long x0 = this._cornerPts[0][1];
    for (var i = 0; i < 6; ++i) {
      this._generatePointsFromCornersWmmat[i] = 0;
    }
    this._generatePointsFromCornersWmmat[2] = (this._generatePointsFromCornersRefPts[1][1] - this._generatePointsFromCornersRefPts[0][1]) >> (int)widthLog2;
    this._generatePointsFromCornersWmmat[4] = (this._generatePointsFromCornersRefPts[1][0] - this._generatePointsFromCornersRefPts[0][0]) >> (int)widthLog2;
    this._generatePointsFromCornersWmmat[3] = (this._generatePointsFromCornersRefPts[2][1] - this._generatePointsFromCornersRefPts[0][1]) >> (int)heightLog2;
    this._generatePointsFromCornersWmmat[5] = (this._generatePointsFromCornersRefPts[2][0] - this._generatePointsFromCornersRefPts[0][0]) >> (int)heightLog2;
    long wmmat0 = this._generatePointsFromCornersRefPts[0][1] - this._generatePointsFromCornersWmmat[2] * x0 - this._generatePointsFromCornersWmmat[3] * y0;
    long wmmat1 = this._generatePointsFromCornersRefPts[0][0] - this._generatePointsFromCornersWmmat[4] * x0 - this._generatePointsFromCornersWmmat[5] * y0;
    Copy(this._ReduceWarpModel(this._generatePointsFromCornersWmmat), this._generatePointsFromCornersWmmat);
    this._generatePointsFromCornersWmmat[0] = (int)Clip3((long)(-WarpedmodelTransClamp), (long)(WarpedmodelTransClamp - (1 << WarpParamReduceBits)), wmmat0);
    this._generatePointsFromCornersWmmat[1] = (int)Clip3((long)(-WarpedmodelTransClamp), (long)(WarpedmodelTransClamp - (1 << WarpParamReduceBits)), wmmat1);
    this._InsertWarpCandidate(this._generatePointsFromCornersWmmat);
  }

  /// <summary>7.12.2.4, Warp corner process.</summary>
  private void _WarpCorner(int deltaRow, int deltaCol, int adjustCol) {
    var mvCol2 = 0;
    var mvRow = this._miRow + deltaRow;
    var mvCol = this._miCol + deltaCol;
    var isSbBorder = (this._miRow & (Num4x4BlocksHigh[this._sbSize] - 1)) == 0;
    deltaCol += adjustCol;
    if (deltaRow < 0 && isSbBorder) {
      mvCol2 = (this._miCol - (this._miCol & 1)) + (deltaCol - (deltaCol & 1));
    } else {
      mvCol2 = this._miCol + deltaCol;
    }
    if (isSbBorder && deltaCol == 0 && Num4x4BlocksWide[this._miSize] <= 2) {
      return;
    }
    for (var reference = 0; reference < 2; ++reference) {
      if (this._IsInside(mvRow, mvCol2) && this._IsWritten(mvRow, mvCol2) && this._isInters[mvRow][mvCol2] != 0 && this._refFrames[mvRow][mvCol2 * 2 + reference] == this._refFrame[0]) {
        this._cornerPts[this._cornersFound][0] = (mvRow + 1) * MiSize;
        this._cornerPts[this._cornersFound][1] = (mvCol + 1) * MiSize;
        if (this._motionModes[mvRow][mvCol2] >= Localwarp) {
          if (reference > 0) {
            return;
          }
          this._cornerMvs[this._cornersFound] = this._GetWarpMotionVectorXyPos(this._warpParams[mvRow][mvCol2 * 2 + reference], mvRow + 1, mvCol + 1);
        } else {
          this._cornerMvs[this._cornersFound] = this._subMvs[mvRow][mvCol2 * 2 + reference];
        }
        ++this._cornersFound;
        return;
      }
    }
  }

  /// <summary>7.12.2.5, Scan col process.</summary>
  private void _ScanCol(int deltaCol, bool isCompound) {
    var bh4 = Num4x4BlocksHigh[this._miSize];
    if (Num4x4BlocksWide[this._miSize] == 1) {
      deltaCol += this._miCol & 1;
    }
    this._ScanPointIfValid(bh4 - 1, deltaCol, isCompound);
    if (bh4 > 1) {
      this._ScanPointIfValid(0, deltaCol, isCompound);
    }
  }

  /// <summary>7.12.2.6, Scan point process.</summary>
  private void _ScanPoint(int deltaRow, int deltaCol, bool isCompound) {
    var weight = 0;
    var mvRow = this._miRow + deltaRow;
    var mvCol = this._miCol + deltaCol;
    var isSbBorder = (this._miRow & (Num4x4BlocksHigh[this._sbSize] - 1)) == 0;
    if (deltaRow < 0 && isSbBorder) {
      mvCol = (mvCol >> 1) << 1;
      deltaCol = mvCol - this._miCol;
    }
    if ((deltaRow == -1 && deltaCol == -1) || deltaCol < -1) {
      weight = 0;
    } else {
      weight = 1;
    }
    if (this._IsInside(mvRow, mvCol) && this._IsWritten(mvRow, mvCol)) {
      this._AddWarpMv(mvRow, mvCol);
      if (this._numMvFound >= MaxRefMvStackSize) {
        return;
      }
      this._AddRefMv(mvRow, mvCol, isCompound, weight);
    }
  }

  /// <summary>7.12.2.7, Temporal scan process.</summary>
  private void _TemporalScan(bool isCompound) {
    var bw4 = Num4x4BlocksWide[this._miSize];
    var bh4 = Num4x4BlocksHigh[this._miSize];
    var stepW4 = (bw4 >= 16) ? 4 : 2;
    var stepH4 = (bh4 >= 16) ? 4 : 2;
    var startMvFound = this._numMvFound;
    var rowEnd = Math.Min(bh4, 16);
    var colEnd = Math.Min(bw4, 16);
    var deltaRow = rowEnd - stepH4;
    var deltaCol = colEnd - stepW4;
    if (deltaRow >= 0 && deltaCol >= 0) {
      this._AddTplRefMv(deltaRow, deltaCol, isCompound);
    }
    if ((rowEnd >= 3 * stepH4 || colEnd >= 3 * stepW4) && startMvFound == this._numMvFound) {
      this._AddTplRefMv(rowEnd >> 1, colEnd >> 1, isCompound);
    }
  }

  /// <summary>7.12.2.8, Temporal sample process.</summary>
  private void _AddTplRefMv(int deltaRow, int deltaCol, bool isCompound) {
    var idx = 0;
    if (this._numMvFound >= MaxRefMvStackSize) {
      return;
    }
    var mvRow = this._miRow + deltaRow;
    var mvCol = this._miCol + deltaCol;
    if (!this._IsInside(mvRow, mvCol)) {
      return;
    }
    var x8 = mvCol >> 1;
    var y8 = mvRow >> 1;
    if (!(this._motionFieldValid[y8][x8] != 0)) {
      return;
    }
    if (!isCompound) {
      var candMv = this._GetMotionFieldMv(this._refFrame[0], y8, x8);
      if (this._pruneCount >= MaxPrNum) {
        idx = this._numMvFound;
      } else {
        for (idx = 0; idx < this._numMvFound; ++idx) {
          ++this._pruneCount;
          if (candMv == this._refStackMv[idx][0]) {
            break;
          }
        }
      }
      var weight = Math.Abs(this._GetRelativeDist(this._orderHint, this._orderHints[this._refFrame[0]])) <= 2 ? 2 : 1;
      if (idx < this._numMvFound) {
        this._weightStack[idx] += weight;
      } else {
        this._refStackMv[this._numMvFound][0] = candMv;
        this._weightStack[this._numMvFound] = weight;
        this._numMvFound += 1;
      }
    } else {
      var cand0Mv = this._GetMotionFieldMv(this._refFrame[0], y8, x8);
      var cand1Mv = this._GetMotionFieldMv(this._refFrame[1], y8, x8);
      if (this._pruneCount >= MaxPrNum) {
        idx = this._numMvFound;
      } else {
        for (idx = 0; idx < this._numMvFound; ++idx) {
          ++this._pruneCount;
          if (cand0Mv == this._refStackMv[idx][0] && cand1Mv == this._refStackMv[idx][1]) {
            break;
          }
        }
      }
      if (idx < this._numMvFound) {
        this._weightStack[idx] += 1;
      } else {
        this._refStackMv[this._numMvFound][0] = cand0Mv;
        this._refStackMv[this._numMvFound][1] = cand1Mv;
        this._weightStack[this._numMvFound] = 1;
        this._refStackCwp[this._numMvFound] = CwpEqual;
        this._numMvFound += 1;
      }
    }
  }

  private void _AddWarpMv(int mvRow, int mvCol) {
    if (this._isInters[mvRow][mvCol] != 0 && this._deriveWrl && this._motionModes[mvRow][mvCol] >= Localwarp && this._refFrames[mvRow][mvCol * 2] == this._refFrame[0]) {
      this._InsertWarpCandidate(this._warpParams[mvRow][mvCol * 2]);
    }
  }

  /// <summary>7.12.2.10, Add reference motion vector process.</summary>
  private void _AddRefMv(int mvRow, int mvCol, bool isCompound, int weight) {
    if (!(this._isInters[mvRow][mvCol] != 0)) {
      return;
    }
    if (!isCompound) {
      for (var candList = 0; candList < 2 - (this._useIntrabc ? 1 : 0); ++candList) {
        if (this._refFrames[mvRow][mvCol * 2 + candList] == this._refFrame[0]) {
          this._SearchStack(mvRow, mvCol, weight, candList);
        } else if (this._refFrames[mvRow][mvCol * 2] == TipFrame && this._refFrame[0] == (candList != 0 ? this._closestFuture : this._closestPast)) {
          this._DeriveSingleRefMvCandidateFromTipMode(mvRow, mvCol, weight, candList);
        } else if (candList == 0 && this._refFrame[0] == TipFrame && this._closestPast == this._refFrames[mvRow][mvCol * 2] && this._closestFuture == this._refFrames[mvRow][mvCol * 2 + 1]) {
          this._TipAddDerived(mvRow, mvCol);
        } else if (!this._useIntrabc && this._IsDerivableRefFrame(this._refFrames[mvRow].AsSpan(mvCol * 2, 2), candList) && this._refFrame[0] != TipFrame) {
          this._SingleAddDerived(mvRow, mvCol, candList);
        }
      }
    } else {
      if (this._refFrames[mvRow][mvCol * 2] == TipFrame && this._refFrame[0] == this._closestPast && this._refFrame[1] == this._closestFuture) {
        this._DeriveRefMvCandidateFromTipMode(mvRow, mvCol, weight);
      } else if (this._refFrames[mvRow][mvCol * 2] == this._refFrame[0] && this._refFrames[mvRow][mvCol * 2 + 1] == this._refFrame[1]) {
        this._CompoundSearchStack(mvRow, mvCol, weight);
      } else {
        this._CompoundAddDerived(mvRow, mvCol);
      }
    }
  }

  /// <summary>7.12.2.11, Insert warp candidate process.</summary>
  private void _InsertWarpCandidate(Span<int> parameters) {
    if (this._numWarpFound >= MaxWarpRefCandidates) {
      return;
    }
    for (var i = 0; i < 6; ++i) {
      this._warpParamStack[this._numWarpFound][i] = parameters[i];
    }
    ++this._numWarpFound;
  }

  /// <summary>7.12.2.12, Search stack process.</summary>
  private void _SearchStack(int mvRow, int mvCol, int weight, int candList) {
    var candMv = this._GetMv(mvRow, mvCol, 0, candList);
    var candMvFound = 0;
    if (this._pruneCount < MaxPrNum) {
      for (var idx = 0; idx < this._numMvFound; ++idx) {
        ++this._pruneCount;
        if (candMv == this._refStackMv[idx][0]) {
          this._weightStack[idx] += weight;
          candMvFound = 1;
          break;
        }
      }
    }
    if (!(candMvFound != 0) && this._numMvFound < MaxRefMvStackSize) {
      this._refStackMv[this._numMvFound][0][0] = candMv[0];
      this._refStackMv[this._numMvFound][0][1] = candMv[1];
      this._refStackRowOffset[this._numMvFound] = mvRow - this._miRow;
      this._refStackColOffset[this._numMvFound] = mvCol - this._miCol;
      this._weightStack[this._numMvFound] = weight;
      ++this._numMvFound;
    }
  }

  /// <summary>7.12.2.13, Compound search stack process.</summary>
  private void _CompoundSearchStack(int mvRow, int mvCol, int weight) {
    this._compoundSearchStackCandMvs[0] = this._subMvs[mvRow][mvCol * 2];
    this._compoundSearchStackCandMvs[1] = this._subMvs[mvRow][mvCol * 2 + 1];
    var candCwp = this._cwpIdxs[mvRow][mvCol];
    var candMode = this._yModes[mvRow][mvCol];
    var candSize = this._miSizes[this._planeStart][mvRow][mvCol];
    var large = Math.Min(BlockWidth[candSize], BlockHeight[candSize]) >= 8;
    if (large && candMode == GlobalGlobalmv) {
      for (var refList = 0; refList < 2; ++refList) {
        if (this._gmType[this._refFrame[refList]] > Identity) {
          this._compoundSearchStackCandMvs[refList] = this._globalMvs[refList];
        }
      }
    }
    var candMvFound = 0;
    if (this._pruneCount < MaxPrNum) {
      for (var idx = 0; idx < this._numMvFound; ++idx) {
        ++this._pruneCount;
        if (this._compoundSearchStackCandMvs[0][0] == this._refStackMv[idx][0][0] && this._compoundSearchStackCandMvs[0][1] == this._refStackMv[idx][0][1] && this._compoundSearchStackCandMvs[1][0] == this._refStackMv[idx][1][0] && this._compoundSearchStackCandMvs[1][1] == this._refStackMv[idx][1][1]) {
          this._weightStack[idx] += weight;
          candMvFound = 1;
          break;
        }
      }
    }
    if (!(candMvFound != 0) && this._numMvFound < MaxRefMvStackSize) {
      for (var i = 0; i < 2; ++i) {
        this._refStackMv[this._numMvFound][i][0] = this._compoundSearchStackCandMvs[i][0];
        this._refStackMv[this._numMvFound][i][1] = this._compoundSearchStackCandMvs[i][1];
      }
      this._refStackCwp[this._numMvFound] = candCwp;
      this._weightStack[this._numMvFound] = weight;
      this._refStackRowOffset[this._numMvFound] = mvRow - this._miRow;
      this._refStackColOffset[this._numMvFound] = mvCol - this._miCol;
      ++this._numMvFound;
    }
  }

  /// <summary>7.12.2.14, Compound add derived process.</summary>
  private void _CompoundAddDerived(int mvRow, int mvCol) {
    var candMv = default(Av2Mv);
    var candRefIdx0 = 0;
    var candRefIdx1 = 0;
    if (this._enableMvTraj && this._useRefFrameMvs && this._refFrame[0] != this._refFrame[1]) {
      for (var list = 0; list < 2; ++list) {
        var candRef = this._refFrames[mvRow][mvCol * 2 + list];
        if (this._IsInterRefFrame(candRef) && candRef != TipFrame) {
          candMv = this._GetMv(mvRow, mvCol, -1, list);
          var trajY8 = this._miRow >> 1;
          var trajX8 = this._miCol >> 1;
          var trajCandValid = this._trajValid[candRef][trajY8][trajX8];
          var trajRef0Valid = this._trajValid[this._refFrame[0]][trajY8][trajX8];
          var trajRef1Valid = this._trajValid[this._refFrame[1]][trajY8][trajX8];
          if (trajCandValid != 0 && trajRef0Valid != 0 && trajRef1Valid != 0) {
            var trajCandMv = this._trajMv[candRef][trajY8][trajX8];
            var trajRef0 = this._trajMv[this._refFrame[0]][trajY8][trajX8];
            var trajRef1 = this._trajMv[this._refFrame[1]][trajY8][trajX8];
            for (var c = 0; c < 2; ++c) {
              this._compoundAddDerivedCandMvs[0][c] = Clip3(MvLow + 1, MvUpp - 1, candMv[c] + trajRef0[c] - trajCandMv[c]);
              this._compoundAddDerivedCandMvs[1][c] = Clip3(MvLow + 1, MvUpp - 1, candMv[c] + trajRef1[c] - trajCandMv[c]);
            }
            if (this._derivedMvCount < MaxDrStackSize && !(this._CompMvInStack(this._derivedStackMv, this._derivedMvCount, this._compoundAddDerivedCandMvs[0], this._compoundAddDerivedCandMvs[1]) != 0)) {
              this._derivedStackMv[this._derivedMvCount][0][0] = this._compoundAddDerivedCandMvs[0][0];
              this._derivedStackMv[this._derivedMvCount][0][1] = this._compoundAddDerivedCandMvs[0][1];
              this._derivedStackMv[this._derivedMvCount][1][0] = this._compoundAddDerivedCandMvs[1][0];
              this._derivedStackMv[this._derivedMvCount][1][1] = this._compoundAddDerivedCandMvs[1][1];
              ++this._derivedMvCount;
            }
          }
        }
      }
    }
    if (this._refFrames[mvRow][mvCol * 2] == this._refFrame[0] || this._refFrames[mvRow][mvCol * 2 + 1] == this._refFrame[0]) {
      candRefIdx0 = 0;
      candRefIdx1 = 1;
    } else if (this._refFrames[mvRow][mvCol * 2] == this._refFrame[1] || this._refFrames[mvRow][mvCol * 2 + 1] == this._refFrame[1]) {
      candRefIdx0 = 1;
      candRefIdx1 = 0;
    } else {
      return;
    }
    var candList = this._refFrames[mvRow][mvCol * 2] == this._refFrame[candRefIdx0] ? 0 : 1;
    candMv = this._GetMv(mvRow, mvCol, candRefIdx0, candList);
    for (var candIdx = 0; candIdx < this._singleMvCount && this._derivedMvCount < MaxDrStackSize; ++candIdx) {
      if (this._singleRefFrame[candIdx] == this._refFrame[candRefIdx1]) {
        var l0Mv = candRefIdx0 == 0 ? candMv : this._singleMv[candIdx];
        var l1Mv = candRefIdx0 == 1 ? candMv : this._singleMv[candIdx];
        if (!(this._CompMvInStack(this._derivedStackMv, this._derivedMvCount, l0Mv, l1Mv) != 0)) {
          this._derivedStackMv[this._derivedMvCount][0][0] = l0Mv[0];
          this._derivedStackMv[this._derivedMvCount][0][1] = l0Mv[1];
          this._derivedStackMv[this._derivedMvCount][1][0] = l1Mv[0];
          this._derivedStackMv[this._derivedMvCount][1][1] = l1Mv[1];
          ++this._derivedMvCount;
        }
        break;
      }
    }
    if (this._singlePruneCount < MaxDrPrNum) {
      for (var candIdx = 0; candIdx < this._singleMvCount; ++candIdx) {
        ++this._singlePruneCount;
        if (this._singleRefFrame[candIdx] == this._refFrame[candRefIdx0] && this._singleMv[candIdx][0] == candMv[0] && this._singleMv[candIdx][1] == candMv[1]) {
          return;
        }
      }
    }
    if (this._singleMvCount < MaxDrStackSize) {
      this._singleRefFrame[this._singleMvCount] = this._refFrame[candRefIdx0];
      this._singleMv[this._singleMvCount][0] = candMv[0];
      this._singleMv[this._singleMvCount][1] = candMv[1];
      ++this._singleMvCount;
    }
  }

  /// <summary>7.12.2.15, Derive ref mv candidate from tip mode process.</summary>
  private void _DeriveRefMvCandidateFromTipMode(int candRow, int candCol, int weight) {
    var candMvs = this._GetTipCand(candRow, candCol);
    var candMvFound = 0;
    if (this._pruneCount < MaxPrNum) {
      for (var idx = 0; idx < this._numMvFound; ++idx) {
        ++this._pruneCount;
        var match = candMvs[0] == this._refStackMv[idx][0] && candMvs[1] == this._refStackMv[idx][1];
        if (match) {
          this._weightStack[idx] += weight;
          candMvFound = 1;
          break;
        }
      }
    }
    if (!(candMvFound != 0) && this._numMvFound < MaxRefMvStackSize) {
      for (var i = 0; i < 2; ++i) {
        this._refStackMv[this._numMvFound][i] = candMvs[i];
      }
      this._refStackCwp[this._numMvFound] = CwpEqual;
      this._weightStack[this._numMvFound] = weight;
      ++this._numMvFound;
    }
  }

  /// <summary>7.12.2.16, Single add derived process.</summary>
  private void _SingleAddDerived(int mvRow, int mvCol, int candList) {
    var candMv = default(Av2Mv);
    var candRef = 0;
    var projCandMv = default(Av2Mv);
    if (this._refFrames[mvRow][mvCol * 2] == TipFrame) {
      var candMvs = this._GetTipCand(mvRow, mvCol);
      candMv = candMvs[candList];
      candRef = candList != 0 ? this._closestFuture : this._closestPast;
    } else {
      candMv = this._GetMv(mvRow, mvCol, -1, candList);
      candRef = this._refFrames[mvRow][mvCol * 2 + candList];
    }
    var curDist = this._frameDistance[this._refFrame[0]];
    var candDist = this._frameDistance[candRef];
    var haveProj = 0;
    if (this._useRefFrameMvs && this._enableMvTraj) {
      var trajY8 = this._miRow >> 1;
      var trajX8 = this._miCol >> 1;
      var trajCurValid = this._trajValid[this._refFrame[0]][trajY8][trajX8];
      var trajCandValid = this._trajValid[candRef][trajY8][trajX8];
      if (trajCurValid != 0 && trajCandValid != 0) {
        var trajCurMv = this._trajMv[this._refFrame[0]][trajY8][trajX8];
        var trajCandMv = this._trajMv[candRef][trajY8][trajX8];
        haveProj = 1;
        for (var c = 0; c < 2; ++c) {
          projCandMv[c] = Clip3(MvLow + 1, MvUpp - 1, candMv[c] + trajCurMv[c] - trajCandMv[c]);
        }
      }
    }
    if (!(haveProj != 0) && ((curDist > 0 && candDist > 0) || (curDist < 0 && candDist < 0))) {
      projCandMv = this._GetMvProjection(candMv, Math.Abs(curDist), Math.Abs(candDist));
      haveProj = 1;
    }
    if (haveProj != 0) {
      if (this._derivedPruneCount < MaxDrPrNum) {
        for (var i = 0; i < this._derivedMvCount; ++i) {
          ++this._derivedPruneCount;
          if (this._derivedStackMv[i][0] == projCandMv) {
            return;
          }
        }
      }
      if (this._derivedMvCount < MaxDrStackSize) {
        this._derivedStackMv[this._derivedMvCount][0] = projCandMv;
        ++this._derivedMvCount;
      }
    }
  }

  /// <summary>7.12.2.17, Derive single ref mv candidate from TIP mode process.</summary>
  private void _DeriveSingleRefMvCandidateFromTipMode(int candRow, int candCol, int weight, int candList) {
    var candMvs = this._GetTipCand(candRow, candCol);
    var candMvFound = 0;
    if (this._pruneCount < MaxPrNum) {
      for (var idx = 0; idx < this._numMvFound; ++idx) {
        ++this._pruneCount;
        var match = candMvs[candList][0] == this._refStackMv[idx][0][0] && candMvs[candList][1] == this._refStackMv[idx][0][1];
        if (match) {
          this._weightStack[idx] += weight;
          candMvFound = 1;
          break;
        }
      }
    }
    if (!(candMvFound != 0)) {
      if (this._numMvFound < MaxRefMvStackSize) {
        this._refStackMv[this._numMvFound][0][0] = candMvs[candList][0];
        this._refStackMv[this._numMvFound][0][1] = candMvs[candList][1];
        this._weightStack[this._numMvFound] = weight;
        ++this._numMvFound;
      }
    }
  }

  /// <summary>7.12.2.18, TIP add derived process.</summary>
  private void _TipAddDerived(int mvRow, int mvCol) {
    var linearMv = default(Av2Mv);
    var refOffset = 0;
    var pastOffset = 0;
    var futureOffset = 0;
    var derivedMv = default(Av2Mv);
    linearMv[0] = this._subMvs[mvRow][mvCol * 2][0] - this._subMvs[mvRow][mvCol * 2 + 1][0];
    linearMv[1] = this._subMvs[mvRow][mvCol * 2][1] - this._subMvs[mvRow][mvCol * 2 + 1][1];
    (refOffset, pastOffset, futureOffset) = this._GetTipOffsets();
    var projMv = this._GetMvProjection(linearMv, pastOffset, refOffset);
    derivedMv[0] = Clip3(MvLow + 1, MvUpp - 1, this._subMvs[mvRow][mvCol * 2][0] - projMv[0]);
    derivedMv[1] = Clip3(MvLow + 1, MvUpp - 1, this._subMvs[mvRow][mvCol * 2][1] - projMv[1]);
    if (this._derivedPruneCount < MaxDrPrNum) {
      for (var i = 0; i < this._derivedMvCount; ++i) {
        ++this._derivedPruneCount;
        if (this._derivedStackMv[i][0][0] == derivedMv[0] && this._derivedStackMv[i][0][1] == derivedMv[1]) {
          return;
        }
      }
    }
    if (this._derivedMvCount < MaxDrStackSize) {
      this._derivedStackMv[this._derivedMvCount][0][0] = derivedMv[0];
      this._derivedStackMv[this._derivedMvCount][0][1] = derivedMv[1];
      ++this._derivedMvCount;
    }
  }

  /// <summary>7.12.2.19, Sorting process.</summary>
  private void _SortStack(int start, int end, bool isCompound) {
    var maxWeight = this._weightStack[start];
    var maxWeightIdx = start;
    for (var idx = start + 1; idx < end; ++idx) {
      if (maxWeight < this._weightStack[idx]) {
        maxWeight = this._weightStack[idx];
        maxWeightIdx = idx;
      }
    }
    if (maxWeightIdx != start) {
      this._SwapStack(start, maxWeightIdx);
    }
  }

  /// <summary>7.12.2.20, Extra search process.</summary>
  private void _ExtraSearch(bool isCompound) {
    var refMv = default(Av2Mv);
    for (var idx = 0; idx < this._numMvFound; ++idx) {
      for (var list = 0; list < (isCompound ? 2 : 1); ++list) {
        refMv[0] = this._refStackMv[idx][list][0];
        refMv[1] = this._refStackMv[idx][list][1];
        refMv[0] = this._ClampMvRow(refMv[0]);
        refMv[1] = this._ClampMvCol(refMv[1]);
        this._refStackMv[idx][list][0] = refMv[0];
        this._refStackMv[idx][list][1] = refMv[1];
      }
    }
    if (this._numMvFound < MaxRefMvStackSize && !this._useIntrabc) {
      var found = 0;
      if (this._pruneCount < MaxPrNum) {
        for (var idx = 0; idx < this._numMvFound; ++idx) {
          ++this._pruneCount;
          if (this._globalMvs[0] == this._refStackMv[idx][0]) {
            if (!isCompound || (this._globalMvs[1] == this._refStackMv[idx][1])) {
              found = 1;
              break;
            }
          }
        }
      }
      if (!(found != 0)) {
        for (var list = 0; list < (isCompound ? 2 : 1); ++list) {
          this._refStackMv[this._numMvFound][list][0] = this._globalMvs[list][0];
          this._refStackMv[this._numMvFound][list][1] = this._globalMvs[list][1];
        }
        this._refStackCwp[this._numMvFound] = CwpEqual;
        ++this._numMvFound;
      }
    }
    if (BlockWidth[this._miSize] > 32 && BlockHeight[this._miSize] > 32) {
      var num = this._numMvFound;
      if (num > 1) {
        this._InsertMvpCandidate(isCompound, 0, 1);
        this._InsertMvpCandidate(isCompound, 1, 0);
      }
      if (num > 2) {
        this._InsertMvpCandidate(isCompound, 0, 2);
        this._InsertMvpCandidate(isCompound, 2, 0);
        this._InsertMvpCandidate(isCompound, 1, 2);
        this._InsertMvpCandidate(isCompound, 2, 1);
      }
    }
    if (this._deriveWrl) {
      var reference = this._refFrame[0];
      var c = this._warpBankSize[reference];
      var s = this._warpBankStart[reference];
      for (var i = c - 1; i >= 0; --i) {
        var idx = (s + i) % WarpParamBankSize;
        this._InsertWarpCandidate(this._warpBankParams[reference][idx]);
      }
      this._InsertWarpCandidate(this._gmParams[reference]);
      for (var i = 0; i < 2; ++i) {
        this._InsertWarpCandidate(DefaultWarpParams);
      }
    }
    if (this._useIntrabc) {
      this._AddToRefBv(0, -BlockHeight[this._sbSize]);
      this._AddToRefBv(-BlockWidth[this._sbSize] - IntrabcDelayPixels, 0);
      this._AddToRefBv(0, -BlockHeight[this._miSize]);
      this._AddToRefBv(-BlockWidth[this._miSize], 0);
    }
  }

  /// <summary>7.12.2.21, Fill mvp from ref mv bank process.</summary>
  private void _FillMvpFromRefMvBank(bool isCompound) {
    var maxRefMvCount = 0;
    var reference = this._GetRmbListIndex(this._refFrame);
    var key = isCompound ? this._refFrame[0] + (this._refFrame[1] + 1) * BankRefsPerFrame : this._refFrame[0];
    if (this._useIntrabc) {
      maxRefMvCount = this._maxBvpDrlBitsMinus1 + 2;
    } else {
      maxRefMvCount = this._maxDrlBitsMinus1 + 2;
    }
    var c = this._refMvBankSize[reference];
    var s = this._refMvBankStart[reference];
    for (var i = c - 1; i >= 0 && this._numMvFound < maxRefMvCount; --i) {
      var idx = (s + i) % RefMvBankSize;
      if (this._refMvBankParams[reference][idx][1] == key) {
        for (var list = 0; list < 2; ++list) {
          for (var comp = 0; comp < 2; ++comp) {
            this._fillMvpFromRefMvBankCandMvs[list][comp] = this._refMvBankParams[reference][idx][2 + list * 2 + comp];
          }
        }
        this._CheckRmbCand(this._fillMvpFromRefMvBankCandMvs, isCompound, this._refMvBankParams[reference][idx][0]);
      }
    }
  }

  /// <summary>7.12.2.22, Fill mvp from derived smvp process.</summary>
  private void _FillMvpFromDerivedSmvp(bool isCompound) {
    var maxRefMvCount = 0;
    if (this._useIntrabc) {
      maxRefMvCount = this._maxBvpDrlBitsMinus1 + 2;
    } else {
      maxRefMvCount = this._maxDrlBitsMinus1 + 2;
    }
    if (this._numMvFound >= maxRefMvCount) {
      return;
    }
    for (var derivedIdx = 0; derivedIdx < this._derivedMvCount; ++derivedIdx) {
      var found = 0;
      if (this._pruneCount < MaxPrNum) {
        for (var idx = 0; idx < this._numMvFound; ++idx) {
          ++this._pruneCount;
          if (this._StackMatch(idx, derivedIdx, isCompound) != 0) {
            found = 1;
            break;
          }
        }
      }
      if (!(found != 0) && this._numMvFound < maxRefMvCount) {
        for (var i = 0; i < 1 + (isCompound ? 1 : 0); ++i) {
          for (var comp = 0; comp < 2; ++comp) {
            this._refStackMv[this._numMvFound][i][comp] = this._derivedStackMv[derivedIdx][i][comp];
          }
        }
        this._refStackCwp[this._numMvFound] = CwpEqual;
        ++this._numMvFound;
      }
    }
  }

  /// <summary>7.12.2.23, Clamping process.</summary>
  private void _ClampStack(bool isCompound) {
    var numLists = isCompound ? 2 : 1;
    if (!this._useIntrabc) {
      for (var list = 0; list < numLists; ++list) {
        for (var idx = 0; idx < this._numMvFound; ++idx) {
          var refMv = this._refStackMv[idx][list];
          refMv[0] = this._ClampMvRow(refMv[0]);
          refMv[1] = this._ClampMvCol(refMv[1]);
          this._refStackMv[idx][list] = refMv;
        }
      }
    }
  }

  /// <summary>7.12.3.1, General.</summary>
  private void _FindWarpSamples(int reference) {
    var i = 0;
    var srcW = 0;
    var srcH = 0;
    this._numSamples[reference] = 0;
    var w4 = Num4x4BlocksWide[this._miSize];
    var h4 = Num4x4BlocksHigh[this._miSize];
    var doTopLeft = 1;
    var doTopRight = true;
    if (this._availU) {
      var colOffset = this._miColBase[0][this._miRow - 1][this._miCol] - this._miCol;
      if (colOffset < 0) {
        doTopLeft = 0;
      }
      for (i = colOffset; i < Math.Min(w4, this._miCols - this._miCol); i += srcW) {
        var srcSize = this._miSizes[0][this._miRow - 1][this._miCol + i];
        srcW = Num4x4BlocksWide[srcSize];
        if (this._AboveSampleStored(i)) {
          this._AddSample(reference, -1, i);
        }
      }
      doTopRight = (i == w4) && i < (this._miCols - this._miCol);
    }
    if (this._availL) {
      var rowOffset = this._miRowBase[0][this._miRow][this._miCol - 1] - this._miRow;
      if (rowOffset < 0) {
        doTopLeft = 0;
      }
      for (i = rowOffset; i < Math.Min(h4, this._miRows - this._miRow); i += srcH) {
        var srcSize = this._miSizes[0][this._miRow + i][this._miCol - 1];
        srcH = Num4x4BlocksHigh[srcSize];
        this._AddSample(reference, i, -1);
      }
    }
    if (doTopLeft != 0 && this._AboveSampleStored(-1)) {
      this._AddSample(reference, -1, -1);
    }
    if (doTopRight && w4 <= 16 && this._AboveSampleStored(w4)) {
      this._AddSample(reference, -1, w4);
    }
  }

  /// <summary>7.12.3.2, Add sample process.</summary>
  private void _AddSample(int reference, int deltaRow, int deltaCol) {
    if (this._numSamples[reference] >= LeastSquaresSamplesMax) {
      return;
    }
    var mvRow = this._miRow + deltaRow;
    var mvCol = this._miCol + deltaCol;
    if (!this._IsWritten(mvRow, mvCol)) {
      return;
    }
    for (var list = 0; list < 2; ++list) {
      if (this._refFrames[mvRow][mvCol * 2 + list] == this._refFrame[reference]) {
        var candSz = this._miSizes[this._planeStart][mvRow][mvCol];
        var candW4 = Num4x4BlocksWide[candSz];
        var candH4 = Num4x4BlocksHigh[candSz];
        var candRow = this._miRowBase[0][mvRow][mvCol];
        var candCol = this._miColBase[0][mvRow][mvCol];
        var midY = candRow * 4 + candH4 * 2 - 1;
        var midX = candCol * 4 + candW4 * 2 - 1;
        this._addSampleCand[0] = midY * 8;
        this._addSampleCand[1] = midX * 8;
        this._addSampleCand[2] = midY * 8 + this._mvs[candRow][candCol * 2 + list][0];
        this._addSampleCand[3] = midX * 8 + this._mvs[candRow][candCol * 2 + list][1];
        for (var i = 0; i < 4; ++i) {
          this._candList[reference][this._numSamples[reference]][i] = this._addSampleCand[i];
        }
        ++this._numSamples[reference];
        if (this._numSamples[reference] >= LeastSquaresSamplesMax) {
          return;
        }
      }
    }
  }

  /// <summary>7.13.2.1, General.</summary>
  private void _PredictIntra(int plane, int x, int y, bool haveLeft, bool haveAbove, int num4AboveRight, int num4BelowLeft, int mode, int log2W, int log2H) {
    var numAboveNeeded = 0;
    var numLeftNeeded = 0;
    var w = 1 << log2W;
    var h = 1 << log2H;
    var maxX = (this._miCols * MiSize) - 1;
    var maxY = (this._miRows * MiSize) - 1;
    if (plane > 0 && w > 32) {
      num4AboveRight = 0;
    }
    if (plane > 0 && h > 32) {
      num4BelowLeft = 0;
    }
    var pxTopRight = 4 * num4AboveRight;
    var pxBotLeft = 4 * num4BelowLeft;
    if (plane > 0) {
      maxX = ((this._miCols * MiSize) >> this._subsamplingX) - 1;
      maxY = ((this._miRows * MiSize) >> this._subsamplingY) - 1;
    }
    if (!this._isInter && plane > 0 && this._uvMode == UvCflPred && this._cflIndex == CflMulti) {
      this._cflAbove = haveAbove ? 2 : 0;
      this._cflLeft = haveLeft ? 2 : 0;
      var subX = this._subsamplingX;
      var subY = this._subsamplingY;
      var lumaW = w << subX;
      var lumaH = h << subY;
      if (lumaW <= 4 || !haveAbove) {
        pxTopRight = 0;
      }
      if (lumaH <= 4 || !haveLeft) {
        pxBotLeft = 0;
      }
      var rightLumaX = Math.Min(this._miColEnd * MiSize, (x + w + pxTopRight) << subX);
      var bottomLumaY = Math.Min(this._miRowEnd * MiSize, (y + h + pxBotLeft) << subY);
      var sbRow = this._miRow >> MiHeightLog2[this._sbSize];
      var sbChromaY = (sbRow * BlockHeight[this._sbSize]) >> subY;
      this._cflRefWidth = Math.Min((this._cflLeft << subX) + (rightLumaX - (x << subX)), 128);
      this._cflRefHeight = Math.Min((this._cflAbove << subY) + (bottomLumaY - (y << subY)), 128);
      for (var i = 0; i < h + this._cflAbove; ++i) {
        for (var j = 0; j < w + this._cflLeft; ++j) {
          this._cflRef[0][i][j] = 0;
        }
      }
      for (var i = 0; i < Round2(this._cflRefHeight, subY); ++i) {
        for (var j = 0; j < Round2(this._cflRefWidth, subX); ++j) {
          var chromaX = x + j - this._cflLeft;
          var chromaY = y + i - this._cflAbove;
          if (i < this._cflAbove || j < this._cflLeft) {
            this._cflRef[1][i][j] = this._currFrame[plane][Math.Max(chromaY, sbChromaY - 1)][chromaX];
          }
          if (this._CflRefLumaAvail(i, j, w, h)) {
            this._cflRef[0][i][j] = this._GetCflLumaSample(chromaX, chromaY, j == 0, i == 0);
          }
        }
      }
    }
    this._mrlIndex = (plane == 0) ? this._codedMrlIndex : 0;
    var sbHeight = BlockHeight[this._sbSize];
    var sbBoundary = (y & (sbHeight - 1)) == 0;
    var aboveMrlIndex = sbBoundary ? 0 : this._mrlIndex;
    var useDip = plane == 0 && this._codedUseDip;
    if (useDip) {
      numAboveNeeded = w + (w >> 2);
      numLeftNeeded = h + (h >> 2);
    } else {
      numAboveNeeded = w + h + (this._mrlIndex << 1);
      numLeftNeeded = w + h + (this._mrlIndex << 1);
    }
    for (var i = 0; i < numLeftNeeded; ++i) {
      if (!haveLeft && haveAbove) {
        this._leftCol[i + 16] = this._currFrame[plane][y - 1 - aboveMrlIndex][x];
        this._leftSecCol[i + 16] = this._currFrame[plane][y - 1][x];
      } else if (!haveLeft) {
        this._leftCol[i + 16] = (1 << (this._bitDepth - 1)) + 1;
        this._leftSecCol[i + 16] = (1 << (this._bitDepth - 1)) + 1;
      } else {
        var leftLimit = Math.Min(maxY, y + h + 4 * num4BelowLeft - 1);
        this._leftCol[i + 16] = this._currFrame[plane][Math.Min(leftLimit, y + i)][x - 1 - this._mrlIndex];
        this._leftSecCol[i + 16] = this._currFrame[plane][Math.Min(leftLimit, y + i)][x - 1];
      }
    }
    for (var i = 0; i < numAboveNeeded; ++i) {
      if (!haveAbove && haveLeft) {
        this._aboveRow[i + 16] = this._currFrame[plane][y][x - 1 - this._mrlIndex];
        this._aboveSecRow[i + 16] = this._currFrame[plane][y][x - 1];
      } else if (!haveAbove) {
        this._aboveRow[i + 16] = (1 << (this._bitDepth - 1)) - 1;
        this._aboveSecRow[i + 16] = (1 << (this._bitDepth - 1)) - 1;
      } else {
        var aboveLimit = Math.Min(maxX, x + w + 4 * num4AboveRight - 1);
        this._aboveRow[i + 16] = this._currFrame[plane][y - 1 - aboveMrlIndex][Math.Min(aboveLimit, x + i)];
        this._aboveSecRow[i + 16] = this._currFrame[plane][y - 1][Math.Min(aboveLimit, x + i)];
      }
    }
    for (var i = 1; i <= 1 + this._mrlIndex; ++i) {
      if (haveAbove && haveLeft) {
        this._aboveRow[(-i) + 16] = this._currFrame[plane][y - 1 - aboveMrlIndex][x - i];
        this._leftCol[(-i) + 16] = this._currFrame[plane][y - Math.Min(i, 1 + aboveMrlIndex)][x - 1 - this._mrlIndex];
        this._aboveSecRow[(-i) + 16] = this._currFrame[plane][y - 1][x - i];
        this._leftSecCol[(-i) + 16] = this._currFrame[plane][y - 1][x - 1];
      } else if (haveAbove) {
        this._aboveRow[(-i) + 16] = this._currFrame[plane][y - 1 - aboveMrlIndex][x];
        this._leftCol[(-i) + 16] = this._aboveRow[(-i) + 16];
        this._aboveSecRow[(-i) + 16] = this._currFrame[plane][y - 1][x];
        this._leftSecCol[(-i) + 16] = this._aboveSecRow[(-i) + 16];
      } else if (haveLeft) {
        this._aboveRow[(-i) + 16] = this._currFrame[plane][y][x - 1 - this._mrlIndex];
        this._leftCol[(-i) + 16] = this._aboveRow[(-i) + 16];
        this._aboveSecRow[(-i) + 16] = this._currFrame[plane][y][x - 1];
        this._leftSecCol[(-i) + 16] = this._aboveSecRow[(-i) + 16];
      } else {
        this._aboveRow[(-i) + 16] = 1 << (this._bitDepth - 1);
        this._leftCol[(-i) + 16] = 1 << (this._bitDepth - 1);
        this._aboveSecRow[(-i) + 16] = 1 << (this._bitDepth - 1);
        this._leftSecCol[(-i) + 16] = 1 << (this._bitDepth - 1);
      }
    }
    var largeChroma = plane > 0 && (w > 32 || h > 32);
    if (useDip) {
      this._DipPrediction(w, h);
    } else if (this._IsDirectionalMode(mode) != 0) {
      this._DirectionalPrediction(plane, x, y, haveLeft, haveAbove, mode, w, h, maxX, maxY);
    } else if (mode == SmoothPred || mode == SmoothVPred || mode == SmoothHPred) {
      this._SmoothPrediction(mode, log2W, log2H, w, h);
    } else if (largeChroma && mode == DcPred && !this._isInter && this._uvMode == UvCflPred) {
      this._DcPredictionSubsampled(haveLeft, haveAbove, log2W, log2H);
    } else if (mode == DcPred) {
      this._DcPrediction(haveLeft, haveAbove, log2W, log2H);
    } else {
      this._PaethPrediction(w, h);
    }
    if (this._enableIbp && !useDip && mode == DcPred && (w != 4 || h != 4) && (plane == 0 || this._uvMode != UvCflPred)) {
      this._IbpDc(haveLeft, haveAbove, log2W, log2H, w, h);
    }
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        this._currFrame[plane][y + i][x + j] = (ushort)this._pred[i][j];
      }
    }
  }

  private void _PaethPrediction(int w, int h) {
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        var baseValue = this._aboveRow[j + 16] + this._leftCol[i + 16] - this._aboveRow[(-1) + 16];
        var pLeft = Math.Abs(baseValue - this._leftCol[i + 16]);
        var pTop = Math.Abs(baseValue - this._aboveRow[j + 16]);
        var pTopLeft = Math.Abs(baseValue - this._aboveRow[(-1) + 16]);
        if (pLeft <= pTop && pLeft <= pTopLeft) {
          this._pred[i][j] = this._leftCol[i + 16];
        } else if (pTop <= pTopLeft) {
          this._pred[i][j] = this._aboveRow[j + 16];
        } else {
          this._pred[i][j] = this._aboveRow[(-1) + 16];
        }
      }
    }
  }

  /// <summary>7.13.2.4, DIP features process.</summary>
  private void _DipPrediction(int w, int h) {
    this._dipPredictionF[0] = this._aboveRow[(-1) + 16];
    var fAbove = this._DipAvg(0, w);
    var fLeft = this._DipAvg(1, h);
    for (var i = 0; i < 4; ++i) {
      this._dipPredictionF[i + 1] = this._dipTranspose ? fLeft[i] : fAbove[i];
      this._dipPredictionF[i + 5] = this._dipTranspose ? fAbove[i] : fLeft[i];
    }
    this._dipPredictionF[9] = this._dipTranspose ? fLeft[4] : fAbove[4];
    this._dipPredictionF[10] = this._dipTranspose ? fAbove[4] : fLeft[4];
    this._DipTransform(this._dipPredictionF);
    this._DipResample(w, h);
  }

  /// <summary>7.13.2.6, DIP resample process.</summary>
  private void _DipResample(int w, int h) {
    var upx = Math.Max(1, w / 8);
    var upy = Math.Max(1, h / 8);
    var downx = Math.Max(1, 8 / w);
    var downy = Math.Max(1, 8 / h);
    for (var i = 0; i < Math.Min(h, 8); ++i) {
      var y = (i + 1) * upy - 1;
      for (var j = 0; j < Math.Min(w, 8); ++j) {
        var p0 = j == 0 ? this._leftCol[y + 16] : this._dipPred[i * downy][(j - 1) * downx];
        var p1 = this._dipPred[i * downy][j * downx];
        for (var k = 0; k < upx; ++k) {
          var x = j * upx + k;
          var w1 = k + 1;
          this._dipResampleHorzInterp[i][x] = ((upx - w1) * p0 + w1 * p1) / upx;
        }
      }
    }
    for (var x = 0; x < w; ++x) {
      for (var i = 0; i < Math.Min(h, 8); ++i) {
        var p0 = i == 0 ? this._aboveRow[x + 16] : this._dipResampleHorzInterp[i - 1][x];
        var p1 = this._dipResampleHorzInterp[i][x];
        for (var k = 0; k < upy; ++k) {
          var y = i * upy + k;
          var w1 = k + 1;
          this._pred[y][x] = ((upy - w1) * p0 + w1 * p1) / upy;
        }
      }
    }
  }

  /// <summary>7.13.2.7, Directional intra prediction process.</summary>
  private void _DirectionalPrediction(int plane, int x, int y, bool haveLeft, bool haveAbove, int mode, int w, int h, int maxX, int maxY) {
    var unusedMode = 0;
    var secondAngle = 0;
    var angleDelta = plane == 0 ? this._angleDeltaY : this._angleDeltaUV;
    var pAngle = ModeToAngle[mode] + angleDelta * AngleStep + MrlIndexToDelta[this._mrlIndex];
    if (!this._isInter) {
      (unusedMode, pAngle) = this._WideAngleMapping(mode, w, h, pAngle);
    }
    var not4x4 = w != 4 || h != 4;
    var applyIbp = this._enableIbp && not4x4;
    if (this._enableIntraEdgeFilter && this._mrlIndex == 0) {
      var filterTypeAbove = 0;
      var filterTypeLeft = 0;
      var angleAbove = pAngle - 90;
      var angleLeft = pAngle - 180;
      var needRight = pAngle < 90;
      var needBottom = pAngle > 180;
      if (pAngle != 90 && pAngle != 180) {
        filterTypeAbove = this._GetFilterTypeAbove(plane);
        filterTypeLeft = this._GetFilterTypeLeft(plane);
        if (applyIbp) {
          needRight |= pAngle > 180;
          needBottom |= pAngle < 90;
          if (angleAbove > 90) {
            angleAbove -= 180;
          }
          if (angleLeft < -90) {
            angleLeft += 180;
          }
        } else {
          var filterType = filterTypeAbove | filterTypeLeft;
          filterTypeAbove = filterType;
          filterTypeLeft = filterType;
        }
        if ((applyIbp || (pAngle > 90 && pAngle < 180)) && (w + h) >= 24) {
          this._leftCol[(-1) + 16] = this._FilterCorner();
          this._aboveRow[(-1) + 16] = this._leftCol[(-1) + 16];
        }
        if (haveAbove) {
          var strength = this._IntraEdgeFilterStrengthSelection(w, h, filterTypeAbove, angleAbove);
          var numPx = Math.Min(w, (maxX - x + 1)) + (needRight ? h : 0) + 1;
          this._IntraEdgeFilter(numPx, strength, 0);
        }
        if (haveLeft) {
          var strength = this._IntraEdgeFilterStrengthSelection(w, h, filterTypeLeft, angleLeft);
          var numPx = Math.Min(h, (maxY - y + 1)) + (needBottom ? w : 0) + 1;
          this._IntraEdgeFilter(numPx, strength, 1);
        }
      }
    }
    this._SingleDirectionalPrediction(pAngle, w, h, this._mrlIndex, plane);
    if (this._mrlIndex > 0 && this._mrlSecIndex && not4x4) {
      this._CopyEdges(this._leftCol, this._leftSecCol);
      this._CopyEdges(this._aboveRow, this._aboveSecRow);
      this._SwapPred();
      this._SingleDirectionalPrediction(pAngle, w, h, 0, plane);
      for (var r = 0; r < h; ++r) {
        for (var c = 0; c < w; ++c) {
          this._pred[r][c] = (this._pred[r][c] + this._firstPred[r][c] + 1) >> 1;
        }
      }
      return;
    }
    var useIBP = applyIbp && (angleDelta & 1) == 0 && plane == 0 && (pAngle < 90 || pAngle > 180) && this._mrlIndex == 0;
    if (!useIBP) {
      return;
    }
    if (pAngle < 90) {
      Copy(this._IbpWeights(pAngle), this._directionalPredictionWeights);
      secondAngle = pAngle + 180;
    } else {
      Copy(this._IbpWeights(270 - pAngle), this._directionalPredictionWeights);
      secondAngle = pAngle - 180;
    }
    this._SwapPred();
    this._SingleDirectionalPrediction(secondAngle, w, h, this._mrlIndex, plane);
    var cShift = w >> (IbpWeightSizeLog2 + 1);
    var rShift = h >> (IbpWeightSizeLog2 + 1);
    for (var r = 0; r < h; ++r) {
      for (var c = 0; c < w; ++c) {
        var s = pAngle < 90 ? this._directionalPredictionWeights[r >> rShift][c >> cShift] : this._directionalPredictionWeights[c >> cShift][r >> rShift];
        this._pred[r][c] = Round2(this._firstPred[r][c] * s + this._pred[r][c] * (IbpWeightMax - s), IbpWeightShift);
      }
    }
  }

  /// <summary>7.13.2.8, Single directional prediction process.</summary>
  private void _SingleDirectionalPrediction(int pAngle, int w, int h, int mrlIndex, int plane) {
    var enableIdif = plane == 0;
    if (enableIdif) {
      var minBase = -(1 + mrlIndex);
      var maxBase = w + h - 1 + (mrlIndex << 1);
      if (pAngle > 90 && pAngle < 180) {
        this._leftCol[h + 16] = this._leftCol[(h - 1) + 16];
        this._aboveRow[w + 16] = this._aboveRow[(w - 1) + 16];
        this._leftCol[(h + 1) + 16] = this._leftCol[(h - 1) + 16];
        this._aboveRow[(w + 1) + 16] = this._aboveRow[(w - 1) + 16];
      } else {
        this._leftCol[(maxBase + 1) + 16] = this._leftCol[maxBase + 16];
        this._aboveRow[(maxBase + 1) + 16] = this._aboveRow[maxBase + 16];
        this._leftCol[(maxBase + 2) + 16] = this._leftCol[maxBase + 16];
        this._aboveRow[(maxBase + 2) + 16] = this._aboveRow[maxBase + 16];
      }
      this._leftCol[(minBase - 1) + 16] = this._leftCol[minBase + 16];
      this._aboveRow[(minBase - 1) + 16] = this._aboveRow[minBase + 16];
    }
    if (pAngle < 90) {
      var dx = DrIntraDerivative[pAngle];
      var maxBaseX = w + h - 1 + (mrlIndex << 1);
      for (var i = 0; i < h; ++i) {
        var idx = (i + 1 + mrlIndex) * dx;
        var shift = (idx >> 1) & 0x1F;
        for (var j = 0; j < w; ++j) {
          var baseValue = (idx >> 6) + j;
          if (baseValue < maxBaseX + (enableIdif ? 1 : 0)) {
            if (enableIdif) {
              var s = 0;
              for (var t = 0; t < 4; ++t) {
                s += DrInterpFilter[shift][t] * this._aboveRow[(baseValue + t - 1) + 16];
              }
              this._pred[i][j] = this._Clip1(Round2(s, 7));
            } else {
              this._pred[i][j] = Round2(this._aboveRow[baseValue + 16] * (32 - shift) + this._aboveRow[(baseValue + 1) + 16] * shift, 5);
            }
          } else {
            this._pred[i][j] = this._aboveRow[maxBaseX + 16];
          }
        }
      }
    } else if (pAngle > 90 && pAngle < 180) {
      var dx = DrIntraDerivative[180 - pAngle];
      var dy = DrIntraDerivative[pAngle - 90];
      for (var i = 0; i < h; ++i) {
        for (var j = 0; j < w; ++j) {
          var idx = (j << 6) - (i + 1 + mrlIndex) * dx;
          var baseValue = idx >> 6;
          if (baseValue >= -(1 + mrlIndex)) {
            var shift = (idx >> 1) & 0x1F;
            if (enableIdif) {
              var s = 0;
              for (var t = 0; t < 4; ++t) {
                s += DrInterpFilter[shift][t] * this._aboveRow[(baseValue + t - 1) + 16];
              }
              this._pred[i][j] = this._Clip1(Round2(s, 7));
            } else {
              this._pred[i][j] = Round2(this._aboveRow[baseValue + 16] * (32 - shift) + this._aboveRow[(baseValue + 1) + 16] * shift, 5);
            }
          } else {
            idx = (i << 6) - (j + 1 + mrlIndex) * dy;
            baseValue = idx >> 6;
            var shift = (idx >> 1) & 0x1F;
            if (enableIdif) {
              var s = 0;
              for (var t = 0; t < 4; ++t) {
                s += DrInterpFilter[shift][t] * this._leftCol[(baseValue + t - 1) + 16];
              }
              this._pred[i][j] = this._Clip1(Round2(s, 7));
            } else {
              this._pred[i][j] = Round2(this._leftCol[baseValue + 16] * (32 - shift) + this._leftCol[(baseValue + 1) + 16] * shift, 5);
            }
          }
        }
      }
    } else if (pAngle > 180) {
      var dy = DrIntraDerivative[270 - pAngle];
      var maxBaseY = w + h - 1 + (mrlIndex << 1);
      for (var i = 0; i < h; ++i) {
        for (var j = 0; j < w; ++j) {
          var idx = (j + 1 + mrlIndex) * dy;
          var baseValue = (idx >> 6) + i;
          var shift = (idx >> 1) & 0x1F;
          if (baseValue < maxBaseY + (enableIdif ? 1 : 0)) {
            if (enableIdif) {
              var s = 0;
              for (var t = 0; t < 4; ++t) {
                s += DrInterpFilter[shift][t] * this._leftCol[(baseValue + t - 1) + 16];
              }
              this._pred[i][j] = this._Clip1(Round2(s, 7));
            } else {
              this._pred[i][j] = Round2(this._leftCol[baseValue + 16] * (32 - shift) + this._leftCol[(baseValue + 1) + 16] * shift, 5);
            }
          } else {
            this._pred[i][j] = this._leftCol[maxBaseY + 16];
          }
        }
      }
    } else if (pAngle == 90) {
      for (var i = 0; i < h; ++i) {
        for (var j = 0; j < w; ++j) {
          this._pred[i][j] = this._aboveRow[j + 16];
        }
      }
    } else {
      for (var i = 0; i < h; ++i) {
        for (var j = 0; j < w; ++j) {
          this._pred[i][j] = this._leftCol[i + 16];
        }
      }
    }
  }

  /// <summary>7.13.2.9, IBP weights process.</summary>
  private int[][] _IbpWeights(int pAngle) {
    var shift = 0;
    var div = 0L;
    pAngle = Math.Max(39, pAngle);
    var dy = DrIntraDerivative[90 - pAngle];
    for (var r = 0; r < IbpWeightSize; ++r) {
      var y = dy;
      for (var c = 0; c < IbpWeightSize; ++c) {
        var dist = ((r + 1) << 6) + y;
        (shift, div) = this._ResolveDivisor(dist);
        shift -= DivLutBits;
        long weight0 = Round2(y * div, shift);
        this._ibpWeightsWeights[r][c] = (int)weight0;
        y += dy;
      }
    }
    return this._ibpWeightsWeights;
  }

  private void _FillPred(int w, int h, int value) {
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        this._pred[i][j] = value;
      }
    }
  }

  /// <summary>7.13.2.10, DC intra prediction process.</summary>
  private void _DcPrediction(bool haveLeft, bool haveAbove, int log2W, int log2H) {
    var w = 1 << log2W;
    var h = 1 << log2H;
    if (haveLeft && haveAbove) {
      var sum = 0;
      for (var k = 0; k < h; ++k) {
        sum += this._leftCol[k + 16];
      }
      for (var k = 0; k < w; ++k) {
        sum += this._aboveRow[k + 16];
      }
      var avg = this._Clip1(this._ApproxDivide(sum, w + h));
      this._FillPred(w, h, avg);
    } else if (haveLeft) {
      var sum = 0;
      for (var k = 0; k < h; ++k) {
        sum += this._leftCol[k + 16];
      }
      var leftAvg = Round2(sum, log2H);
      this._FillPred(w, h, leftAvg);
    } else if (haveAbove) {
      var sum = 0;
      for (var k = 0; k < w; ++k) {
        sum += this._aboveRow[k + 16];
      }
      var aboveAvg = Round2(sum, log2W);
      this._FillPred(w, h, aboveAvg);
    } else {
      this._FillPred(w, h, 1 << (this._bitDepth - 1));
    }
  }

  /// <summary>7.13.2.11, DC intra prediction subsampled process.</summary>
  private void _DcPredictionSubsampled(bool haveLeft, bool haveAbove, int log2W, int log2H) {
    var avg = 0;
    var w = 1 << log2W;
    var h = 1 << log2H;
    var sum = 0;
    var count = 0;
    if (haveLeft) {
      var stepH = h > 32 ? 2 : 1;
      for (var k = 0; k < h; k += stepH) {
        sum += this._leftCol[k + 16];
        ++count;
      }
    }
    if (haveAbove) {
      var stepW = w > 32 ? 2 : 1;
      for (var k = 0; k < w; k += stepW) {
        sum += this._aboveRow[k + 16];
        ++count;
      }
    }
    if (count == 0) {
      avg = 1 << (this._bitDepth - 1);
    } else {
      avg = this._Clip1(this._ApproxDivide(sum, count));
    }
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        this._pred[i][j] = avg;
      }
    }
  }

  private long _ApproxDivide(int num, int den) {
    var shift = 0;
    var scale = 0L;
    (shift, scale) = this._ResolveDivisor(den);
    return Round2(num * scale, shift);
  }

  /// <summary>7.13.2.12, IBP DC process.</summary>
  private void _IbpDc(bool haveLeft, bool haveAbove, int log2W, int log2H, int w, int h) {
    if (haveAbove) {
      for (var r = 0; r < (h >> 2); ++r) {
        for (var c = (w < h && haveLeft) ? w >> 2 : 0; c < w; ++c) {
          var s = IbpWeights[log2H - 2][r];
          this._pred[r][c] = Round2(this._aboveRow[c + 16] * (IbpWeightMax - s) + this._pred[r][c] * s, IbpWeightShift);
        }
      }
    }
    if (haveLeft) {
      for (var r = (w >= h && haveAbove) ? h >> 2 : 0; r < h; ++r) {
        for (var c = 0; c < (w >> 2); ++c) {
          var s = IbpWeights[log2W - 2][c];
          this._pred[r][c] = Round2(this._leftCol[r + 16] * (IbpWeightMax - s) + this._pred[r][c] * s, IbpWeightShift);
        }
      }
    }
  }

  /// <summary>7.13.2.13, Smooth intra prediction process.</summary>
  private void _SmoothPrediction(int mode, int log2W, int log2H, int w, int h) {
    var bl = this._leftCol[h + 16];
    var tr = this._aboveRow[w + 16];
    var scale = Round2(log2W + log2H - 4, 2);
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        var sTop = BlendWeightMax >> Math.Min(6, (i << 1) >> scale);
        var sLeft = BlendWeightMax >> Math.Min(6, (j << 1) >> scale);
        var top = this._aboveRow[j + 16];
        var left = this._leftCol[i + 16];
        var predH = tr + Round2((left - tr) * (w - 1 - j), log2W);
        var predV = bl + Round2((top - bl) * (h - 1 - i), log2H);
        var predH2 = predH + Round2((left - predH) * sLeft, 6);
        var predV2 = predV + Round2((top - predV) * sTop, 6);
        if (mode == SmoothHPred) {
          this._pred[i][j] = predH2;
        } else if (mode == SmoothVPred) {
          this._pred[i][j] = predV2;
        } else {
          this._pred[i][j] = Round2(predV2 + predH2, 1);
        }
      }
    }
  }

  private int _FilterCorner() {
    var s = this._leftCol[0 + 16] * 5 + this._aboveRow[(-1) + 16] * 6 + this._aboveRow[0 + 16] * 5;
    return Round2(s, 4);
  }

  /// <summary>7.13.2.17, Intra edge filter strength selection process.</summary>
  private int _IntraEdgeFilterStrengthSelection(int w, int h, int filterType, int delta) {
    var d = Math.Abs(delta);
    var blkWh = w + h;
    var strength = 0;
    if (filterType == 0) {
      if (blkWh <= 8) {
        if (d >= 56) {
          strength = 1;
        }
      } else if (blkWh <= 12) {
        if (d >= 40) {
          strength = 1;
        }
      } else if (blkWh <= 16) {
        if (d >= 40) {
          strength = 1;
        }
      } else if (blkWh <= 24) {
        if (d >= 8) {
          strength = 1;
        }
        if (d >= 16) {
          strength = 2;
        }
        if (d >= 32) {
          strength = 3;
        }
      } else if (blkWh <= 32) {
        strength = 1;
        if (d >= 4) {
          strength = 2;
        }
        if (d >= 32) {
          strength = 3;
        }
      } else {
        strength = 3;
      }
    } else {
      if (blkWh <= 8) {
        if (d >= 40) {
          strength = 1;
        }
        if (d >= 64) {
          strength = 2;
        }
      } else if (blkWh <= 16) {
        if (d >= 20) {
          strength = 1;
        }
        if (d >= 48) {
          strength = 2;
        }
      } else if (blkWh <= 24) {
        if (d >= 4) {
          strength = 3;
        }
      } else {
        strength = 3;
      }
    }
    return strength;
  }

  /// <summary>7.13.2.1, General.</summary>
  private int _GetCflLumaSample(int chromaX, int chromaY, bool clampX, bool clampY) {
    var lumaX = chromaX << this._subsamplingX;
    var lumaY = chromaY << this._subsamplingY;
    var sbRow = this._miRow >> MiHeightLog2[this._sbSize];
    var limitLumaY = sbRow * BlockHeight[this._sbSize] - 1;
    var filterIdx = this._cflDsFilterIndex;
    if (filterIdx == 3) {
      filterIdx = 0;
    }
    var t = 0;
    var subX = this._subsamplingX;
    var subY = this._subsamplingY;
    for (var dy = -subY; dy <= subY; ++dy) {
      for (var dx = -subX; dx <= subX; ++dx) {
        int v = this._currFrame[0][Math.Max(limitLumaY, lumaY + (clampY ? Math.Max(0, dy) : dy))][lumaX + (clampX ? Math.Max(0, dx) : dx)];
        if (subX != 0 && subY != 0) {
          t += CflFilters420[filterIdx][dy + subY][dx + subX] * v;
        } else if (subX != 0) {
          t += CflFilters422[filterIdx][dx + subX] * v;
        } else {
          t = 8 * v;
        }
      }
    }
    var r = t >> 3;
    return r;
  }

  /// <summary>7.13.2.4, DIP features process.</summary>
  private int[] _DipAvg(int dir, int n) {
    var down = n >> 2;
    for (var i = 0; i < 5; ++i) {
      var t = 0;
      for (var j = 0; j < down; ++j) {
        t += dir != 0 ? this._leftCol[(i * down + j) + 16] : this._aboveRow[(i * down + j) + 16];
      }
      this._dipAvgF[i] = (t + (down >> 1)) / down;
    }
    return (int[])this._dipAvgF.Clone();
  }

  /// <summary>7.13.2.15, Intra filter type above process.</summary>
  private int _GetFilterTypeAbove(int plane) {
    var r = 0;
    var c = 0;
    var aboveSmooth = 0;
    if ((plane == 0) ? this._availU : this._availUChroma) {
      if (plane > 0 && this._treeType == SharedPart) {
        r = this._chromaMiRow - 1;
        c = this._chromaMiCol;
      } else {
        r = this._miRow - 1;
        c = this._miCol;
      }
      aboveSmooth = this._IsSmooth(r, c, plane);
    }
    return aboveSmooth;
  }

  /// <summary>7.13.2.15, Intra filter type above process.</summary>
  private int _IsSmooth(int row, int col, int plane) {
    var mode = 0;
    if (plane == 0) {
      mode = this._yModes[row][col];
    } else {
      return this._uvSmooth[row][col];
    }
    return ((mode == SmoothPred || mode == SmoothVPred || mode == SmoothHPred ? 1 : 0));
  }

  /// <summary>7.13.2.16, Intra filter type left process.</summary>
  private int _GetFilterTypeLeft(int plane) {
    var r = 0;
    var c = 0;
    var leftSmooth = 0;
    if ((plane == 0) ? this._availL : this._availLChroma) {
      if (plane > 0 && this._treeType == SharedPart) {
        r = this._chromaMiRow;
        c = this._chromaMiCol - 1;
      } else {
        r = this._miRow;
        c = this._miCol - 1;
      }
      leftSmooth = this._IsSmooth(r, c, plane);
    }
    return leftSmooth;
  }
}
