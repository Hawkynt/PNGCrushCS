using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  /// <summary>5.20.3.2, Read partition syntax.</summary>
  private (bool, int) _PartitionImplied(int r, int c, int bSize) {
    if (bSize == Block4x4 || bSize >= Block4x32) {
      return (true, PartitionNone);
    }
    if (this._treeType == ChromaPart && bSize == Block8x8) {
      return (true, PartitionNone);
    }
    if (this._treeType == ChromaPart && bSize == Block64x64 && this._chromaPartitionKnown[r][c] != 0) {
      return (true, this._lumaPartitions[r][c]);
    }
    return this._PartitionImpliedAtBoundary(r, c, bSize);
  }

  /// <summary>5.20.3.2, Read partition syntax.</summary>
  private bool _IsUneven4wayPartitionAllowed(int bSize, int rectType) {
    if (!this._enableUneven4wayPartitions) {
      return false;
    }
    return this._treeType != ChromaPart || (rectType == RectHorz && BlockHeight[bSize] == 64) || (rectType == RectVert && BlockWidth[bSize] == 64);
  }

  /// <summary>5.20.4.1, Decode block syntax.</summary>
  private void _DecodeBlock(int r, int c, int subSize) {
    this._miRow = r;
    this._miCol = c;
    this._miSize = subSize;
    var bw4 = Num4x4BlocksWide[subSize];
    var bh4 = Num4x4BlocksHigh[subSize];
    this._UpdateIbcBuffers(r, c);
    for (var y = 0; y < bh4; ++y) {
      for (var x = 0; x < bw4; ++x) {
        this._ibcCoded[r + y][x + c] = 1;
      }
    }
    if (this._hasChroma) {
      this._availUChroma = this._IsInside(this._chromaMiRow - 1, this._chromaMiCol);
      this._availLChroma = this._IsInside(this._chromaMiRow, this._chromaMiCol - 1);
    } else {
      this._availUChroma = false;
      this._availLChroma = false;
    }
    this._nNum = 0;
    this._nNumBuf = 0;
    this._AddNeighbor(r + bh4 - 1, c - 1);
    this._AddNeighbor(r - 1, c + bw4 - 1);
    this._AddNeighbor(r, c - 1);
    this._AddNeighbor(r - 1, c);
    for (var n = 0; n < this._nNumBuf; ++n) {
      for (var list = 0; list < 2; ++list) {
        this._nRefFrame[n][list] = this._refFrames[this._nPosBuf[n][0]][this._nPosBuf[n][1] * 2 + list];
      }
      this._nIntra[n] = (!(this._isInters[this._nPosBuf[n][0]][this._nPosBuf[n][1]] != 0) ? 1 : 0);
      this._nSingle[n] = (!this._IsInterRefFrame(this._nRefFrame[n][1]) ? 1 : 0);
    }
    this._ModeInfo();
    this._PaletteTokens();
    if (this._treeType != ChromaPart) {
      this._ReadBlockTxSize();
    }
    if (this._skipFlag) {
      this._ResetBlockContext(bw4, bh4);
    }
    var isCompound = this._IsInterRefFrame(this._refFrame[1]);
    for (var y = 0; y < bh4; ++y) {
      for (var x = 0; x < bw4; ++x) {
        if (this._planeStart == 0) {
          this._intraJointModes[r + y][c + x] = this._intraJointMode;
          this._yModes[r + y][c + x] = this._yMode;
          this._angleDeltaYs[r + y][c + x] = this._angleDeltaY;
          for (var refList = 0; refList < 2; ++refList) {
            this._refFrames[r + y][(c + x) * 2 + refList] = this._refFrame[refList];
          }
          this._miSizes[0][r + y][c + x] = this._miSize;
          var w = bw4 * 4;
          var h = bh4 * 4;
          this._tipSizes16x16[r + y][c + x] = this._enableTipRefinemv ? ((w == 256 && h == 256 ? 1 : 0)) : ((w >= 16 && h >= 16 ? 1 : 0));
          this._leftMiSizes[0][r + y] = this._miSize;
          this._aboveMiSizes[0][c + x] = this._miSize;
          this._miColStartGrid[r + y][c + x] = this._miColStart;
          this._miRowStartGrid[r + y][c + x] = this._miRowStart;
          this._miColEndGrid[r + y][c + x] = this._miColEnd;
          this._miRowEndGrid[r + y][c + x] = this._miRowEnd;
          this._miColBase[0][r + y][c + x] = this._miCol;
          this._miRowBase[0][r + y][c + x] = this._miRow;
          if (this._isInter) {
            if (!this._useIntrabc) {
              this._compGroupIdxs[r + y][c + x] = (this._compGroupIdx ? 1 : 0);
            }
            this._interpFilters[r + y][c + x] = this._interpFilter;
            for (var refList = 0; refList < 1 + (isCompound ? 1 : 0); ++refList) {
              this._mvs[r + y][(c + x) * 2 + refList] = this._blockMvs[refList];
              this._subMvs[r + y][(c + x) * 2 + refList] = this._blockMvs[refList];
            }
          }
          this._subPuColBase[0][r + y][c + x] = c;
          this._subPuRowBase[0][r + y][c + x] = r;
          this._subPuSize[0][r + y][c + x] = MaxTxSizeRect[this._miSize];
        }
      }
    }
    if (this._hasChroma) {
      var uvSmooth = !this._isInter && (this._uvMode == SmoothPred || this._uvMode == SmoothVPred || this._uvMode == SmoothHPred);
      for (var y = 0; y < Num4x4BlocksHigh[this._chromaMiSize]; ++y) {
        for (var x = 0; x < Num4x4BlocksWide[this._chromaMiSize]; ++x) {
          this._miSizes[1][this._chromaMiRow + y][this._chromaMiCol + x] = this._chromaMiSize;
          this._leftMiSizes[1][this._chromaMiRow + y] = this._chromaMiSize;
          this._aboveMiSizes[1][this._chromaMiCol + x] = this._chromaMiSize;
          this._miColBase[1][this._chromaMiRow + y][this._chromaMiCol + x] = this._chromaMiCol;
          this._miRowBase[1][this._chromaMiRow + y][this._chromaMiCol + x] = this._chromaMiRow;
          this._uvSmooth[this._chromaMiRow + y][this._chromaMiCol + x] = (uvSmooth ? 1 : 0);
          this._uvCfls[this._chromaMiRow + y][this._chromaMiCol + x] = (!this._isInter && (this._uvMode == UvCflPred) ? 1 : 0);
          this._subPuColBase[1][this._chromaMiRow + y][this._chromaMiCol + x] = this._chromaMiCol;
          this._subPuRowBase[1][this._chromaMiRow + y][this._chromaMiCol + x] = this._chromaMiRow;
          this._subPuSize[1][this._chromaMiRow + y][this._chromaMiCol + x] = MaxTxSizeRect[this._chromaMiSize];
          this._regionTypes[this._chromaMiRow + y][this._chromaMiCol + x] = this._regionType;
          this._chromaSegmentIds[this._chromaMiRow + y][this._chromaMiCol + x] = this._segmentId;
          this._chromaQIndex[this._chromaMiRow + y][this._chromaMiCol + x] = this._currentQIndex;
        }
      }
    }
    this._ComputePrediction();
    this._Residual();
    if (this._isInter && this._motionMode >= Localwarp) {
      this._UpdateWarpParamBank(this._refFrame, this._localWarpParams, 0);
    }
    if (this._enableRefmvbank && this._bruMode == BruActive && this._refMvBankHits < MaxRmbSbHits) {
      if (this._isInter) {
        this._UpdateRefMvBank(this._refFrame, this._blockMvs, this._cwpIdx, 1);
      } else {
        this._UpdateRefMvCount();
      }
    }
    for (var y = 0; y < bh4; ++y) {
      for (var x = 0; x < bw4; ++x) {
        if (this._planeStart == 0) {
          for (var refList = 0; refList < 1 + (isCompound ? 1 : 0); ++refList) {
            for (var i = 0; i < 6; ++i) {
              this._warpParams[r + y][(c + x) * 2 + refList][i] = this._localWarpParams[refList][i];
            }
          }
          this._isInters[r + y][c + x] = (this._isInter ? 1 : 0);
          this._skipModes[r + y][c + x] = (this._skipMode ? 1 : 0);
          this._skips[r + y][c + x] = (this._skipFlag ? 1 : 0);
          this._cwpIdxs[r + y][c + x] = this._cwpIdx;
          this._fscModes[r + y][c + x] = (this._fscMode ? 1 : 0);
          this._usesMrls[r + y][c + x] = (this._codedMrlIndex > 0 ? (this._mrlSecIndex ? 2 : 1) : 0);
          this._usesAmvds[r + y][c + x] = (this._useAmvd ? 1 : 0);
          this._useDip[r + y][c + x] = (this._codedUseDip ? 1 : 0);
          this._useMostProbablePrecisions[r + y][c + x] = (this._useMostProbablePrecision ? 1 : 0);
          this._mvPrecisions[r + y][c + x] = this._useIntrabc ? this._frameMvPrecision : this._mvPrecision;
          this._morphPreds[r + y][c + x] = (this._useIntrabc && this._morphPred ? 1 : 0);
          this._segmentIds[r + y][c + x] = this._segmentId;
          this._paletteSizes[r + y][c + x] = this._paletteSizeY;
          for (var i = 0; i < this._paletteSizeY; ++i) {
            this._paletteColors[r + y][c + x][i] = this._paletteColorsY[i];
          }
          this._motionModes[r + y][c + x] = this._motionMode;
          this._lumaQIndex[r + y][c + x] = this._currentQIndex;
        }
      }
    }
    if (this._planeStart == 0) {
      if (isCompound && this._OpflAllowedForRefs(this._refFrame) && this._useOptflow) {
        this._MotionFieldMotionVectorStorage(r, c, subSize, 1);
      } else if (isCompound && this._compoundType == CompoundAverage && this._useRefinemv) {
        this._MotionFieldMotionVectorStorage(r, c, subSize, 2);
      } else if (this._refFrame[0] == TipFrame) {
        if (this._StoreRefinedMvs()) {
          this._MotionFieldMotionVectorStorage(r, c, subSize, this._lumaUseOptflowRefinement ? 1 : 2);
        } else {
          this._MotionFieldMotionVectorStorage(r, c, subSize, 0);
        }
      } else {
        this._MotionFieldMotionVectorStorage(r, c, subSize, 0);
      }
    }
  }

  /// <summary>5.20.4.1, Decode block syntax.</summary>
  private void _ResetBlockContext(int bw4, int bh4) {
    for (var plane = 0; plane < 1 + 2 * (this._hasChroma ? 1 : 0); ++plane) {
      var c = plane > 0 ? this._chromaMiCol : this._miCol;
      var r = plane > 0 ? this._chromaMiRow : this._miRow;
      var w4 = plane > 0 ? Num4x4BlocksWide[this._chromaMiSize] : bw4;
      var h4 = plane > 0 ? Num4x4BlocksHigh[this._chromaMiSize] : bh4;
      var subX = plane > 0 ? this._subsamplingX : 0;
      var subY = plane > 0 ? this._subsamplingY : 0;
      for (var i = c >> subX; i < ((c + w4) >> subX); ++i) {
        this._aboveLevelContext[plane][i] = 0;
        this._aboveDcContext[plane][i] = 0;
      }
      for (var i = r >> subY; i < ((r + h4) >> subY); ++i) {
        this._leftLevelContext[plane][i] = 0;
        this._leftDcContext[plane][i] = 0;
      }
    }
  }

  /// <summary>5.20.4.1, Decode block syntax.</summary>
  private void _UpdateWarpParamBank(Span<int> refFrames, Span<int[]> parameters, int candFromSbAbove) {
    var idx = 0;
    var isCompound = this._IsInterRefFrame(refFrames[1]) && !(candFromSbAbove != 0);
    for (var refList = 0; refList < 1 + (isCompound ? 1 : 0); ++refList) {
      if (this._warpBankHits >= MaxWarpSbHits) {
        return;
      }
      ++this._warpBankHits;
      var reference = refFrames[refList];
      var found = -1;
      var count = this._warpBankSize[reference];
      var start = this._warpBankStart[reference];
      for (var i = 0; i < count; ++i) {
        idx = (start + i) % WarpParamBankSize;
        if (this._ParamsEqual(this._warpBankParams[reference][idx], parameters[refList]) != 0) {
          found = i;
          break;
        }
      }
      if (found >= 0) {
        for (var j = 0; j < 6; ++j) {
          this._updateWarpParamBankTmpParams[j] = this._warpBankParams[reference][idx][j];
        }
        for (var i = found; i < count - 1; ++i) {
          var idx0 = (start + i) % WarpParamBankSize;
          var idx1 = (start + i + 1) % WarpParamBankSize;
          for (var j = 0; j < 6; ++j) {
            this._warpBankParams[reference][idx0][j] = this._warpBankParams[reference][idx1][j];
          }
        }
        var tail = (start + count - 1) % WarpParamBankSize;
        for (var j = 0; j < 6; ++j) {
          this._warpBankParams[reference][tail][j] = this._updateWarpParamBankTmpParams[j];
        }
      } else {
        idx = (start + count) % WarpParamBankSize;
        for (var j = 0; j < 6; ++j) {
          this._warpBankParams[reference][idx][j] = parameters[refList][j];
        }
        if (count < WarpParamBankSize) {
          this._warpBankSize[reference] = count + 1;
        } else {
          this._warpBankStart[reference] = (start + 1) % WarpParamBankSize;
        }
      }
    }
  }

  /// <summary>5.20.4.1, Decode block syntax.</summary>
  private int _ParamsEqual(Span<int> paramsA, Span<int> paramsB) {
    for (var i = 2; i < 6; ++i) {
      if (paramsA[i] != paramsB[i]) {
        return 0;
      }
    }
    return 1;
  }

  /// <summary>5.20.4.1, Decode block syntax.</summary>
  private void _UpdateRefMvBank(Span<int> refFrames, Span<Av2Mv> mvs, int cwpIdx, int fromWithinSb) {
    var idx = 0;
    if (fromWithinSb != 0) {
      this._UpdateRefMvCount();
      if (this._refMvRemainHits == 0 || this._refMvUnitHits >= 16) {
        return;
      }
      --this._refMvRemainHits;
      ++this._refMvUnitHits;
    }
    ++this._refMvBankHits;
    var r0 = refFrames[0];
    var r1 = refFrames[1];
    var isCompound = this._IsInterRefFrame(r1);
    var reference = this._GetRmbListIndex(refFrames);
    for (var i = 0; i < 6; ++i) {
      this._updateRefMvBankP[i] = 0;
    }
    this._updateRefMvBankP[0] = cwpIdx;
    this._updateRefMvBankP[1] = isCompound ? r0 + (r1 + 1) * BankRefsPerFrame : r0;
    this._updateRefMvBankP[2] = mvs[0][0];
    this._updateRefMvBankP[3] = mvs[0][1];
    if (isCompound) {
      this._updateRefMvBankP[4] = mvs[1][0];
      this._updateRefMvBankP[5] = mvs[1][1];
    }
    var found = -1;
    var count = this._refMvBankSize[reference];
    var start = this._refMvBankStart[reference];
    for (var i = 0; i < count; ++i) {
      idx = (start + i) % RefMvBankSize;
      if (this._RmbParamsEqual(this._refMvBankParams[reference][idx], this._updateRefMvBankP) != 0) {
        found = i;
        break;
      }
    }
    if (found >= 0) {
      for (var i = 0; i < 6; ++i) {
        this._updateRefMvBankTmpParams[i] = this._refMvBankParams[reference][idx][i];
      }
      for (var i = found; i < count - 1; ++i) {
        var idx0 = (start + i) % RefMvBankSize;
        var idx1 = (start + i + 1) % RefMvBankSize;
        for (var j = 0; j < 6; ++j) {
          this._refMvBankParams[reference][idx0][j] = this._refMvBankParams[reference][idx1][j];
        }
      }
      var tail = (start + count - 1) % RefMvBankSize;
      for (var j = 0; j < 6; ++j) {
        this._refMvBankParams[reference][tail][j] = this._updateRefMvBankTmpParams[j];
      }
      return;
    }
    idx = (start + count) % RefMvBankSize;
    for (var j = 0; j < 6; ++j) {
      this._refMvBankParams[reference][idx][j] = this._updateRefMvBankP[j];
    }
    if (count < RefMvBankSize) {
      this._refMvBankSize[reference] = count + 1;
    } else {
      this._refMvBankStart[reference] = (start + 1) % RefMvBankSize;
    }
  }

  /// <summary>5.20.4.1, Decode block syntax.</summary>
  private void _AddNeighbor(int nRow, int nCol) {
    var aboveSbBoundary = (this._miRow >> MiWidthLog2[this._sbSize]) != (nRow >> MiWidthLog2[this._sbSize]);
    if (this._nNum < 2 && this._IsInside(nRow, nCol) && !aboveSbBoundary) {
      this._nPos[this._nNum][0] = nRow;
      this._nPos[this._nNum][1] = nCol;
      this._nNum += 1;
    }
    if (this._nNumBuf < 2 && this._IsInside(nRow, nCol)) {
      this._nPosBuf[this._nNumBuf][0] = nRow;
      this._nPosBuf[this._nNumBuf][1] = nCol;
      this._nNumBuf += 1;
    }
  }

  /// <summary>5.20.4.1, Decode block syntax.</summary>
  private void _UpdateRefMvCount() {
    if (this._treeType != ChromaPart) {
      var sbSize4 = Num4x4BlocksWide[this._sbSize];
      var unitSize4 = sbSize4 >> 3;
      var unitCount = Math.Max(Num4x4BlocksWide[this._miSize] / unitSize4, 1) * Math.Max(Num4x4BlocksHigh[this._miSize] / unitSize4, 1);
      if (this._miRow % sbSize4 == 0 && this._miCol % sbSize4 == 0) {
        this._refMvRemainHits = Math.Max(unitCount, 4);
        this._refMvUnitHits = 0;
      } else if (this._miRow % unitSize4 == 0 && this._miCol % unitSize4 == 0) {
        this._refMvRemainHits += unitCount;
        this._refMvUnitHits = 0;
      }
    }
  }

  /// <summary>5.20.4.1, Decode block syntax.</summary>
  private int _RmbParamsEqual(Span<int> paramsA, Span<int> paramsB) {
    for (var i = 1; i < 6; ++i) {
      if (paramsA[i] != paramsB[i]) {
        return 0;
      }
    }
    return 1;
  }

  /// <summary>5.20.4.1, Decode block syntax.</summary>
  private void _UpdateIbcBuffers(int miRow, int miCol) {
    var bufRow = miRow >> (IbcBufferSizeLog2 - MiSizeLog2);
    var bufCol = miCol >> (IbcBufferSizeLog2 - MiSizeLog2);
    if (bufRow != this._ibcBufferCurRow || bufCol != this._ibcBufferCurCol) {
      var blkIdx = this._IbcBufferIndex(this._ibcBufferCurRow, this._ibcBufferCurCol);
      this._ibcBufferRow[blkIdx] = this._ibcBufferCurRow;
      this._ibcBufferCol[blkIdx] = this._ibcBufferCurCol;
      this._ibcBufferValid[blkIdx] = 1;
      if (this._sbSize == Block64x64) {
        var bruRow = this._ibcBufferCurRow << (IbcBufferSizeLog2 - MiSizeLog2);
        var bruCol = this._ibcBufferCurCol << (IbcBufferSizeLog2 - MiSizeLog2);
        if (this._bruModes[bruRow][bruCol] == BruInactive) {
          for (var i = 0; i < IbcNumBuffers; ++i) {
            this._ibcBufferValid[i] = 0;
          }
        }
      }
      this._ibcBufferCurRow = bufRow;
      this._ibcBufferCurCol = bufCol;
    }
  }

  /// <summary>5.20.4.1, Decode block syntax.</summary>
  private int _IbcBufferIndex(int row, int col) {
    if (this._sbSize == Block64x64) {
      return col & 3;
    } else {
      return (col & 1) | ((row & 1) << 1);
    }
  }

  /// <summary>5.20.4.1, Decode block syntax.</summary>
  private bool _StoreRefinedMvs() {
    return TipWeightingFactor[this._tipGlobalWtdIndex] == CwpEqual && this._enableTipRefinemv && this._numFutureRefs > 0 && this._numPastRefs > 0;
  }

  /// <summary>5.20.5.1, Mode info syntax.</summary>
  private void _ModeInfo() {
    if (this._bruMode != BruActive) {
      this._BruModeInfo();
    } else if (this._frameIsIntra) {
      this._IntraFrameModeInfo();
    } else {
      this._InterFrameModeInfo();
    }
  }

  /// <summary>5.20.5.2, BRU mode info syntax.</summary>
  private void _BruModeInfo() {
    this._useIntrabc = false;
    this._skipFlag = true;
    this._segmentId = 0;
    this._lossless = this._losslessArray[this._segmentId];
    this._skipMode = false;
    this._isInter = true;
    this._refFrame[0] = this._isBridge ? 0 : this._bruRef;
    this._refFrame[1] = None;
    this._codedMrlIndex = 0;
    this._codedUseDip = false;
    this._fscMode = false;
    this._useDpcmY = false;
    this._useDpcmUv = false;
    this._paletteSizeY = 0;
    this._mvPrecision = MvPrecisionOnePel;
    this._useMostProbablePrecision = false;
    this._intraJointMode = DcPred;
    this._useBawp = false;
    this._useAmvd = false;
    this._cwpIdx = CwpEqual;
    this._currentQIndex = this._baseQIdx;
    this._useOptflow = false;
    this._useRefinemv = false;
    this._yMode = Newmv;
    this._motionMode = Simple;
    this._blockMvs[0][0] = 0;
    this._blockMvs[0][1] = 0;
    this._interpFilter = EighttapSharp;
    this._ReadGdf();
    this._ReadCcso();
    for (var r = this._miRow; r < this._miRow + Num4x4BlocksHigh[this._miSize]; ++r) {
      this._leftSegPredContext[r] = 0;
    }
    for (var c = this._miCol; c < this._miCol + Num4x4BlocksWide[this._miSize]; ++c) {
      this._aboveSegPredContext[c] = 0;
    }
  }

  /// <summary>5.20.5.3, Intra frame mode info syntax.</summary>
  private void _IntraFrameModeInfo() {
    this._skipFlag = false;
    if (this._segIdPreSkip != 0) {
      this._IntraSegmentId();
    }
    this._skipMode = false;
    this._useMostProbablePrecision = false;
    this._mvPrecision = this._frameMvPrecision;
    this._cwpIdx = CwpEqual;
    this._motionMode = Simple;
    if (this._allowIntrabc && this._treeType != ChromaPart && BlockWidth[this._miSize] <= 64 && BlockHeight[this._miSize] <= 64 && this._miSize != Block64x64) {
      this._useIntrabc = this._ReadSymbolFlag(Av2CdfLayout.Intrabc + this._CtxUseIntrabc() * 3);
    } else {
      this._useIntrabc = false;
    }
    if (this._useIntrabc) {
      this._ReadSkip();
    } else {
      this._skipFlag = false;
    }
    if (!(this._segIdPreSkip != 0)) {
      this._IntraSegmentId();
    }
    if (this._treeType != ChromaPart) {
      this._ReadGdf();
      this._ReadCdef();
      this._ReadCcso();
      this._ReadDeltaQindex();
    }
    this._readDeltas = false;
    this._refFrame[0] = IntraFrame;
    this._refFrame[1] = None;
    this._fscMode = false;
    if (this._useIntrabc) {
      this._isInter = true;
      this._codedMrlIndex = 0;
      this._ReadIntrabcInfo();
    } else {
      this._isInter = false;
      this._paletteSizeY = 0;
      if (this._treeType != ChromaPart) {
        this._ReadIntraYMode();
      } else {
        this._yMode = this._yModes[this._miRow][this._miCol];
        this._angleDeltaY = this._angleDeltaYs[this._miRow][this._miCol];
        this._paletteSizeY = this._paletteSizes[this._miRow][this._miCol];
      }
      if (this._hasChroma) {
        this._ReadIntraUvMode();
        if (this._uvMode == UvCflPred) {
          this._ReadCflAlphas();
        }
      }
      if (this._miSize >= Block8x8 && BlockWidth[this._miSize] <= 64 && BlockHeight[this._miSize] <= 64 && this._allowScreenContentTools != 0) {
        this._PaletteModeInfo();
      }
      if (this._treeType != ChromaPart) {
        this._DipModeInfo();
      }
    }
  }

  /// <summary>5.20.5.4, Read intra block copy syntax.</summary>
  private void _ReadIntrabcInfo() {
    this._intraJointMode = DcPred;
    this._codedMrlIndex = 0;
    this._codedUseDip = false;
    this._fscMode = false;
    this._angleDeltaY = 0;
    this._useBawp = false;
    this._useAmvd = false;
    this._warpmvWithMvd = false;
    this._useRefinemv = false;
    this._decidedAgainstRefinemv = 0;
    this._useDpcmY = false;
    this._useDpcmUv = false;
    this._cwpIdx = CwpEqual;
    this._yMode = DcPred;
    this._uvMode = DcPred;
    this._motionMode = Simple;
    this._compoundType = CompoundAverage;
    this._paletteSizeY = 0;
    this._interpFilter = Bilinear;
    this._refFrame[0] = IntraFrame;
    this._refFrame[1] = None;
    this._mvPrecision = this._forceIntegerMv != 0 ? MvPrecisionOnePel : MvPrecisionQuarterPel;
    this._useMostProbablePrecision = false;
    this._deriveWrl = false;
    this._isAdaptiveMvd = false;
    this._FindMvStack(false);
    var m = this._maxBvpDrlBitsMinus1 + 1;
    this._intrabcMode = this._ReadSymbolFlag(Av2CdfLayout.IntrabcMode);
    this._refMvIdx = 0;
    for (var idx = 0; idx < m; ++idx) {
      this._intrabcDrlMode = this._ReadLiteral(1) != 0;
      if (!this._intrabcDrlMode) {
        this._refMvIdx = idx;
        break;
      }
      this._refMvIdx = idx + 1;
    }
    if (!this._intrabcMode && !(this._forceIntegerMv != 0)) {
      this._intrabcPrecision = this._ReadSymbolFlag(Av2CdfLayout.IntrabcPrecision);
      this._mvPrecision = this._intrabcPrecision ? MvPrecisionQuarterPel : MvPrecisionOnePel;
    }
    this._AssignMv(false);
    if (this._frameIsIntra && this._allowScreenContentTools != 0 && this._enableBawp) {
      this._morphPred = this._ReadSymbolFlag(Av2CdfLayout.MorphPred + this._CtxMorphPred() * 3);
    } else {
      this._morphPred = false;
    }
  }

  /// <summary>5.20.5.5, Read intra Y mode syntax.</summary>
  private void _ReadIntraYMode() {
    var modeIdx = 0;
    if (this._lossless != 0) {
      this._useDpcmY = this._ReadSymbolFlag(Av2CdfLayout.UseDpcmY);
    } else {
      this._useDpcmY = false;
    }
    if (this._useDpcmY) {
      this._dpcmModeY = this._ReadSymbolFlag(Av2CdfLayout.DpcmModeY);
      this._angleDeltaY = 0;
      this._codedMrlIndex = 0;
      if (this._dpcmModeY) {
        this._yMode = HPred;
        this._intraJointMode = 50;
      } else {
        this._yMode = VPred;
        this._intraJointMode = 22;
      }
      if (this._AllowFscIntra()) {
        this._fscMode = this._ReadSymbolFlag(Av2CdfLayout.FscMode + this._CtxFscMode() * 18 + FscBsizeGroups[this._miSize] * 3);
      }
      return;
    }
    this._yModeSet = this._ReadSymbol(Av2CdfLayout.YModeSet, 4);
    if (this._yModeSet == 0) {
      this._yModeIndex = this._ReadSymbol(Av2CdfLayout.YModeIndex + this._CtxYMode() * 9, 8);
      modeIdx = this._yModeIndex;
      if (this._yModeIndex == ModeIndexCount - 1) {
        this._yModeOffset = this._ReadSymbol(Av2CdfLayout.YModeOffset + this._CtxYMode() * 7, 6);
        modeIdx += this._yModeOffset;
      }
    } else {
      this._ySecondMode = this._ReadLiteral(4);
      modeIdx = FirstModeCount + (this._yModeSet - 1) * SecondModeCount + this._ySecondMode;
    }
    var modeDelta = this._GetIntraYModeSet(modeIdx);
    this._intraJointMode = modeDelta;
    if (modeDelta < NonDirectionalModesCount) {
      this._yMode = ReorderedYMode[modeDelta];
      this._angleDeltaY = 0;
    } else {
      modeDelta -= NonDirectionalModesCount;
      this._yMode = ReorderedYMode[modeDelta / TotalAngleDeltaCount + NonDirectionalModesCount];
      this._angleDeltaY = (modeDelta % TotalAngleDeltaCount) - MaxAngleDelta;
    }
    if (this._treeType != ChromaPart && this._AllowFscIntra()) {
      this._fscMode = this._ReadSymbolFlag(Av2CdfLayout.FscMode + this._CtxFscMode() * 18 + FscBsizeGroups[this._miSize] * 3);
    }
    if (this._enableMrls && this._IsDirectionalMode(this._yMode) != 0) {
      this._codedMrlIndex = this._ReadSymbol(Av2CdfLayout.MrlIndex + this._CtxMrlIndex() * 5, 4);
      if (this._codedMrlIndex > 0) {
        this._mrlSecIndex = this._ReadSymbolFlag(Av2CdfLayout.MrlSecIndex + this._CtxMrlSecIndex() * 3);
      }
    } else {
      this._codedMrlIndex = 0;
    }
  }

  /// <summary>5.20.5.5, Read intra Y mode syntax.</summary>
  private int _GetJointMode(int dir) {
    var mvRow = 0;
    var mvCol = 0;
    if (dir != 0) {
      mvRow = this._miRow - 1;
      mvCol = this._miCol + Num4x4BlocksWide[this._miSize] - 1;
    } else {
      mvCol = this._miCol - 1;
      mvRow = this._miRow + Num4x4BlocksHigh[this._miSize] - 1;
    }
    if (this._IsInside(mvRow, mvCol)) {
      return this._intraJointModes[mvRow][mvCol];
    }
    return DcPred;
  }

  /// <summary>5.20.5.5, Read intra Y mode syntax.</summary>
  private int _GetIntraYModeSet(int modeIdx) {
    if (modeIdx < NonDirectionalModesCount) {
      return modeIdx;
    }
    modeIdx -= NonDirectionalModesCount;
    for (var i = 0; i < DirectionalModesCount; ++i) {
      this._getIntraYModeSetIsDirSelected[i] = 0;
    }
    if (this._miSize >= Block8x8) {
      var count = 0;
      for (var dir = 0; dir < 2; ++dir) {
        var mode = this._GetJointMode(dir);
        if (mode >= NonDirectionalModesCount) {
          mode -= NonDirectionalModesCount;
          if (count == 0 || mode != this._getIntraYModeSetDirModes[0]) {
            if (modeIdx == 0) {
              return mode + NonDirectionalModesCount;
            }
            modeIdx -= 1;
            this._getIntraYModeSetIsDirSelected[mode] = 1;
            this._getIntraYModeSetDirModes[count] = mode;
            count += 1;
          }
        }
      }
      if (BlockWidth[this._miSize] * BlockHeight[this._miSize] > 64) {
        for (var i = 1; i <= 4; ++i) {
          for (var j = 0; j < count; ++j) {
            for (var sgn = -1; sgn <= 1; sgn += 2) {
              var mode = this._getIntraYModeSetDirModes[j] + i * sgn;
              if (mode < 0) {
                mode += DirectionalModesCount;
              } else if (mode >= DirectionalModesCount) {
                mode -= DirectionalModesCount;
              }
              if (!(this._getIntraYModeSetIsDirSelected[mode] != 0)) {
                if (modeIdx == 0) {
                  return mode + NonDirectionalModesCount;
                }
                modeIdx -= 1;
                this._getIntraYModeSetIsDirSelected[mode] = 1;
              }
            }
          }
        }
      }
    }
    for (var i = 0; i < DirectionalModesCount; ++i) {
      var mode = DefaultModeListY[i];
      if (!(this._getIntraYModeSetIsDirSelected[mode] != 0)) {
        if (modeIdx == 0) {
          return mode + NonDirectionalModesCount;
        }
        modeIdx -= 1;
      }
    }
    throw new System.IO.InvalidDataException("The AV2 stream holds a value that has no meaning.");
  }

  /// <summary>5.20.5.5, Read intra Y mode syntax.</summary>
  private bool _AllowFscIntra() {
    var w = BlockWidth[this._miSize];
    var h = BlockHeight[this._miSize];
    return this._enableIdtxIntra && w <= FscMax && h <= FscMax;
  }

  /// <summary>5.20.5.6, Read intra UV mode syntax.</summary>
  private void _ReadIntraUvMode() {
    var cflAllowed = false;
    if (this._lossless != 0) {
      this._useDpcmUv = this._ReadSymbolFlag(Av2CdfLayout.UseDpcmUv);
    } else {
      this._useDpcmUv = false;
    }
    if (this._useDpcmUv) {
      this._dpcmModeUv = this._ReadSymbolFlag(Av2CdfLayout.DpcmModeUv);
      if (this._dpcmModeUv) {
        this._uvMode = HPred;
      } else {
        this._uvMode = VPred;
      }
      if (this._uvMode == this._yMode) {
        this._angleDeltaUV = this._angleDeltaY;
      } else {
        this._angleDeltaUV = 0;
      }
      return;
    }
    var planeSz = this._GetPlaneResidualSize(this._chromaMiSize, 1);
    if (!this._enableCflIntra) {
      cflAllowed = false;
    } else if (this._treeType == ChromaPart && this._frameIsIntra && !(this._cflAllowedInSdp != 0)) {
      cflAllowed = false;
    } else if (this._lossless != 0) {
      cflAllowed = planeSz == Block4x4;
    } else {
      cflAllowed = BlockWidth[planeSz] <= 64 && BlockHeight[planeSz] <= 64;
    }
    if (cflAllowed || this._IsMhccpAllowed()) {
      this._isCfl = this._ReadSymbolFlag(Av2CdfLayout.IsCfl + this._CtxIsCfl() * 3);
      if (this._isCfl) {
        this._angleDeltaUV = 0;
        this._uvMode = UvCflPred;
        return;
      }
    }
    this._codedUvMode = this._ReadSymbol(Av2CdfLayout.UVModeCflNotAllowed + this._IsDirectionalMode(this._yMode) * 9, 8);
    if (this._codedUvMode == ChromaModeCount - 1) {
      this._uvModeIdx = this._ReadLiteral(3);
      this._codedUvMode += this._uvModeIdx;
    }
    this._uvMode = this._GetIntraUvModeSet(this._codedUvMode);
    if (this._uvMode == this._yMode) {
      this._angleDeltaUV = this._angleDeltaY;
    } else {
      this._angleDeltaUV = 0;
    }
  }

  /// <summary>5.20.5.6, Read intra UV mode syntax.</summary>
  private int _GetIntraUvModeSet(int modeIdx) {
    if (this._IsDirectionalMode(this._yMode) != 0) {
      if (modeIdx == 0) {
        return this._yMode;
      }
      modeIdx -= 1;
    }
    for (var i = 0; i < UvIntraModesCflNotAllowed; ++i) {
      var mode = DefaultModeListUv[i];
      if (mode != this._yMode || !(this._IsDirectionalMode(this._yMode) != 0)) {
        if (modeIdx == 0) {
          return mode;
        }
        modeIdx -= 1;
      }
    }
    throw new System.IO.InvalidDataException("The AV2 stream holds a value that has no meaning.");
  }

  /// <summary>5.20.5.6, Read intra UV mode syntax.</summary>
  private bool _IsMhccpAllowed() {
    var planeSz = this._GetPlaneResidualSize(this._chromaMiSize, 1);
    if (!this._enableMhccp) {
      return false;
    } else if (this._treeType == ChromaPart && this._frameIsIntra && !(this._cflAllowedInSdp != 0)) {
      return false;
    } else if (this._lossless != 0) {
      return planeSz == Block4x4;
    } else {
      var w = BlockWidth[planeSz];
      var h = BlockHeight[planeSz];
      return (w > 4 || h > 4) && w <= 32 && h <= 32;
    }
  }

  /// <summary>5.20.5.7, Intra segment ID syntax.</summary>
  private void _IntraSegmentId() {
    if (this._treeType == ChromaPart) {
      this._segmentId = this._segmentIds[this._miRow][this._miCol];
    } else if (this._segmentationEnabled) {
      this._ReadSegmentId();
    } else {
      this._segmentId = 0;
    }
    this._lossless = this._losslessArray[this._segmentId];
  }

  /// <summary>5.20.5.8, Read segment ID syntax.</summary>
  private void _ReadSegmentId() {
    var prevUL = 0;
    var prevU = 0;
    var prevL = 0;
    var pred = 0;
    if (this._availU && this._availL) {
      prevUL = this._segmentIds[this._miRow - 1][this._miCol - 1];
    } else {
      prevUL = -1;
    }
    if (this._availU) {
      prevU = this._segmentIds[this._miRow - 1][this._miCol];
    } else {
      prevU = -1;
    }
    if (this._availL) {
      prevL = this._segmentIds[this._miRow][this._miCol - 1];
    } else {
      prevL = -1;
    }
    if (prevU == -1) {
      pred = (prevL == -1) ? 0 : prevL;
    } else if (prevL == -1) {
      pred = prevU;
    } else {
      pred = (prevUL == prevU) ? prevU : prevL;
    }
    if (this._skipFlag && !(this._hasLosslessSegment != 0)) {
      this._segmentId = pred;
    } else {
      if (this._enableExtSeg) {
        this._segIdExtFlag = this._ReadSymbolFlag(Av2CdfLayout.SegIdExtFlag + this._CtxSegmentId(prevUL, prevU, prevL) * 3);
      } else {
        this._segIdExtFlag = false;
      }
      this._segmentId = !this._segIdExtFlag ? this._ReadSymbol(Av2CdfLayout.SegmentId + this._CtxSegmentId(prevUL, prevU, prevL) * 9, 8) : this._ReadSymbol(Av2CdfLayout.SegmentIdExt + this._CtxSegmentId(prevUL, prevU, prevL) * 9, 8);
      if (this._segIdExtFlag) {
        this._segmentId += 8;
      }
      this._segmentId = this._NegDeinterleave(this._segmentId, pred, this._lastActiveSegId + 1);
    }
  }

  /// <summary>5.20.5.8, Read segment ID syntax.</summary>
  private int _NegDeinterleave(int diff, int reference, int max) {
    if (!(reference != 0)) {
      return diff;
    }
    if (reference >= (max - 1)) {
      return max - diff - 1;
    }
    if (2 * reference < max) {
      if (diff <= 2 * reference) {
        if ((diff & 1) != 0) {
          return reference + ((diff + 1) >> 1);
        } else {
          return reference - (diff >> 1);
        }
      }
      return diff;
    } else {
      if (diff <= 2 * (max - reference - 1)) {
        if ((diff & 1) != 0) {
          return reference + ((diff + 1) >> 1);
        } else {
          return reference - (diff >> 1);
        }
      }
      return max - (diff + 1);
    }
  }

  /// <summary>5.20.5.9, Skip mode syntax.</summary>
  private void _ReadSkipMode() {
    if (this._SegFeatureActive(SegLvlSkip) || this._SegFeatureActive(SegLvlGlobalmv) || !this._skipModePresent || !this._IsCompRefAllowed() || this._regionType == IntraRegion) {
      this._skipMode = false;
    } else {
      this._skipMode = this._ReadSymbolFlag(Av2CdfLayout.SkipMode + this._CtxSkipMode() * 3);
    }
  }

  /// <summary>5.20.5.9, Skip mode syntax.</summary>
  private bool _IsCompRefAllowed() {
    var w = BlockWidth[this._miSize];
    var h = BlockHeight[this._miSize];
    return (Math.Min(w, h) >= 8) || this._IsThin4xnNx4Block();
  }

  /// <summary>5.20.5.10, Skip syntax.</summary>
  private void _ReadSkip() {
    if (this._segIdPreSkip != 0 && this._SegFeatureActive(SegLvlSkip)) {
      this._skipFlag = true;
    } else {
      this._skipFlag = this._ReadSymbolFlag(Av2CdfLayout.Skip + this._CtxSkipFlag() * 3);
    }
  }

  /// <summary>5.20.5.11, Quantizer index delta syntax.</summary>
  private void _ReadDeltaQindex() {
    if (!(this._miSize == this._sbSize && this._skipFlag) && this._readDeltas) {
      this._deltaQAbs = this._ReadSymbol(Av2CdfLayout.DeltaQ, 8);
      if (this._deltaQAbs == DeltaQSmall) {
        this._deltaQRemBits = this._ReadLiteral(3);
        ++this._deltaQRemBits;
        this._deltaQAbsBits = this._ReadLiteral(this._deltaQRemBits);
        this._deltaQAbs = this._deltaQAbsBits + (1 << this._deltaQRemBits) + DeltaQSmall - 2;
      }
      if (this._deltaQAbs != 0) {
        this._deltaQSignBit = this._ReadLiteral(1) != 0;
        var reducedDeltaQIndex = this._deltaQSignBit ? -this._deltaQAbs : this._deltaQAbs;
        this._currentQIndex = Clip3(1, this._maxQ, this._currentQIndex + (reducedDeltaQIndex << this._deltaQRes));
      }
    }
    if (this._deltaQPresent) {
      this._currentQIndex = Clip3(1, this._maxQ, this._currentQIndex);
    }
  }

  /// <summary>5.20.5.12, Segmentation feature active function.</summary>
  private bool _SegFeatureActiveIdx(int idx, int feature) {
    return this._segmentationEnabled && this._featureEnabled[idx][feature] != 0;
  }

  /// <summary>5.20.5.12, Segmentation feature active function.</summary>
  private bool _SegFeatureActive(int feature) {
    return this._SegFeatureActiveIdx(this._segmentId, feature);
  }

  /// <summary>5.20.6.1, TX size syntax.</summary>
  private int _ReadTxSize(bool allowSelect) {
    if (this._lossless != 0) {
      if (this._miSize == Block4x4 || (!this._isInter && !this._fscMode) || !allowSelect) {
        this._txSize = Tx4x4;
      } else {
        this._losslessTxSize = this._ReadSymbolFlag(Av2CdfLayout.LosslessTxSize + SizeGroup[this._miSize] * 6 + (this._isInter ? 1 : 0) * 3);
        if (this._losslessTxSize) {
          this._txSize = this._FindTxSize(Math.Min(32, BlockWidth[this._miSize]), Math.Min(32, BlockHeight[this._miSize]));
        } else {
          this._txSize = Tx4x4;
        }
      }
      return 0;
    }
    var maxRectTxSize = MaxTxSizeRect[this._miSize];
    this._txSize = maxRectTxSize;
    if (this._miSize > Block4x4 && allowSelect && this._txMode == TxModeSelect) {
      var widthChunks = BlockWidth[this._miSize] >> 6;
      var heightChunks = BlockHeight[this._miSize] >> 6;
      if (widthChunks > 1 || heightChunks > 1) {
        for (var chunkY = 0; chunkY < heightChunks; ++chunkY) {
          for (var chunkX = 0; chunkX < widthChunks; ++chunkX) {
            var miRowChunk = this._miRow + (chunkY << 4);
            var miColChunk = this._miCol + (chunkX << 4);
            this._SetTxSize(miRowChunk, miColChunk, 16, 16, 0, 0);
          }
        }
      } else {
        this._ReadTxPartition(this._miRow, this._miCol, maxRectTxSize);
      }
      return 1;
    }
    return 0;
  }

  /// <summary>5.20.6.2, Block TX size syntax.</summary>
  private void _ReadBlockTxSize() {
    var bw4 = Num4x4BlocksWide[this._miSize];
    var bh4 = Num4x4BlocksHigh[this._miSize];
    if (this._txMode == TxModeSelect && this._miSize > Block4x4 && this._isInter && !this._skipFlag && !(this._lossless != 0)) {
      var maxTxSz = MaxTxSizeRect[this._miSize];
      var txW4 = TxWidth[maxTxSz] / MiSize;
      var txH4 = TxHeight[maxTxSz] / MiSize;
      for (var row = this._miRow; row < this._miRow + bh4; row += txH4) {
        for (var col = this._miCol; col < this._miCol + bw4; col += txW4) {
          this._ReadTxPartition(row, col, maxTxSz);
        }
      }
    } else {
      if (this._ReadTxSize(!this._skipFlag || !this._isInter) == 0) {
        for (var row = this._miRow; row < this._miRow + bh4; ++row) {
          for (var col = this._miCol; col < this._miCol + bw4; ++col) {
            this._lumaTxSizes[row][col] = this._txSize;
            this._lumaTxMiddle[row][col] = 0;
            this._lumaTxScanOrder[row][col] = 0;
          }
        }
      }
    }
  }

  /// <summary>5.20.6.3, Read TX partition syntax.</summary>
  private void _ReadTxPartition(int row, int col, int txSz) {
    if (row >= this._miRows || col >= this._miCols) {
      return;
    }
    var horzTxSz = this._FindTxSize(TxWidth[txSz], TxHeight[txSz] >> 1);
    var vertTxSz = this._FindTxSize(TxWidth[txSz] >> 1, TxHeight[txSz]);
    var allowHorz = horzTxSz != TxInvalid;
    var allowVert = vertTxSz != TxInvalid;
    var txPartition = TxPartitionNone;
    if (BlockWidth[this._miSize] <= 64 && BlockHeight[this._miSize] <= 64) {
      this._txDoPartition = this._ReadSymbolFlag(Av2CdfLayout.TxDoPartition + (this._fscMode ? 1 : 0) * 54 + (this._isInter ? 1 : 0) * 27 + SizeToTxPartGroupLookup[this._miSize] * 3);
      if (this._txDoPartition) {
        if (allowHorz && allowVert) {
          this._txPartitionType = this._ReadSymbol(Av2CdfLayout.TxPartitionType + (this._fscMode ? 1 : 0) * 224 + (this._isInter ? 1 : 0) * 112 + SizeToTxTypeGroupVertAndHorz[this._miSize] * 8, 7);
          txPartition = this._txPartitionType + 1;
        } else if (SizeToTxTypeGroupVertOrHorz[this._miSize] > 0) {
          if (this._reducedTxPartSet) {
            this._tx2or3PartitionType = false;
          } else {
            this._tx2or3PartitionType = this._ReadSymbolFlag(Av2CdfLayout.Tx2or3PartitionType + (this._fscMode ? 1 : 0) * 12 + (this._isInter ? 1 : 0) * 6 + (SizeToTxTypeGroupVertOrHorz[this._miSize] - 1) * 3);
          }
          if (allowHorz) {
            txPartition = this._tx2or3PartitionType ? TxPartitionHorz4 : TxPartitionHorz;
          } else {
            txPartition = this._tx2or3PartitionType ? TxPartitionVert4 : TxPartitionVert;
          }
        } else {
          txPartition = allowHorz ? TxPartitionHorz : TxPartitionVert;
        }
      }
    }
    var w4 = TxWidth[txSz] / MiSize;
    var h4 = TxHeight[txSz] / MiSize;
    if (txPartition == TxPartitionNone) {
      this._txSize = this._SetTxSize(row, col, h4, w4, 0, 0);
    } else if (txPartition == TxPartitionHorz) {
      h4 = h4 >> 1;
      this._SetTxSize(row, col, h4, w4, 0, 0);
      row += h4;
      this._txSize = this._SetTxSize(row, col, h4, w4, 0, 0);
    } else if (txPartition == TxPartitionVert) {
      w4 = w4 >> 1;
      this._SetTxSize(row, col, h4, w4, 0, 0);
      col += w4;
      this._txSize = this._SetTxSize(row, col, h4, w4, 0, 0);
    } else if (txPartition == TxPartitionHorz4) {
      h4 = h4 >> 2;
      this._SetTxSize(row, col, h4, w4, 0, 0);
      row += h4;
      this._SetTxSize(row, col, h4, w4, 0, 0);
      row += h4;
      this._SetTxSize(row, col, h4, w4, 0, 0);
      row += h4;
      this._txSize = this._SetTxSize(row, col, h4, w4, 0, 0);
    } else if (txPartition == TxPartitionVert4) {
      w4 = w4 >> 2;
      this._SetTxSize(row, col, h4, w4, 0, 0);
      col += w4;
      this._SetTxSize(row, col, h4, w4, 0, 0);
      col += w4;
      this._SetTxSize(row, col, h4, w4, 0, 0);
      col += w4;
      this._txSize = this._SetTxSize(row, col, h4, w4, 0, 0);
    } else if (txPartition == TxPartitionHorz5) {
      h4 = h4 >> 2;
      w4 = w4 >> 1;
      this._SetTxSize(row, col, h4, w4, 0, 0);
      col += w4;
      this._SetTxSize(row, col, h4, w4, 1, 0);
      col -= w4;
      row += h4;
      h4 = h4 << 1;
      w4 = w4 << 1;
      this._SetTxSize(row, col, h4, w4, 1, 0);
      row += h4;
      h4 = h4 >> 1;
      w4 = w4 >> 1;
      this._SetTxSize(row, col, h4, w4, 1, 0);
      col += w4;
      this._txSize = this._SetTxSize(row, col, h4, w4, 1, 0);
    } else if (txPartition == TxPartitionVert5) {
      h4 = h4 >> 1;
      w4 = w4 >> 2;
      this._SetTxSize(row, col, h4, w4, 0, 1);
      row += h4;
      this._SetTxSize(row, col, h4, w4, 1, 1);
      col += w4;
      row -= h4;
      h4 = h4 << 1;
      w4 = w4 << 1;
      this._SetTxSize(row, col, h4, w4, 1, 1);
      col += w4;
      h4 = h4 >> 1;
      w4 = w4 >> 1;
      this._SetTxSize(row, col, h4, w4, 1, 1);
      row += h4;
      this._txSize = this._SetTxSize(row, col, h4, w4, 1, 1);
    } else {
      w4 = w4 >> 1;
      h4 = h4 >> 1;
      this._SetTxSize(row, col + w4, h4, w4, 0, 0);
      this._SetTxSize(row, col, h4, w4, 0, 0);
      this._SetTxSize(row + h4, col, h4, w4, 0, 0);
      this._txSize = this._SetTxSize(row + h4, col + w4, h4, w4, 0, 0);
    }
  }

  /// <summary>5.20.6.3, Read TX partition syntax.</summary>
  private int _FindTxSize(int w, int h) {
    for (var txSz = 0; txSz < TxSizesAll; ++txSz) {
      if (TxWidth[txSz] == w && TxHeight[txSz] == h) {
        return txSz;
      }
    }
    return TxInvalid;
  }

  /// <summary>5.20.6.3, Read TX partition syntax.</summary>
  private int _SetTxSize(int row, int col, int h4, int w4, int mid, int scanOrder) {
    var subTxSz = this._FindTxSize(w4 << 2, h4 << 2);
    for (var i = 0; i < h4; ++i) {
      for (var j = 0; j < w4; ++j) {
        this._lumaTxSizes[row + i][col + j] = subTxSz;
        this._lumaTxMiddle[row + i][col + j] = mid;
        this._lumaTxScanOrder[row + i][col + j] = scanOrder;
      }
    }
    return subTxSz;
  }

  /// <summary>5.20.7.1, Inter frame mode info syntax.</summary>
  private void _InterFrameModeInfo() {
    this._useIntrabc = false;
    this._skipFlag = false;
    this._InterSegmentId(1);
    this._ReadSkipMode();
    this._ReadIsInter();
    if (this._isInter) {
      this._ReadSkip();
    } else {
      this._skipFlag = false;
    }
    if (!(this._segIdPreSkip != 0)) {
      this._InterSegmentId(0);
    }
    this._lossless = this._losslessArray[this._segmentId];
    if (this._treeType != ChromaPart) {
      this._ReadGdf();
      this._ReadCdef();
      this._ReadCcso();
      this._ReadDeltaQindex();
    }
    this._readDeltas = false;
    if (this._useIntrabc) {
      this._ReadIntrabcInfo();
    } else if (this._isInter) {
      this._InterBlockModeInfo();
    } else {
      this._IntraBlockModeInfo();
    }
  }

  /// <summary>5.20.7.2, Inter segment ID syntax.</summary>
  private void _InterSegmentId(int preSkip) {
    if (this._treeType == ChromaPart) {
      this._segmentId = this._segmentIds[this._miRow][this._miCol];
    } else if (this._segmentationEnabled) {
      var predictedSegmentId = this._GetSegmentId();
      if (this._segmentationUpdateMap) {
        if (preSkip != 0 && !(this._segIdPreSkip != 0)) {
          this._segmentId = 0;
          return;
        }
        if (!(preSkip != 0)) {
          if (this._skipFlag) {
            this._segIdPredicted = false;
            for (var i = 0; i < Num4x4BlocksWide[this._miSize]; ++i) {
              this._aboveSegPredContext[this._miCol + i] = (this._segIdPredicted ? 1 : 0);
            }
            for (var i = 0; i < Num4x4BlocksHigh[this._miSize]; ++i) {
              this._leftSegPredContext[this._miRow + i] = (this._segIdPredicted ? 1 : 0);
            }
            this._ReadSegmentId();
            return;
          }
        }
        if (this._segmentationTemporalUpdate) {
          this._segIdPredicted = this._ReadSymbolFlag(Av2CdfLayout.SegmentIdPredicted + (this._leftSegPredContext[this._miRow] + this._aboveSegPredContext[this._miCol]) * 3);
          if (this._segIdPredicted) {
            this._segmentId = predictedSegmentId;
          } else {
            this._ReadSegmentId();
          }
          for (var i = 0; i < Num4x4BlocksWide[this._miSize]; ++i) {
            this._aboveSegPredContext[this._miCol + i] = (this._segIdPredicted ? 1 : 0);
          }
          for (var i = 0; i < Num4x4BlocksHigh[this._miSize]; ++i) {
            this._leftSegPredContext[this._miRow + i] = (this._segIdPredicted ? 1 : 0);
          }
        } else {
          this._ReadSegmentId();
        }
      } else {
        this._segmentId = predictedSegmentId;
      }
    } else {
      this._segmentId = 0;
    }
  }

  /// <summary>5.20.7.3, Is inter syntax.</summary>
  private void _ReadIsInter() {
    if (this._regionType == IntraRegion) {
      this._isInter = false;
    } else if (this._skipMode) {
      this._isInter = true;
    } else if (this._SegFeatureActive(SegLvlGlobalmv)) {
      this._isInter = true;
    } else if (this._treeType == SharedPart && this._miSize != this._chromaMiSize) {
      this._isInter = true;
    } else {
      this._isInter = this._ReadSymbolFlag(Av2CdfLayout.IsInter + this._CtxIsInter() * 3);
    }
    if (!this._isInter && this._allowIntrabc && BlockWidth[this._miSize] <= 64 && BlockHeight[this._miSize] <= 64 && this._miSize != Block64x64 && this._regionType == MixedRegion) {
      this._useIntrabc = this._ReadSymbolFlag(Av2CdfLayout.Intrabc + this._CtxUseIntrabc() * 3);
      if (this._useIntrabc) {
        this._isInter = true;
      }
    } else {
      this._useIntrabc = false;
    }
  }

  /// <summary>5.20.7.4, Get segment ID function.</summary>
  private int _GetSegmentId() {
    var bw4 = Num4x4BlocksWide[this._miSize];
    var bh4 = Num4x4BlocksHigh[this._miSize];
    var xMis = Math.Min(this._miCols - this._miCol, bw4);
    var yMis = Math.Min(this._miRows - this._miRow, bh4);
    var seg = MaxSegments - 1;
    for (var y = 0; y < yMis; ++y) {
      for (var x = 0; x < xMis; ++x) {
        seg = Math.Min(seg, this._prevSegmentIds[this._miRow + y][this._miCol + x]);
      }
    }
    return seg;
  }

  /// <summary>5.20.7.5, Intra block mode info syntax.</summary>
  private void _IntraBlockModeInfo() {
    this._refFrame[0] = IntraFrame;
    this._refFrame[1] = None;
    this._motionMode = Simple;
    this._fscMode = false;
    this._useMostProbablePrecision = false;
    this._mvPrecision = this._frameMvPrecision;
    this._cwpIdx = CwpEqual;
    this._paletteSizeY = 0;
    this._motionMode = Simple;
    if (this._treeType != ChromaPart) {
      this._ReadIntraYMode();
    } else {
      this._yMode = this._yModes[this._miRow][this._miCol];
      this._angleDeltaY = this._angleDeltaYs[this._miRow][this._miCol];
      this._paletteSizeY = this._paletteSizes[this._miRow][this._miCol];
    }
    if (this._hasChroma) {
      this._ReadIntraUvMode();
      if (this._uvMode == UvCflPred) {
        this._ReadCflAlphas();
      }
    }
    if (this._miSize >= Block8x8 && BlockWidth[this._miSize] <= 64 && BlockHeight[this._miSize] <= 64 && this._allowScreenContentTools != 0) {
      this._PaletteModeInfo();
    }
    if (this._treeType != ChromaPart) {
      this._DipModeInfo();
    }
  }

  /// <summary>5.20.7.6, Inter block mode info syntax.</summary>
  private void _InterBlockModeInfo() {
    var idx = 0;
    this._codedMrlIndex = 0;
    this._codedUseDip = false;
    this._fscMode = false;
    this._useDpcmY = false;
    this._useDpcmUv = false;
    this._paletteSizeY = 0;
    this._useMostProbablePrecision = false;
    this._mvPrecision = this._frameMvPrecision;
    this._intraJointMode = DcPred;
    this._useBawp = false;
    this._useAmvd = false;
    this._ReadRefFrames();
    var isCompound = this._IsInterRefFrame(this._refFrame[1]);
    this._deriveWrl = !this._skipMode && !isCompound && this._refFrame[0] != TipFrame && BlockWidth[this._miSize] >= 8 && BlockHeight[this._miSize] >= 8;
    this._FindModeCtx(isCompound);
    if (this._skipMode) {
      this._yMode = NearNearmv;
      this._useOptflow = false;
    } else if (this._SegFeatureActive(SegLvlSkip) || this._SegFeatureActive(SegLvlGlobalmv)) {
      this._yMode = Globalmv;
      this._useOptflow = false;
    } else if (isCompound) {
      if (this._refFrame[0] == this._refFrame[1]) {
        this._compoundModeSameRefs = this._ReadSymbol(Av2CdfLayout.CompoundModeSameRefs + this._newMvContext * 5, 4);
        if (this._compoundModeSameRefs < 2) {
          this._yMode = NearNearmv + this._compoundModeSameRefs;
        } else {
          this._yMode = NearNearmv + this._compoundModeSameRefs + 1;
        }
      } else {
        this._isJoint = this._ReadSymbolFlag(Av2CdfLayout.IsJoint + (this._CtxIsJoint() ? 1 : 0) * 3);
        if (this._isJoint) {
          this._yMode = JointNewmv;
        } else {
          this._compoundModeNonJoint = this._ReadSymbol(Av2CdfLayout.CompoundModeNonJoint + this._newMvContext * 6, 5);
          this._yMode = NearNearmv + this._compoundModeNonJoint;
        }
      }
      if (this._opflRefineType == RefineSwitchable && this._OpflAllowedForRefs(this._refFrame) && BlockWidth[this._miSize] >= 8 && BlockHeight[this._miSize] >= 8 && this._yMode != GlobalGlobalmv) {
        this._useOptflow = this._ReadSymbolFlag(Av2CdfLayout.UseOptflow + ((this._yMode != NearNearmv ? 1 : 0)) * 3);
      } else {
        this._useOptflow = false;
      }
      if (this._AllowAmvdMode(this._yMode)) {
        this._useAmvd = this._ReadSymbolFlag(Av2CdfLayout.UseAmvd + this._CtxUseAmvd() * 3);
      }
    } else {
      this._useOptflow = false;
      if (this._refFrame[0] == TipFrame) {
        this._tipPredMode = this._ReadSymbolFlag(Av2CdfLayout.TipPredMode);
        this._yMode = TipPredIndexToMode[(this._tipPredMode ? 1 : 0)];
        if (this._AllowAmvdMode(this._yMode)) {
          this._useAmvd = this._ReadSymbolFlag(Av2CdfLayout.UseAmvd + this._CtxUseAmvd() * 3);
        }
      } else {
        if (this._allowWarpmvMode && Math.Min(BlockWidth[this._miSize], BlockHeight[this._miSize]) >= 8) {
          this._isWarp = this._ReadSymbolFlag(Av2CdfLayout.IsWarp + this._warpMvCount * 3);
        } else {
          this._isWarp = false;
        }
        if (this._isWarp) {
          if (this._forceIntegerMv != 0) {
            this._warpMv = true;
          } else {
            this._warpMv = this._ReadSymbolFlag(Av2CdfLayout.WarpMv);
          }
          this._yMode = this._warpMv ? Warpmv : WarpNewmv;
        } else {
          this._singleMode = this._ReadSymbol(Av2CdfLayout.SingleMode + this._newMvContext * 4, 3);
          this._yMode = Nearmv + this._singleMode;
          if (this._AllowAmvdMode(this._yMode)) {
            this._useAmvd = this._ReadSymbolFlag(Av2CdfLayout.UseAmvd + this._CtxUseAmvd() * 3);
          }
          if (this._allowBawp && !this._IsScaled(this._refFrame[0], 1) && Math.Min(BlockWidth[this._miSize], BlockHeight[this._miSize]) >= 8 && this._frameType != SwitchFrame && this._yMode != Globalmv) {
            this._useBawp = this._ReadSymbolFlag(Av2CdfLayout.UseBawp);
            if (this._useBawp) {
              this._explicitBawp = this._ReadSymbolFlag(Av2CdfLayout.ExplicitBawp + ((this._yMode == Nearmv) ? 0 : (this._yMode == Newmv && this._useAmvd ? 1 : 2)) * 3);
              if (this._explicitBawp) {
                this._explicitBawpScale = this._ReadSymbolFlag(Av2CdfLayout.ExplicitBawpScale);
              }
            } else {
              this._explicitBawp = false;
            }
            if (this._useBawp && this._hasChroma) {
              this._useBawpChroma = this._ReadSymbolFlag(Av2CdfLayout.UseBawpChroma);
            }
          }
        }
      }
    }
    if (this._skipMode) {
      this._FindMvStack(isCompound);
    } else if (this._HasSecondDrl(this._yMode)) {
      var r0 = this._refFrame[0];
      var r1 = this._refFrame[1];
      this._refFrame[0] = r0;
      this._refFrame[1] = None;
      this._FindMvStack(false);
      for (var i = 0; i < MaxRefMvStackSize; ++i) {
        this._refStack0Mvs[i] = this._refStackMv[i][0];
      }
      this._refFrame[0] = r1;
      this._refFrame[1] = None;
      this._FindMvStack(false);
      for (var i = 0; i < MaxRefMvStackSize; ++i) {
        this._refStack1Mvs[i] = this._refStackMv[i][0];
      }
      this._refFrame[0] = r0;
      this._refFrame[1] = r1;
    } else {
      this._FindMvStack(isCompound);
    }
    this._motionMode = this._ReadMotionMode(isCompound);
    this._refWarpIdx = 0;
    if (this._yMode == Warpmv || this._motionMode == Deltawarp) {
      for (idx = 0; idx < MaxWarpRefCandidates - 1; ++idx) {
        this._warpIdx = this._ReadSymbolFlag(Av2CdfLayout.WarpIdx + idx * 3);
        if (!this._warpIdx) {
          this._refWarpIdx = idx;
          break;
        }
        this._refWarpIdx = idx + 1;
      }
    }
    if (this._yMode == Warpmv && this._refWarpIdx < 2) {
      this._warpmvWithMvd = this._ReadSymbolFlag(Av2CdfLayout.WarpWithMvd);
    } else {
      this._warpmvWithMvd = false;
    }
    if (this._IsJointMvdCodingMode(this._yMode)) {
      this._jmvdScaleMode = this._useAmvd ? this._ReadSymbol(Av2CdfLayout.JmvdAdaptiveScaleMode, 3) : this._ReadSymbol(Av2CdfLayout.JmvdScaleMode, 5);
    }
    this._refMvIdx = 0;
    if (this._HasNewmv(this._yMode) || this._HasNearmv(this._yMode)) {
      var m = this._maxDrlBitsMinus1 + 1;
      if (this._HasSecondDrl(this._yMode)) {
        this._refMvIdx0 = this._ReadDrlIdx(0, m);
        var start = (this._refFrame[0] == this._refFrame[1] && this._yMode == NearNearmv) ? this._refMvIdx0 + 1 : 0;
        this._refMvIdx1 = this._ReadDrlIdx(start, m);
      } else {
        this._refMvIdx = this._ReadDrlIdx(0, m);
      }
    }
    this._isAdaptiveMvd = this._enableAdaptiveMvd && this._useAmvd;
    if (this._isAdaptiveMvd) {
      this._mvPrecision = this._frameMvPrecision;
      this._useMostProbablePrecision = true;
    } else if (this._enableFlexMvres && this._usePerBlockMvPrecision && this._HasNewmv(this._yMode)) {
      this._useMostProbablePrecision = this._ReadSymbolFlag(Av2CdfLayout.UseMostProbablePrecision + this._CtxUseMostProbablePrecision() * 3);
      if (this._useMostProbablePrecision) {
        this._mvPrecision = this._frameMvPrecision;
      } else {
        this._pbMvPrecision = this._ReadSymbol(Av2CdfLayout.PbMvPrecision + this._CtxPbMvPrecision() * 12 + (this._frameMvPrecision - MvPrecisionHalfPel) * 4, 3);
        var adjustedPrecision = Math.Max(MvPrecisionOnePel, this._frameMvPrecision - 2) - this._pbMvPrecision;
        if (adjustedPrecision <= MvPrecisionTwoPel) {
          this._mvPrecision = adjustedPrecision - 1;
        } else {
          this._mvPrecision = adjustedPrecision;
        }
      }
    } else {
      this._mvPrecision = this._frameMvPrecision;
      this._useMostProbablePrecision = true;
    }
    this._AssignMv(isCompound);
    if (this._motionMode == Deltawarp) {
      this._ReadWarpDelta();
    }
    if (this._yMode == Warpmv) {
      this._ReadInterintraMode(1);
    }
    this._ReadRefinemv(isCompound);
    this._ReadCompoundType(isCompound);
    this._cwpIdx = CwpEqual;
    if (this._enableCwp) {
      if (isCompound && this._skipMode) {
        this._cwpIdx = this._refStackCwp[this._refMvIdx];
      } else if (isCompound && !this._useRefinemv && this._compoundType == CompoundAverage && this._motionMode == Simple && !this._useOptflow) {
        if (this._yMode == NearNearmv || (this._IsJointMvdCodingMode(this._yMode) && this._jmvdScaleMode == 0)) {
          for (idx = 0; idx < MaxCwpNum - 1; ++idx) {
            this._codedCwpIdx = this._ReadSymbolFlag(Av2CdfLayout.CwpIdx + idx * 3);
            if (!this._codedCwpIdx) {
              break;
            }
          }
          this._cwpIdx = CwpWeightingFactor[(this._IsSameSide() ? 1 : 0)][idx];
        }
      }
    }
    if (isCompound && this._opflRefineType == RefineAll && this._compoundType == CompoundAverage && this._yMode != GlobalGlobalmv && !this._skipMode && this._cwpIdx == CwpEqual && this._OpflAllowedForRefs(this._refFrame) && BlockWidth[this._miSize] >= 8 && BlockHeight[this._miSize] >= 8) {
      this._useOptflow = true;
    }
    if (this._skipMode || this._useOptflow || this._useRefinemv || this._decidedAgainstRefinemv != 0 || this._refFrame[0] == TipFrame) {
      this._interpFilter = EighttapSharp;
    } else if (this._interpolationFilter == Switchable) {
      if (this._NeedsInterpFilter() != 0) {
        this._interpFilter = this._ReadSymbol(Av2CdfLayout.InterpFilter + this._CtxInterpFilter() * 4, 3);
      } else {
        this._interpFilter = Eighttap;
      }
    } else {
      this._interpFilter = this._interpolationFilter;
    }
  }

  /// <summary>5.20.7.6, Inter block mode info syntax.</summary>
  private bool _HasNearmv(int mode) {
    return (mode == Nearmv || mode == NearNearmv || mode == NearNewmv || mode == NewNearmv);
  }

  /// <summary>5.20.7.6, Inter block mode info syntax.</summary>
  private bool _HasNewmv(int mode) {
    return (mode == Newmv || mode == NewNewmv || mode == NearNewmv || mode == NewNearmv || mode == WarpNewmv || mode == JointNewmv);
  }

  /// <summary>5.20.7.6, Inter block mode info syntax.</summary>
  private int _NeedsInterpFilter() {
    var large = (Math.Min(BlockWidth[this._miSize], BlockHeight[this._miSize]) >= 8);
    if (this._motionMode >= Localwarp) {
      return 0;
    } else if (large && this._yMode == Globalmv) {
      return 0;
    } else if (large && this._yMode == GlobalGlobalmv) {
      return 0;
    } else {
      return 1;
    }
  }

  /// <summary>5.20.7.6, Inter block mode info syntax.</summary>
  private bool _IsInterRefFrame(int reference) {
    return reference != IntraFrame && reference != None;
  }

  /// <summary>5.20.7.6, Inter block mode info syntax.</summary>
  private bool _IsJointMvdCodingMode(int mode) {
    return mode == JointNewmv;
  }

  /// <summary>5.20.7.6, Inter block mode info syntax.</summary>
  private bool _HasSecondDrl(int mode) {
    return (mode == NearNearmv || mode == NearNewmv) && !this._skipMode && !this._useOptflow;
  }

  /// <summary>5.20.7.6, Inter block mode info syntax.</summary>
  private bool _OpflAllowedForRefs(Span<int> refFrames) {
    if (this._frameType == SwitchFrame || this._IsScaled(refFrames[0], 1) || this._IsScaled(refFrames[1], 1)) {
      return false;
    }
    var d0 = this._GetRelativeDist(this._orderHint, this._orderHints[refFrames[0]]);
    var d1 = this._GetRelativeDist(this._orderHint, this._orderHints[refFrames[1]]);
    return (d0 <= 0) ^ (d1 <= 0);
  }

  /// <summary>5.20.7.6, Inter block mode info syntax.</summary>
  private bool _AllowAmvdMode(int mode) {
    return this._enableAdaptiveMvd && (mode == Newmv || mode == NewNewmv || mode == NearNewmv || mode == NewNearmv || mode == JointNewmv);
  }

  /// <summary>5.20.7.7, Read warp delta syntax.</summary>
  private void _ReadWarpDelta() {
    for (var i = 0; i < 6; ++i) {
      this._readWarpDeltaParameters[i] = this._warpParamStack[this._refWarpIdx][i];
    }
    var useSixParam = this._enableSixParamWarpDelta && this._refWarpIdx == 1;
    if (this._yMode == WarpNewmv && (useSixParam || this._refWarpIdx == 0)) {
      this._warpDeltaPrecision = this._ReadSymbolFlag(Av2CdfLayout.WarpDeltaPrecision + this._miSize * 3);
      this._readWarpDeltaParameters[0] = 0;
      this._readWarpDeltaParameters[1] = 0;
      this._readWarpDeltaParameters[2] += this._ReadWarpDeltaParam(2, this._warpDeltaPrecision);
      this._readWarpDeltaParameters[3] += this._ReadWarpDeltaParam(3, this._warpDeltaPrecision);
      if (useSixParam) {
        this._readWarpDeltaParameters[4] += this._ReadWarpDeltaParam(4, this._warpDeltaPrecision);
        this._readWarpDeltaParameters[5] += this._ReadWarpDeltaParam(5, this._warpDeltaPrecision);
      } else {
        this._readWarpDeltaParameters[4] = -this._readWarpDeltaParameters[3];
        this._readWarpDeltaParameters[5] = this._readWarpDeltaParameters[2];
      }
    }
    Copy(this._ReduceWarpModel(this._readWarpDeltaParameters), this._localWarpParams[0]);
    var result1 = this._GetWarpTranslation(this._localWarpParams[0], 0);
    this._localWarpParams[0][0] = (int)result1.Item1;
    this._localWarpParams[0][1] = (int)result1.Item2;
  }

  /// <summary>5.20.7.7, Read warp delta syntax.</summary>
  private int _ReadWarpDeltaParam(int idx, bool highPrec) {
    this._warpDeltaParamLow = this._ReadSymbol(Av2CdfLayout.WarpDeltaParamLow + ((idx == 3 || idx == 4 ? 1 : 0)) * 9, 8);
    var v = this._warpDeltaParamLow;
    if (highPrec && v == WarpDeltaNumSymbolsLow - 1) {
      this._warpDeltaParamHigh = this._ReadSymbol(Av2CdfLayout.WarpDeltaParamHigh + ((idx == 3 || idx == 4 ? 1 : 0)) * 9, 8);
      v += this._warpDeltaParamHigh;
    }
    if (v != 0) {
      this._warpDeltaParamSign = this._ReadSymbolFlag(Av2CdfLayout.WarpDeltaParamSign);
      if (this._warpDeltaParamSign) {
        v = -v;
      }
    }
    return v << (WarpDeltaStepBits + 1 - (highPrec ? 1 : 0));
  }

  /// <summary>5.20.7.8, Read drl idx syntax.</summary>
  private int _ReadDrlIdx(int start, int m) {
    for (var idx = start; idx < m; ++idx) {
      this._drlMode = this._refFrame[0] == TipFrame ? this._ReadSymbolFlag(Av2CdfLayout.TipDrlMode + Math.Min(idx, 2) * 3) : this._skipMode ? this._ReadSymbolFlag(Av2CdfLayout.SkipDrlMode + Math.Min(idx, 2) * 3) : this._ReadSymbolFlag(Av2CdfLayout.DrlMode + Math.Min(idx, 2) * 15 + this._newMvContext * 3);
      if (!this._drlMode) {
        return idx;
      }
    }
    return m;
  }

  /// <summary>5.20.7.9, DIP mode info syntax.</summary>
  private void _DipModeInfo() {
    this._codedUseDip = false;
    if (this._enableDip && this._yMode == DcPred && this._paletteSizeY == 0 && BlockWidth[this._miSize] > 4 && BlockHeight[this._miSize] > 4 && BlockWidth[this._miSize] * BlockHeight[this._miSize] >= 128) {
      this._codedUseDip = this._ReadSymbolFlag(Av2CdfLayout.UseDip + this._CtxUseDip() * 3);
      if (this._codedUseDip) {
        this._dipTranspose = this._ReadLiteral(1) != 0;
        this._dipMode = this._ReadSymbol(Av2CdfLayout.DipMode, 6);
      }
    }
  }

  /// <summary>5.20.7.10, Ref frames syntax.</summary>
  private void _ReadRefFrames() {
    if (this._skipMode) {
      (this._refFrame[0], this._refFrame[1]) = this._SkipModeFrames();
      return;
    }
    var bw4 = Num4x4BlocksWide[this._miSize];
    var bh4 = Num4x4BlocksHigh[this._miSize];
    if (this._tipFrameMode != TipFrameDisabled && !this._skipMode && Math.Min(bw4, bh4) >= 2 && this._miSize == this._chromaMiSize) {
      this._tipMode = this._ReadSymbolFlag(Av2CdfLayout.TipMode + this._CtxTipMode() * 3);
      if (this._tipMode) {
        this._refFrame[0] = TipFrame;
        this._refFrame[1] = None;
        return;
      }
    }
    if (this._SegFeatureActive(SegLvlSkip) || this._SegFeatureActive(SegLvlGlobalmv)) {
      this._refFrame[0] = this._skipSegFrame;
      this._refFrame[1] = None;
    } else {
      if (this._referenceSelect && this._IsCompRefAllowed()) {
        this._compMode = (this._ReadSymbolFlag(Av2CdfLayout.CompMode + this._CtxCompMode() * 3) ? 1 : 0);
      } else {
        this._compMode = SingleReference;
      }
      if (this._compMode == CompoundReference) {
        this._ReadCompoundRef();
      } else {
        this._refFrame[0] = this._ReadSingleRef();
        this._refFrame[1] = None;
      }
    }
  }

  /// <summary>5.20.7.10, Ref frames syntax.</summary>
  private (int, int) _SkipModeFrames() {
    for (var n = 0; n < this._nNumBuf; ++n) {
      if (this._nRefFrame[n][0] == TipFrame) {
        return (Math.Min(this._closestPast, this._closestFuture), Math.Max(this._closestPast, this._closestFuture));
      }
      if (this._IsInterRefFrame(this._nRefFrame[n][0]) && this._IsInterRefFrame(this._nRefFrame[n][1])) {
        return (this._nRefFrame[n][0], this._nRefFrame[n][1]);
      }
      if (this._IsInterRefFrame(this._nRefFrame[n][0])) {
        break;
      }
    }
    return (this._skipModeFrame[0], this._skipModeFrame[1]);
  }

  /// <summary>5.20.7.11, Read compound ref syntax.</summary>
  private void _ReadCompoundRef() {
    this._refFrame[0] = this._numTotalRefs - 1;
    this._refFrame[1] = this._numTotalRefs - 1;
    var nFound = 0;
    for (var reference = 0; reference < this._numTotalRefs - 1 && nFound < 2; ++reference) {
      if (nFound == 0 && reference == 2) {
        this._compRef = true;
      } else if (nFound == 0 && reference + 1 >= this._numSameRefCompound && reference + 1 == this._numTotalRefs - 1) {
        this._compRef = true;
      } else {
        this._compRef = nFound == 0 ? this._ReadSymbolFlag(Av2CdfLayout.CompRef0 + this._CtxCompRef(reference) * 18 + reference * 3) : this._ReadSymbolFlag(Av2CdfLayout.CompRef1 + this._CtxCompRef(reference) * 36 + (((this._frameDistance[this._refFrame[0]] >= 0) ^ (this._frameDistance[reference] >= 0) ? 1 : 0)) * 18 + reference * 3);
      }
      if (this._compRef) {
        this._refFrame[nFound] = reference;
        ++nFound;
        if (reference < this._numSameRefCompound) {
          --reference;
        }
      }
    }
  }

  /// <summary>5.20.7.12, Read single ref syntax.</summary>
  private int _ReadSingleRef() {
    for (var reference = 0; reference < this._numTotalRefs - 1; ++reference) {
      this._singleRef = this._ReadSymbolFlag(Av2CdfLayout.SingleRef + this._CtxCompRef(reference) * 18 + reference * 3);
      if (this._singleRef) {
        return reference;
      }
    }
    return this._numTotalRefs - 1;
  }

  /// <summary>5.20.7.13, Assign MV syntax.</summary>
  private void _AssignMv(bool isCompound) {
    var compMode = 0;
    var lastRef = 0;
    var lastComp = 0;
    this._assignMvMvdRead[0] = 0;
    this._assignMvMvdRead[1] = 0;
    var baseList = 0;
    var firstDist = 0;
    var secondDist = 0;
    if (this._IsJointMvdCodingMode(this._yMode)) {
      firstDist = Math.Abs(this._GetRelativeDist(this._orderHints[this._refFrame[0]], this._orderHint));
      secondDist = Math.Abs(this._GetRelativeDist(this._orderHints[this._refFrame[1]], this._orderHint));
      var restrict0 = this._orderHints[this._refFrame[0]] == RestrictedOh;
      var restrict1 = this._orderHints[this._refFrame[1]] == RestrictedOh;
      if (firstDist < secondDist || (!restrict0 && restrict1)) {
        baseList = 1;
        (firstDist, secondDist) = (secondDist, firstDist);
      }
      if (!this._IsSameSide()) {
        secondDist = -secondDist;
      }
    }
    for (var i = 0; i < 1 + (isCompound ? 1 : 0); ++i) {
      if (this._useIntrabc) {
        compMode = this._intrabcMode ? Nearmv : Newmv;
      } else {
        compMode = this._GetMode(i, baseList);
      }
      if (this._useIntrabc) {
        this._predMvs[0] = this._refStackMv[this._refMvIdx][0];
      } else if (compMode == Globalmv) {
        this._predMvs[i] = this._globalMvs[i];
      } else if (compMode == Warpmv) {
        this._predMvs[0] = this._GetWarpMotionVector(this._warpParamStack[this._refWarpIdx], this._warpmvWithMvd ? this._frameMvPrecision : MvPrecisionEighthPel);
      } else if (this._HasSecondDrl(this._yMode)) {
        if (i == 0) {
          this._predMvs[i] = this._refStack0Mvs[this._refMvIdx0];
        } else {
          this._predMvs[i] = this._refStack1Mvs[this._refMvIdx1];
        }
      } else {
        this._predMvs[i] = this._refStackMv[this._refMvIdx][i];
      }
      if (compMode == Newmv || this._warpmvWithMvd || compMode == WarpNewmv) {
        if (!this._warpmvWithMvd && this._mvPrecision < MvPrecisionHalfPel && !this._isAdaptiveMvd) {
          this._LowerMvPrecision(this._mvPrecision, ref this._predMvs[i]);
        }
        this._assignMvDiffMvs[i] = this._ReadMv();
        this._assignMvMvdRead[i] = 1;
      } else {
        for (var comp = 0; comp < 2; ++comp) {
          this._assignMvDiffMvs[i][comp] = 0;
        }
      }
    }
    var shift = MvPrecisionEighthPel - this._mvPrecision;
    var lastSign = 0;
    var numNonzero = 0;
    for (var i = 0; i < 1 + (isCompound ? 1 : 0); ++i) {
      if (this._assignMvMvdRead[i] != 0) {
        for (var comp = 0; comp < 2; ++comp) {
          if (this._assignMvDiffMvs[i][comp] != 0) {
            lastRef = i;
            lastComp = comp;
            lastSign += this._assignMvDiffMvs[i][comp] >> shift;
            ++numNonzero;
          }
        }
      }
    }
    var thresh = this._yMode == NewNewmv ? 4 : 1;
    var allowed = this._IsMvdSignDeriveAllowed(isCompound) && numNonzero >= thresh;
    for (var i = 0; i < 1 + (isCompound ? 1 : 0); ++i) {
      if (this._assignMvMvdRead[i] != 0) {
        for (var comp = 0; comp < 2; ++comp) {
          if (this._assignMvDiffMvs[i][comp] != 0) {
            if (allowed && i == lastRef && comp == lastComp) {
              this._mvSign = lastSign & 1;
            } else {
              this._mvSign = this._ReadLiteral(1);
            }
            this._assignMvDiffMvs[i][comp] = this._mvSign != 0 ? -this._assignMvDiffMvs[i][comp] : this._assignMvDiffMvs[i][comp];
          }
        }
      }
    }
    if (this._IsJointMvdCodingMode(this._yMode)) {
      var projMv = this._GetMvProjection(this._assignMvDiffMvs[baseList], secondDist, firstDist);
      if (this._useAmvd) {
        for (var comp = 0; comp < 2; ++comp) {
          if (this._jmvdScaleMode == 1) {
            projMv[comp] = projMv[comp] * 2;
          } else if (this._jmvdScaleMode == 2) {
            projMv[comp] = projMv[comp] / 2;
          }
        }
      } else if (this._jmvdScaleMode > 0) {
        var comp = (this._jmvdScaleMode - 1) & 1;
        if (this._jmvdScaleMode <= 2) {
          projMv[comp] = projMv[comp] * 2;
        } else {
          projMv[comp] = projMv[comp] / 2;
        }
      }
      for (var comp = 0; comp < 2; ++comp) {
        this._blockMvs[baseList][comp] = this._MvClampToInteger(this._predMvs[baseList][comp] + this._assignMvDiffMvs[baseList][comp]);
        this._blockMvs[1 - baseList][comp] = this._MvClampToInteger(this._predMvs[1 - baseList][comp] + projMv[comp]);
      }
    } else {
      for (var i = 0; i < 1 + (isCompound ? 1 : 0); ++i) {
        for (var comp = 0; comp < 2; ++comp) {
          this._blockMvs[i][comp] = this._MvClampToInteger(this._predMvs[i][comp] + this._assignMvDiffMvs[i][comp]);
        }
      }
    }
  }

  /// <summary>5.20.7.13, Assign MV syntax.</summary>
  private bool _IsSameSide() {
    return (this._frameDistance[this._refFrame[0]] < 0 && this._frameDistance[this._refFrame[1]] < 0) || (this._frameDistance[this._refFrame[0]] > 0 && this._frameDistance[this._refFrame[1]] > 0);
  }

  /// <summary>5.20.7.13, Assign MV syntax.</summary>
  private bool _IsMvdSignDeriveAllowed(bool isCompound) {
    if (this._useIntrabc || !this._enableMvdSignDerive || this._motionMode != Simple || this._isAdaptiveMvd || this._skipMode || this._allowScreenContentTools != 0 || this._frameMvPrecision > MvPrecisionQuarterPel || this._mvPrecision >= MvPrecisionQuarterPel || this._HasNearmv(this._yMode)) {
      return false;
    }
    if (isCompound) {
      return this._refMvIdx == 0;
    } else {
      return true;
    }
  }

  /// <summary>5.20.7.13, Assign MV syntax.</summary>
  private void _LowerMvPrecision(int precision, ref Av2Mv candMv) {
    var bits = MvPrecisionEighthPel - precision;
    var radix = 1 << bits;
    for (var i = 0; i < 2; ++i) {
      var a = Math.Abs(candMv[i]);
      var aInt = Round2(a - 1, bits);
      if (candMv[i] >= 0) {
        candMv[i] = aInt << bits;
      } else {
        candMv[i] = (-aInt) << bits;
      }
      if ((aInt << bits) != a) {
        candMv[i] = Clip3(MvLow + radix, MvUpp - radix, candMv[i]);
      }
    }
  }

  /// <summary>5.20.7.13, Assign MV syntax.</summary>
  private int _MvClampToInteger(int v) {
    if (v < MvLow + 1) {
      return MvLow + 8;
    } else if (v > MvUpp - 1) {
      return MvUpp - 8;
    } else {
      return v;
    }
  }

  /// <summary>5.20.7.14, Read motion mode syntax.</summary>
  private int _ReadMotionMode(bool isCompound) {
    this._MotionModeAllowed(isCompound);
    this._interIntra = false;
    var localAllowed = this._allowedMotionModes[Localwarp] != 0 && this._frameEnabledMotionModes[Localwarp] != 0;
    if (this._yMode == Warpmv) {
      return Deltawarp;
    }
    if (this._yMode == WarpNewmv) {
      var extendAllowed = this._allowedMotionModes[Extendwarp] != 0 && this._frameEnabledMotionModes[Extendwarp] != 0;
      if (extendAllowed) {
        this._useExtendWarp = this._ReadSymbolFlag(Av2CdfLayout.UseExtendWarp + this._CtxUseExtendWarp() * 3);
        if (this._useExtendWarp) {
          return Extendwarp;
        }
      }
      if (localAllowed) {
        this._useLocalWarp = this._ReadSymbolFlag(Av2CdfLayout.UseLocalWarp + this._CtxUseLocalWarp() * 3);
        if (this._useLocalWarp) {
          return Localwarp;
        }
      }
      return Deltawarp;
    }
    if (this._allowedMotionModes[Interintra] != 0 && this._frameEnabledMotionModes[Interintra] != 0) {
      this._ReadInterintraMode(0);
      if (this._interIntra) {
        return Interintra;
      }
    }
    if (localAllowed) {
      this._useLocalWarp = this._ReadSymbolFlag(Av2CdfLayout.UseLocalWarp + this._CtxUseLocalWarp() * 3);
      if (this._useLocalWarp) {
        return Localwarp;
      }
    }
    return Simple;
  }

  /// <summary>5.20.7.14, Read motion mode syntax.</summary>
  private void _MotionModeAllowed(bool isCompound) {
    for (var i = 0; i < MotionModes; ++i) {
      this._allowedMotionModes[i] = 0;
    }
    if (this._yMode == Warpmv) {
      this._allowedMotionModes[Deltawarp] = 1;
      return;
    }
    if (this._yMode == WarpNewmv) {
      this._allowedMotionModes[Localwarp] = this._warpSampleFound[0];
      this._allowedMotionModes[Extendwarp] = this._warpSampleFound[0];
      this._allowedMotionModes[Deltawarp] = 1;
      return;
    }
    if (this._skipMode || this._refFrame[0] == IntraFrame || this._useBawp || this._refFrame[0] == TipFrame || this._SegFeatureActive(SegLvlSkip) || this._SegFeatureActive(SegLvlGlobalmv) || (isCompound && this._IsThin4xnNx4Block())) {
      return;
    }
    this._allowedMotionModes[Interintra] = ((!isCompound && this._miSize >= Block8x8 && BlockWidth[this._miSize] <= 64 && BlockHeight[this._miSize] <= 64 ? 1 : 0));
    if (this._refFrame[0] == this._refFrame[1]) {
      return;
    }
    if (!(this._forceIntegerMv != 0) && (this._yMode == Globalmv || this._yMode == GlobalGlobalmv) && this._gmType[this._refFrame[0]] > Identity) {
      return;
    }
    if (Math.Min(BlockWidth[this._miSize], BlockHeight[this._miSize]) < 8) {
      return;
    }
    this._allowedMotionModes[Localwarp] = (!(this._forceIntegerMv != 0) && this._yMode == NewNewmv && !this._useOptflow && this._opflRefineType != RefineAll && this._warpSampleFound[0] != 0 && this._warpSampleFound[1] != 0 ? 1 : 0);
  }

  /// <summary>5.20.7.14, Read motion mode syntax.</summary>
  private bool _IsScaled(int refFrame, int checkRestricted) {
    if (checkRestricted != 0 && this._orderHints[refFrame] == RestrictedOh) {
      return true;
    }
    var refIdx = this._refFrameIdx[refFrame];
    var xScale = ((this._refFrameWidth[refIdx] << RefScaleShift) + (this._frameWidth / 2)) / this._frameWidth;
    var yScale = ((this._refFrameHeight[refIdx] << RefScaleShift) + (this._frameHeight / 2)) / this._frameHeight;
    var noScale = 1 << RefScaleShift;
    return xScale != noScale || yScale != noScale;
  }

  /// <summary>5.20.7.14, Read motion mode syntax.</summary>
  private bool _IsThin4xnNx4Block() {
    var w = BlockWidth[this._miSize];
    var h = BlockHeight[this._miSize];
    return (w == 4 && h >= 16) || (h == 4 && w >= 16);
  }

  /// <summary>5.20.7.15, Read inter intra syntax.</summary>
  private void _ReadInterintraMode(int isWarp) {
    if (isWarp != 0) {
      if (BlockWidth[this._miSize] <= 64 && BlockHeight[this._miSize] <= 64) {
        this._warpInterIntra = this._ReadSymbolFlag(Av2CdfLayout.WarpInterIntra + SizeGroup[this._miSize] * 3);
        this._interIntra = this._warpInterIntra;
      } else {
        this._interIntra = false;
      }
    } else {
      this._interIntra = this._ReadSymbolFlag(Av2CdfLayout.InterIntra + SizeGroup[this._miSize] * 3);
    }
    if (this._interIntra) {
      this._interintraMode = this._ReadSymbol(Av2CdfLayout.InterIntraMode + SizeGroup[this._miSize] * 5, 4);
      this._refFrame[1] = IntraFrame;
      this._angleDeltaY = 0;
      this._angleDeltaUV = 0;
      this._uvMode = DcPred;
      if (WedgeBits[this._miSize] == 0) {
        this._wedgeInterintra = false;
      } else {
        this._wedgeInterintra = this._ReadSymbolFlag(Av2CdfLayout.WedgeInterIntra);
      }
      if (this._wedgeInterintra) {
        this._ReadWedgeMode();
        this._wedgeSign = false;
      }
    }
  }

  /// <summary>5.20.7.16, Read compound type syntax.</summary>
  private void _ReadCompoundType(bool isCompound) {
    this._compGroupIdx = false;
    if (this._skipMode || this._useOptflow || (this._yMode == JointNewmv && this._useAmvd) || (this._useRefinemv && this._IsSwitchableRefinemv() != 0)) {
      this._compoundType = CompoundAverage;
      return;
    }
    if (isCompound) {
      var n = WedgeBits[this._miSize];
      if (this._enableMaskedCompound && !this._IsThin4xnNx4Block()) {
        this._compGroupIdx = this._ReadSymbolFlag(Av2CdfLayout.CompGroupIdx + this._CtxCompGroupIdx() * 3);
        if (this._compGroupIdx && this._useRefinemv) {
          this._decidedAgainstRefinemv = 1;
          this._useRefinemv = false;
        }
      }
      if (!this._compGroupIdx) {
        this._compoundType = CompoundAverage;
      } else {
        if (n == 0) {
          this._compoundType = CompoundDiffwtd;
        } else {
          this._compoundType = (this._ReadSymbolFlag(Av2CdfLayout.CompoundType) ? 1 : 0);
        }
      }
      if (this._compoundType == CompoundWedge) {
        this._ReadWedgeMode();
        this._wedgeSign = this._ReadLiteral(1) != 0;
      } else if (this._compoundType == CompoundDiffwtd) {
        this._maskType = this._ReadLiteral(1) != 0;
      }
    } else {
      if (this._interIntra) {
        this._compoundType = this._wedgeInterintra ? CompoundWedge : CompoundIntra;
      } else {
        this._compoundType = CompoundAverage;
      }
    }
  }

  /// <summary>5.20.7.17, Read refine mv syntax.</summary>
  private void _ReadRefinemv(bool isCompound) {
    this._useRefinemv = false;
    this._decidedAgainstRefinemv = 0;
    if (this._enableRefinemv && isCompound && (BlockWidth[this._miSize] >= 16 || BlockHeight[this._miSize] >= 16) && (BlockWidth[this._miSize] >= 8 && BlockHeight[this._miSize] >= 8) && this._IsRefinemvAllowedMode() != 0 && this._IsRefinemvAllowedReference(this._refFrame)) {
      if (this._IsSwitchableRefinemv() != 0) {
        this._useRefinemv = this._ReadSymbolFlag(Av2CdfLayout.UseRefinemv + this._CtxUseRefinemv() * 3);
      } else {
        this._useRefinemv = true;
      }
    }
  }

  /// <summary>5.20.7.17, Read refine mv syntax.</summary>
  private int _IsRefinemvAllowedMode() {
    if (this._skipMode || this._yMode == GlobalGlobalmv || this._motionMode != Simple) {
      return 0;
    }
    if (this._opflRefineType == RefineSwitchable && this._HasNewmv(this._yMode) && !this._useOptflow) {
      return 0;
    }
    return 1;
  }

  /// <summary>5.20.7.17, Read refine mv syntax.</summary>
  private int _IsSwitchableRefinemv() {
    if (this._yMode == NearNearmv || (this._yMode == JointNewmv && this._useOptflow && this._opflRefineType == RefineSwitchable)) {
      return 0;
    }
    return 1;
  }

  /// <summary>5.20.7.17, Read refine mv syntax.</summary>
  private bool _IsRefinemvAllowedReference(Span<int> refFrames) {
    if (this._frameType == SwitchFrame || this._IsScaled(refFrames[0], 1) || this._IsScaled(refFrames[1], 1)) {
      return false;
    }
    var d0 = this._GetRelativeDist(this._orderHint, this._orderHints[refFrames[0]]);
    var d1 = this._GetRelativeDist(this._orderHint, this._orderHints[refFrames[1]]);
    return d0 != 0 && d0 == -d1;
  }

  /// <summary>5.20.7.18, Read wedge mode syntax.</summary>
  private void _ReadWedgeMode() {
    var wedgeDist = 0;
    this._wedgeQuad = this._ReadSymbol(Av2CdfLayout.WedgeQuad, 4);
    this._wedgeAngle = this._ReadSymbol(Av2CdfLayout.WedgeAngle + this._wedgeQuad * 6, 5);
    var wedgeAngle = this._wedgeQuad * 5 + this._wedgeAngle;
    if ((wedgeAngle >= HWedgeAngles) || (wedgeAngle == Wedge90) || (wedgeAngle == Wedge0)) {
      this._wedgeDist2 = this._ReadSymbol(Av2CdfLayout.WedgeDist2, 3);
      wedgeDist = this._wedgeDist2 + 1;
    } else {
      this._wedgeDist1 = this._ReadSymbol(Av2CdfLayout.WedgeDist1, 4);
      wedgeDist = this._wedgeDist1;
    }
    this._wedgeIndex = WedgeAngleDist2Index[wedgeAngle][wedgeDist];
  }

  /// <summary>5.20.7.19, Get mode function.</summary>
  private int _GetMode(int refList, int baseList) {
    var compMode = 0;
    if (this._yMode == JointNewmv) {
      if (refList == baseList) {
        compMode = Newmv;
      } else {
        compMode = Nearmv;
      }
    } else if (refList == 0) {
      if (this._yMode == NewNewmv || this._yMode == NewNearmv) {
        compMode = Newmv;
      } else if (this._yMode < NearNearmv) {
        compMode = this._yMode;
      } else if (this._yMode == NearNearmv || this._yMode == NearNewmv) {
        compMode = Nearmv;
      } else {
        compMode = Globalmv;
      }
    } else {
      if (this._yMode == NewNewmv || this._yMode == NearNewmv) {
        compMode = Newmv;
      } else if (this._yMode == NearNearmv || this._yMode == NewNearmv) {
        compMode = Nearmv;
      } else {
        compMode = Globalmv;
      }
    }
    return compMode;
  }

  /// <summary>5.20.7.20, MV syntax.</summary>
  private Av2Mv _ReadMv() {
    var diffMv = default(Av2Mv);
    diffMv[0] = 0;
    diffMv[1] = 0;
    if (this._useIntrabc) {
      this._mvCtx = MvIntrabcContext;
    } else {
      this._mvCtx = 0;
    }
    if (this._isAdaptiveMvd) {
      this._mvJoint = this._ReadSymbol(Av2CdfLayout.MvJointAdaptive, 4);
      if (this._mvJoint == MvJointHzvnz || this._mvJoint == MvJointHnzvnz) {
        diffMv[0] = this._ReadMvComponent(0);
      }
      if (this._mvJoint == MvJointHnzvz || this._mvJoint == MvJointHnzvnz) {
        diffMv[1] = this._ReadMvComponent(1);
      }
    } else {
      this._shellSet = this._ReadSymbolFlag(Av2CdfLayout.JointShellSet + this._mvCtx * 3);
      this._shellClass = this._ReadShellClass();
      var shellClass = this._shellClass;
      if (this._shellSet) {
        shellClass += (11 + this._mvPrecision) >> 1;
        if (this._mvPrecision == MvPrecisionEighthPel && this._shellClass == 7) {
          this._jointShellLastTwoClasses = this._ReadSymbolFlag(Av2CdfLayout.JointShellLastTwoClasses + this._mvCtx * 3);
          shellClass += (this._jointShellLastTwoClasses ? 1 : 0);
        }
      }
      var shellClassOffset = 0;
      if (shellClass < 2) {
        this._shellOffsetLowClass = this._ReadSymbolFlag(Av2CdfLayout.ShellOffsetLowClass + this._mvCtx * 6 + shellClass * 3);
        shellClassOffset = (this._shellOffsetLowClass ? 1 : 0);
      } else if (shellClass == 2) {
        for (var i = 0; i < 3; ++i) {
          if (i == 0) {
            this._shellOffsetClass2 = this._ReadSymbolFlag(Av2CdfLayout.ShellOffsetClass2 + this._mvCtx * 3);
            shellClassOffset = (this._shellOffsetClass2 ? 1 : 0);
          } else {
            this._shellOffsetClass2High = this._ReadLiteral(1) != 0;
            shellClassOffset = (this._shellOffsetClass2High ? 1 : 0) + i;
          }
          if (shellClassOffset == i) {
            break;
          }
        }
      } else {
        for (var i = 0; i < shellClass; ++i) {
          this._shellOffsetOtherClass = this._ReadSymbolFlag(Av2CdfLayout.ShellOffsetOtherClass + this._mvCtx * 48 + i * 3);
          shellClassOffset |= (this._shellOffsetOtherClass ? 1 : 0) << i;
        }
      }
      var shellClassBaseIndex = (shellClass == 0) ? 0 : (1 << shellClass);
      var shellIndex = shellClassBaseIndex + shellClassOffset;
      if (shellIndex > 0) {
        var col = 0;
        var maximumPairIndex = shellIndex >> 1;
        if (maximumPairIndex > 0) {
          var maxIdxBits = Math.Min(maximumPairIndex, MaxColTruncatedUnaryVal);
          for (var i = 0; i < maxIdxBits; ++i) {
            this._colMvGreater = this._ReadSymbolFlag(Av2CdfLayout.ColMvGreater + this._mvCtx * 6 + i * 3);
            col = i + (this._colMvGreater ? 1 : 0);
            if (!this._colMvGreater) {
              break;
            }
          }
          if (maximumPairIndex > MaxColTruncatedUnaryVal && col == MaxColTruncatedUnaryVal) {
            var n = maximumPairIndex - 1;
            this._colRemainder = this._ReadNonSymmetric(n);
            col = this._colRemainder + MaxColTruncatedUnaryVal;
          }
        }
        var skipCodingColBit = (col == maximumPairIndex) && ((shellIndex & 1) == 0);
        if (skipCodingColBit) {
          diffMv[1] = maximumPairIndex;
        } else {
          this._colMvIndex = this._ReadSymbolFlag(Av2CdfLayout.ColMvIndex + this._mvCtx * 12 + Math.Min(shellClass, NumCtxColMvIndex - 1) * 3);
          if (!this._colMvIndex) {
            diffMv[1] = col;
          } else {
            diffMv[1] = shellIndex - col;
          }
        }
        diffMv[0] = shellIndex - diffMv[1];
        var shift = MvPrecisionEighthPel - this._mvPrecision;
        diffMv[0] = diffMv[0] << shift;
        diffMv[1] = diffMv[1] << shift;
      }
    }
    return diffMv;
  }

  /// <summary>5.20.7.21, MV component syntax.</summary>
  private int _ReadMvComponent(int comp) {
    this._amvdIndex = this._ReadSymbol(Av2CdfLayout.AmvdIndices + comp * 9, 8);
    return AmvdIndexToMvd[this._amvdIndex];
  }

  /// <summary>5.20.7.22, Compute prediction syntax.</summary>
  private void _ComputePrediction() {
    var sub8x8Inter = false;
    var mode = 0;
    var doBlock = false;
    var predSize = 0;
    var mvRow = 0;
    var mvCol = 0;
    var sbMask = Num4x4BlocksWide[this._sbSize] - 1;
    for (var plane = this._planeStart; plane < 1 + (this._hasChroma ? 1 : 0) * 2; ++plane) {
      var planeSz = this._GetPlaneResidualSize(plane > 0 ? this._chromaMiSize : this._miSize, plane);
      var num4x4W = Num4x4BlocksWide[planeSz];
      var num4x4H = Num4x4BlocksHigh[planeSz];
      var log2W = MiSizeLog2 + MiWidthLog2[planeSz];
      var log2H = MiSizeLog2 + MiHeightLog2[planeSz];
      var subX = (plane > 0) ? this._subsamplingX : 0;
      var subY = (plane > 0) ? this._subsamplingY : 0;
      var candRow = plane > 0 ? this._chromaMiRow : this._miRow;
      var candCol = plane > 0 ? this._chromaMiCol : this._miCol;
      var baseX = (candCol >> subX) * MiSize;
      var baseY = (candRow >> subY) * MiSize;
      var subBlockMiRow = candRow & sbMask;
      var subBlockMiCol = candCol & sbMask;
      if (this._frameIsIntra) {
        sub8x8Inter = false;
      } else {
        sub8x8Inter = (plane > 0 && this._miSize != this._chromaMiSize);
      }
      var isInterIntra = this._isInter && this._refFrame[1] == IntraFrame && !sub8x8Inter;
      if (isInterIntra) {
        if (this._interintraMode == IiDcPred) {
          mode = DcPred;
        } else if (this._interintraMode == IiVPred) {
          mode = VPred;
        } else if (this._interintraMode == IiHPred) {
          mode = HPred;
        } else {
          mode = SmoothPred;
        }
        this._PredictIntra(plane, baseX, baseY, plane == 0 ? this._availL : this._availLChroma, plane == 0 ? this._availU : this._availUChroma, this._CountTopRightAvail(plane, (subBlockMiCol >> subX), (subBlockMiRow >> subY), num4x4W), this._CountBottomLeftAvail(plane, (subBlockMiCol >> subX), (subBlockMiRow >> subY), num4x4H), mode, log2W, log2H);
        for (var i = 0; i < num4x4H * 4; ++i) {
          for (var j = 0; j < num4x4W * 4; ++j) {
            this._intraPred[i][j] = this._currFrame[plane][baseY + i][baseX + j];
          }
        }
      }
      if (this._isInter) {
        for (var r = 0; r < num4x4H << subY; ++r) {
          for (var c = 0; c < num4x4W << subX; ++c) {
            if (this._frameIsIntra) {
              doBlock = r == 0 && c == 0;
              predSize = plane > 0 ? this._chromaMiSize : this._miSize;
              mvRow = this._miRow;
              mvCol = this._miCol;
            } else {
              mvRow = candRow + r;
              mvCol = candCol + c;
              doBlock = mvRow < this._miRows && mvCol < this._miCols && this._miRowBase[0][mvRow][mvCol] == mvRow && this._miColBase[0][mvRow][mvCol] == mvCol;
              predSize = this._miSizes[0][mvRow][mvCol];
            }
            if (doBlock) {
              var predW = BlockWidth[predSize] >> subX;
              var predH = BlockHeight[predSize] >> subY;
              var x = (c * 4) >> subX;
              var y = (r * 4) >> subY;
              this._PredictInter(plane, baseX + x, baseY + y, predW, predH, mvRow, mvCol, 0, sub8x8Inter);
            }
          }
        }
        if (isInterIntra) {
          var h = num4x4H * 4;
          var w = num4x4W * 4;
          if (this._compoundType == CompoundWedge && plane == 0) {
            this._WedgeMask(w, h);
          } else if (this._compoundType == CompoundIntra) {
            this._IntraModeVariantMask(w, h);
          }
          this._MaskBlend(plane, baseX, baseY, w, h);
        }
      }
    }
  }

  /// <summary>5.20.7.23, Residual syntax.</summary>
  private void _Residual() {
    var doChromaParse = false;
    var doChromaRecon = false;
    var doChromaReconAfter = false;
    var planeSz = 0;
    var row = 0;
    var widthChunks = Math.Max(1, BlockWidth[this._miSize] >> 6);
    var heightChunks = Math.Max(1, BlockHeight[this._miSize] >> 6);
    var miSizeChunk = (widthChunks > 1 || heightChunks > 1) ? Block64x64 : this._miSize;
    var doubleChromaW = this._subsamplingX != 0 && widthChunks > 1 && !(this._lossless != 0);
    var doubleChromaH = this._subsamplingY != 0 && heightChunks > 1 && !(this._lossless != 0);
    for (var startChunkY = 0; startChunkY < heightChunks; startChunkY += 2) {
      for (var startChunkX = 0; startChunkX < widthChunks; startChunkX += 2) {
        for (var chunkY = startChunkY; chunkY < Math.Min(startChunkY + 2, heightChunks); ++chunkY) {
          for (var chunkX = startChunkX; chunkX < Math.Min(startChunkX + 2, widthChunks); ++chunkX) {
            var miRowChunk = this._miRow + (chunkY << 4);
            var miColChunk = this._miCol + (chunkX << 4);
            this._UpdateIbcBuffers(miRowChunk, miColChunk);
            var isCfl = !this._isInter && this._uvMode == UvCflPred;
            var atStart = (!doubleChromaW || (chunkX & 1) == 0) && (!doubleChromaH || (chunkY & 1) == 0);
            var atEnd = (!doubleChromaW || (chunkX & 1) == 1) && (!doubleChromaH || (chunkY & 1) == 1);
            if (this._hasChroma && isCfl && (doubleChromaW || doubleChromaH)) {
              doChromaParse = atStart;
              doChromaRecon = false;
              doChromaReconAfter = atEnd;
            } else {
              doChromaParse = this._hasChroma && atStart;
              doChromaRecon = doChromaParse;
              doChromaReconAfter = false;
            }
            for (var plane = this._planeStart; plane < 1 + (doChromaParse ? 1 : 0) * 2; ++plane) {
              if (plane > 0 && this._chromaMiSize != this._miSize) {
                planeSz = this._GetPlaneResidualSize(this._chromaMiSize, plane);
              } else {
                planeSz = this._GetPlaneResidualSize(miSizeChunk, plane);
              }
              var num4x4W = Num4x4BlocksWide[planeSz];
              var num4x4H = Num4x4BlocksHigh[planeSz];
              var doRecon = plane == 0 || doChromaRecon;
              var doPred = doRecon;
              if (plane > 0 && doubleChromaW) {
                num4x4W = num4x4W << 1;
              }
              if (plane > 0 && doubleChromaH) {
                num4x4H = num4x4H << 1;
              }
              var subX = (plane > 0) ? this._subsamplingX : 0;
              var subY = (plane > 0) ? this._subsamplingY : 0;
              if (miRowChunk < this._miRows && miColChunk < this._miCols) {
                var baseXBlock = (plane > 0 ? this._chromaMiCol >> subX : this._miCol) * MiSize;
                var baseYBlock = (plane > 0 ? this._chromaMiRow >> subY : this._miRow) * MiSize;
                var txSz = this._lossless != 0 ? Tx4x4 : this._GetTxSize(plane, Tx4x4);
                var stepX = TxWidth[txSz] >> 2;
                var stepY = TxHeight[txSz] >> 2;
                var allowCorners = true;
                if (plane == 0 && this._lumaTxScanOrder[miRowChunk][miColChunk] != 0) {
                  for (var x4 = 0; x4 < num4x4W; x4 += stepX) {
                    var col = miColChunk + x4;
                    for (var y4 = 0; y4 < num4x4H; y4 += stepY) {
                      row = miRowChunk + y4;
                      if (row >= this._miRows || col >= this._miCols) {
                        break;
                      }
                      txSz = this._lumaTxSizes[row][col];
                      allowCorners = !(this._lumaTxMiddle[row][col] != 0);
                      stepX = TxWidth[txSz] >> 2;
                      stepY = TxHeight[txSz] >> 2;
                      this._TransformBlock(plane, baseXBlock, baseYBlock, txSz, x4 + ((chunkX << 4) >> subX), y4 + ((chunkY << 4) >> subY), allowCorners, 1, true, true, 0);
                    }
                    if (col >= this._miCols) {
                      break;
                    }
                  }
                } else {
                  for (var y4 = 0; y4 < num4x4H; y4 += stepY) {
                    for (var x4 = 0; x4 < num4x4W; x4 += stepX) {
                      if (plane == 0) {
                        row = miRowChunk + y4;
                        var col = miColChunk + x4;
                        if (row >= this._miRows || col >= this._miCols) {
                          break;
                        }
                        txSz = this._lumaTxSizes[row][col];
                        allowCorners = !(this._lumaTxMiddle[row][col] != 0);
                        stepX = TxWidth[txSz] >> 2;
                        stepY = TxHeight[txSz] >> 2;
                      }
                      this._residualEobs[plane] = this._TransformBlock(plane, baseXBlock, baseYBlock, txSz, x4 + ((chunkX << 4) >> subX), y4 + ((chunkY << 4) >> subY), allowCorners, 1, doPred, doRecon, 0);
                    }
                    if (plane == 0 && row >= this._miRows) {
                      break;
                    }
                  }
                }
              }
            }
            if (doChromaReconAfter) {
              for (var plane = 1; plane < 3; ++plane) {
                miRowChunk = this._miRow + ((chunkY - (doubleChromaH ? 1 : 0)) << 4);
                miColChunk = this._miCol + ((chunkX - (doubleChromaW ? 1 : 0)) << 4);
                if (miRowChunk < this._miRows && miColChunk < this._miCols) {
                  var subX = this._subsamplingX;
                  var subY = this._subsamplingY;
                  var baseXBlock = (this._chromaMiCol >> subX) * MiSize;
                  var baseYBlock = (this._chromaMiRow >> subY) * MiSize;
                  var txSz = this._GetTxSize(plane, Tx4x4);
                  this._TransformBlock(plane, baseXBlock, baseYBlock, txSz, (((chunkX - (doubleChromaW ? 1 : 0)) << 4) >> subX), (((chunkY - (doubleChromaH ? 1 : 0)) << 4) >> subY), true, 0, true, true, this._residualEobs[plane]);
                }
              }
            }
          }
        }
      }
    }
  }

  /// <summary>5.20.7.24, Transform block syntax.</summary>
  private int _TransformBlock(int plane, int baseX, int baseY, int txSz, int x, int y, bool allowCorners, int doParse, bool doPred, bool doRecon, int eob) {
    var startX = baseX + 4 * x;
    var startY = baseY + 4 * y;
    var subX = (plane > 0) ? this._subsamplingX : 0;
    var subY = (plane > 0) ? this._subsamplingY : 0;
    var maxX = (this._miCols * MiSize) >> subX;
    var maxY = (this._miRows * MiSize) >> subY;
    if (startX >= maxX || startY >= maxY) {
      return 0;
    }
    var row = (startY << subY) >> MiSizeLog2;
    var col = (startX << subX) >> MiSizeLog2;
    if (plane == 0 || !this._IsCctxAllowed()) {
      if (doPred) {
        this._MakeIntraPrediction(plane, startX, startY, txSz, x, y, allowCorners);
      }
      if (!this._skipFlag) {
        if (doParse != 0) {
          eob = this._Coeffs(plane, startX, startY, txSz);
        }
        if (doParse != 0 && eob > 0) {
          this._Dequant(plane, txSz);
          this._SaveDequant(plane, txSz);
        }
        if (doRecon && eob > 0) {
          this._GetDequant(plane, txSz, CctxNone);
          this._Reconstruct(plane, startX, startY, txSz);
        }
      }
      this._StoreTxInfo(plane, row, col, txSz, eob, doParse, doPred);
      return eob;
    } else if (plane == 1) {
      return 0;
    } else {
      if (doParse != 0 && !this._skipFlag) {
        for (var p = 1; p <= 2; ++p) {
          eob = this._Coeffs(p, startX, startY, txSz);
          this._cctxEobs[p] = eob;
          if (eob > 0) {
            this._Dequant(p, txSz);
          }
          this._SaveDequant(p, txSz);
        }
      }
      for (var p = 1; p <= 2; ++p) {
        if (doPred) {
          this._MakeIntraPrediction(p, startX, startY, txSz, x, y, allowCorners);
        }
        if (doRecon && !this._skipFlag) {
          var planeEob = this._cctxEobs[p];
          if (planeEob > 0 || this._cctxType != CctxNone) {
            this._GetDequant(p, txSz, this._cctxType);
            this._Reconstruct(p, startX, startY, txSz);
          }
        }
        this._StoreTxInfo(p, row, col, txSz, 0, doParse, doPred);
      }
      return 0;
    }
  }

  /// <summary>5.20.7.24, Transform block syntax.</summary>
  private void _StoreTxInfo(int plane, int row, int col, int txSz, int eob, int doParse, bool doPred) {
    var subX = (plane > 0) ? this._subsamplingX : 0;
    var subY = (plane > 0) ? this._subsamplingY : 0;
    var sbMask = Num4x4BlocksWide[this._sbSize] - 1;
    var subBlockMiRow = row & sbMask;
    var subBlockMiCol = col & sbMask;
    var stepX = TxWidth[txSz] >> MiSizeLog2;
    var stepY = TxHeight[txSz] >> MiSizeLog2;
    for (var i = 0; i < stepY; ++i) {
      for (var j = 0; j < stepX; ++j) {
        if (doParse != 0) {
          if (plane == 0) {
            this._lrTxSkip[row + i][col + j] = (this._skipFlag || (eob == 0) ? 1 : 0);
          }
          this._deblockingTxSizes[plane][(row >> subY) + i][(col >> subX) + j] = txSz;
          this._txColBase[plane][(row >> subY) + i][(col >> subX) + j] = col;
          this._txRowBase[plane][(row >> subY) + i][(col >> subX) + j] = row;
        }
        if (doPred) {
          this._blockDecoded[plane][((subBlockMiRow >> subY) + i) + 1][((subBlockMiCol >> subX) + j) + 1] = 1;
        }
      }
    }
  }

  /// <summary>5.20.7.24, Transform block syntax.</summary>
  private void _MakeIntraPrediction(int plane, int startX, int startY, int txSz, int x, int y, bool allowCorners) {
    var mode = 0;
    if (!this._isInter) {
      var stepX = TxWidth[txSz] >> MiSizeLog2;
      var stepY = TxHeight[txSz] >> MiSizeLog2;
      var subX = (plane > 0) ? this._subsamplingX : 0;
      var subY = (plane > 0) ? this._subsamplingY : 0;
      var row = (startY << subY) >> MiSizeLog2;
      var col = (startX << subX) >> MiSizeLog2;
      var sbMask = Num4x4BlocksWide[this._sbSize] - 1;
      var subBlockMiRow = row & sbMask;
      var subBlockMiCol = col & sbMask;
      if (plane == 0 && this._paletteSizeY != 0) {
        this._PredictPalette(startX, startY, x, y, txSz);
      } else {
        var isCfl = (plane > 0 && this._uvMode == UvCflPred);
        if (plane == 0) {
          mode = this._yMode;
        } else {
          mode = (isCfl) ? DcPred : this._uvMode;
        }
        var log2W = TxWidthLog2[txSz];
        var log2H = TxHeightLog2[txSz];
        this._PredictIntra(plane, startX, startY, (plane == 0 ? this._availL : this._availLChroma) || x > 0, (plane == 0 ? this._availU : this._availUChroma) || y > 0, allowCorners ? this._CountTopRightAvail(plane, (subBlockMiCol >> subX), (subBlockMiRow >> subY), stepX) : 0, allowCorners ? this._CountBottomLeftAvail(plane, (subBlockMiCol >> subX), (subBlockMiRow >> subY), stepY) : 0, mode, log2W, log2H);
        if (isCfl) {
          this._PredictChromaFromLuma(plane, startX, startY, txSz);
        }
      }
    }
  }

  /// <summary>5.20.7.24, Transform block syntax.</summary>
  private int _CountTopRightAvail(int plane, int x4, int y4, int w4) {
    var numTopRight = 0;
    for (var i = 0; i < w4; ++i) {
      if (this._blockDecoded[plane][(y4 - 1) + 1][(x4 + w4 + i) + 1] != 0) {
        numTopRight = i + 1;
      } else {
        break;
      }
    }
    return numTopRight;
  }

  /// <summary>5.20.7.24, Transform block syntax.</summary>
  private int _CountBottomLeftAvail(int plane, int x4, int y4, int h4) {
    var numBottomLeft = 0;
    for (var i = 0; i < h4; ++i) {
      if (this._blockDecoded[plane][(y4 + h4 + i) + 1][(x4 - 1) + 1] != 0) {
        numBottomLeft = i + 1;
      } else {
        break;
      }
    }
    return numBottomLeft;
  }

  /// <summary>5.20.7.25, Get TX size function.</summary>
  private int _GetTxSize(int plane, int txSz) {
    if (plane == 0) {
      return txSz;
    }
    var uvTx = MaxTxSizeRect[this._GetPlaneResidualSize(this._chromaMiSize, plane)];
    return uvTx;
  }

  /// <summary>5.20.7.26, Get plane residual size function.</summary>
  private int _GetPlaneResidualSize(int subsize, int plane) {
    var subx = plane > 0 ? this._subsamplingX : 0;
    var suby = plane > 0 ? this._subsamplingY : 0;
    return SubsampledSize[subsize][subx][suby];
  }

  /// <summary>5.20.7.27, Coefficients syntax.</summary>
  private int _Coeffs(int plane, int startX, int startY, int txSz) {
    var eobPt = 0;
    var row = 0;
    var col = 0;
    var level = 0;
    var sign = false;
    var quant = 0;
    var maxLevel = 0;
    var x4 = startX >> 2;
    var y4 = startY >> 2;
    var w4 = TxWidth[txSz] >> 2;
    var h4 = TxHeight[txSz] >> 2;
    var txSzCtx = (TxSizeSqr[txSz] + TxSizeSqrUp[txSz] + 1) >> 1;
    var ptype = plane > 0;
    var segEob = Math.Min(32, TxWidth[txSz]) * Math.Min(TxHeight[txSz], 32);
    for (var c = 0; c < segEob; ++c) {
      this._quant[c] = 0;
      this._quantSign[c] = 0;
    }
    for (var i = 0; i < Math.Min(32, 4 * h4); ++i) {
      for (var j = 0; j < Math.Min(32, 4 * w4); ++j) {
        this._dequant[i][j] = 0;
        this._level[i][j] = 0;
      }
    }
    var eob = 0;
    var culLevel = 0;
    var dcCategory = 0;
    this._allZero = plane == 2 ? this._ReadSymbolFlag(Av2CdfLayout.VTxbSkip + this._CtxAllZero(plane, txSz, x4, y4, w4, h4) * 3) : this._ReadSymbolFlag(Av2CdfLayout.TxbSkip + ((this._isInter || this._fscMode ? 1 : 0)) * 150 + txSzCtx * 30 + this._CtxAllZero(plane, txSz, x4, y4, w4, h4) * 3);
    if (this._allZero) {
      if (plane == 1) {
        this._eobU = 0;
        this._cctxType = 0;
      }
      if (plane == 0) {
        for (var i = 0; i < w4; ++i) {
          for (var j = 0; j < h4; ++j) {
            this._txTypes[y4 + j][x4 + i] = DctDct;
          }
        }
      }
    } else {
      var eobMultisize = Math.Min(TxWidthLog2[txSz], 5) + Math.Min(TxHeightLog2[txSz], 5) - 4;
      var eobCtx = (plane > 0) ? 2 : (this._isInter ? 1 : 0);
      if (eobMultisize == 0) {
        this._eobPt16 = this._ReadSymbol(Av2CdfLayout.EobPt16 + eobCtx * 6, 5);
        eobPt = this._eobPt16 + 1;
      } else if (eobMultisize == 1) {
        this._eobPt32 = this._ReadSymbol(Av2CdfLayout.EobPt32 + eobCtx * 7, 6);
        eobPt = this._eobPt32 + 1;
      } else if (eobMultisize == 2) {
        this._eobPt64 = this._ReadSymbol(Av2CdfLayout.EobPt64 + eobCtx * 8, 7);
        eobPt = this._eobPt64 + 1;
      } else if (eobMultisize == 3) {
        this._eobPt128 = this._ReadSymbol(Av2CdfLayout.EobPt128 + eobCtx * 9, 8);
        eobPt = this._eobPt128 + 1;
      } else if (eobMultisize == 4) {
        this._eobPt256 = this._ReadSymbol(Av2CdfLayout.EobPt256 + eobCtx * 9, 8);
        if (this._eobPt256 == 7) {
          this._eobPt256Extra = this._ReadLiteral(1) != 0;
          eobPt = 8 + (this._eobPt256Extra ? 1 : 0);
        } else {
          eobPt = this._eobPt256 + 1;
        }
      } else if (eobMultisize == 5) {
        this._eobPt512 = this._ReadSymbol(Av2CdfLayout.EobPt512 + eobCtx * 9, 8);
        if (this._eobPt512 == 7) {
          this._eobPt512Extra = this._ReadLiteral(2);
          eobPt = 8 + this._eobPt512Extra;
        } else {
          eobPt = this._eobPt512 + 1;
        }
      } else {
        this._eobPt1024 = this._ReadSymbol(Av2CdfLayout.EobPt1024 + eobCtx * 9, 8);
        if (this._eobPt1024 == 7) {
          this._eobPt1024Extra = this._ReadLiteral(2);
          eobPt = 8 + this._eobPt1024Extra;
        } else {
          eobPt = this._eobPt1024 + 1;
        }
      }
      eob = (eobPt < 2) ? eobPt : ((1 << (eobPt - 2)) + 1);
      if (eobPt >= 3) {
        this._eobExtra = this._ReadSymbolFlag(Av2CdfLayout.EobExtra);
        if (this._eobExtra) {
          eob += 1 << (eobPt - 3);
        }
        for (var i = eobPt - 4; i >= 0; --i) {
          this._eobExtraBit = this._ReadLiteral(1) != 0;
          if (this._eobExtraBit) {
            eob += 1 << i;
          }
        }
      }
      if (plane == 0) {
        this._TransformType(x4, y4, txSz, eob);
      } else if (plane == 1) {
        if ((this._isInter || eob != 1) && this._IsCctxAllowed()) {
          this._cctxType = this._ReadSymbol(Av2CdfLayout.CctxType, 7);
        } else {
          this._cctxType = 0;
        }
      }
      this._planeTxType = this._ComputeTxType(plane, txSz, x4, y4);
      var txClass = this._GetTxClass(this._planeTxType);
      Copy(this._GetScan(txSz, txClass), this._coeffsScan);
      var useFsc = this._enableFsc && this._planeTxType == Idtx && plane == 0 && (this._fscMode || this._isInter);
      if (plane == 1) {
        this._eobU = eob;
      }
      var parityHiding = this._allowParityHiding && !(this._lossless != 0) && plane == 0 && this._planeTxType != Idtx;
      var numNz = 0;
      var sumAbs1 = 0;
      var isHidden = false;
      var useTcq = this._allowTcq && plane == 0 && !(this._lossless != 0) && txClass == TxClass2d && !useFsc;
      var tcqState = 0;
      var hrLevelAvg = 0;
      if (useFsc) {
        var bob = segEob - eob;
        eob = segEob;
        for (var c = bob; c < eob; ++c) {
          var pos = this._coeffsScan[c];
          (row, col) = this._GetTxRowCol(pos, txSz);
          if (c == bob) {
            this._coeffBaseBob = this._ReadSymbol(Av2CdfLayout.CoeffBaseBob + Math.Min(Tx16x16, txSzCtx) * 12 + this._CtxCoeffBaseBob(bob, segEob) * 4, 3);
            level = this._coeffBaseBob + 1;
          } else {
            this._coeffBaseIdtx = this._ReadSymbol(Av2CdfLayout.CoeffBaseIdtx + Math.Min(Tx16x16, txSzCtx) * 35 + this._CtxCoeffBaseIdtx(row, col) * 5, 4);
            level = this._coeffBaseIdtx;
          }
          if (level > NumBaseLevels) {
            this._coeffBrIdtx = this._ReadSymbol(Av2CdfLayout.CoeffBrIdtx + Math.Min(Tx16x16, txSzCtx) * 35 + this._CtxCoeffBrIdtx(row, col) * 5, 4);
            level += this._coeffBrIdtx;
          }
          this._level[row][col] = level;
        }
        for (var c = 0; c < eob; c += 1) {
          var pos = this._coeffsScan[c];
          (row, col) = this._GetTxRowCol(pos, txSz);
          level = this._level[row][col];
          if (level != 0) {
            this._idtxSign = this._ReadSymbolFlag(Av2CdfLayout.IdtxSign + Math.Min(Tx16x16, txSzCtx) * 27 + this._CtxIdtxSign(txSz, row, col) * 3);
            sign = this._idtxSign;
          } else {
            sign = false;
          }
          (quant, hrLevelAvg) = this._ReadQuant(level, pos, false, NumBaseLevels + CoeffBaseRange + 1, hrLevelAvg, false);
          if (pos == 0 && quant > 0) {
            dcCategory = sign ? 1 : 2;
          }
          culLevel = Math.Min(4, culLevel + quant);
          if (sign) {
            quant = -quant;
          }
          this._quant[pos] = quant;
          if (level != 0) {
            this._quantSign[pos] = sign ? -1 : 1;
          }
        }
      } else {
        for (var c = eob - 1; c >= 0; --c) {
          var pos = this._coeffsScan[c];
          (row, col) = this._GetTxRowCol(pos, txSz);
          var isLf = this._GetLfLimits(row, col, txClass, plane);
          if (c == eob - 1) {
            this._coeffBaseEob = plane > 0 ? isLf ? this._ReadSymbol(Av2CdfLayout.CoeffBaseLfEobUv + this._CtxCoeffBaseEob(txSz, c) * 6, 5) : this._ReadSymbol(Av2CdfLayout.CoeffBaseEobUv + this._CtxCoeffBaseEob(txSz, c) * 4, 3) : isLf ? this._ReadSymbol(Av2CdfLayout.CoeffBaseLfEob + txSzCtx * 24 + this._CtxCoeffBaseEob(txSz, c) * 6, 5) : this._ReadSymbol(Av2CdfLayout.CoeffBaseEob + txSzCtx * 16 + this._CtxCoeffBaseEob(txSz, c) * 4, 3);
            level = this._coeffBaseEob + 1;
          } else {
            this._coeffBase = isHidden && c == 0 ? this._ReadSymbol(Av2CdfLayout.CoeffBasePh + this._CtxCoeffBase(plane, txSz, txClass, row, col, c, (isLf ? 1 : 0), (isHidden ? 1 : 0)) * 5, 4) : plane > 0 ? isLf ? this._ReadSymbol(Av2CdfLayout.CoeffBaseLfUv + this._CtxCoeffBase(plane, txSz, txClass, row, col, c, (isLf ? 1 : 0), (isHidden ? 1 : 0)) * 7, 6) : this._ReadSymbol(Av2CdfLayout.CoeffBaseUv + this._CtxCoeffBase(plane, txSz, txClass, row, col, c, (isLf ? 1 : 0), (isHidden ? 1 : 0)) * 5, 4) : isLf ? this._ReadSymbol(Av2CdfLayout.CoeffBaseLf + txSzCtx * 462 + this._CtxCoeffBase(plane, txSz, txClass, row, col, c, (isLf ? 1 : 0), (isHidden ? 1 : 0)) * 14 + ((tcqState >> 1) & 1) * 7, 6) : this._ReadSymbol(Av2CdfLayout.CoeffBase + txSzCtx * 200 + this._CtxCoeffBase(plane, txSz, txClass, row, col, c, (isLf ? 1 : 0), (isHidden ? 1 : 0)) * 10 + ((tcqState >> 1) & 1) * 5, 4);
            level = this._coeffBase;
          }
          var baseLevels = isLf ? LfNumBaseLevels : NumBaseLevels;
          if (level > baseLevels && !(isLf && plane > 0)) {
            this._coeffBr = plane > 0 ? this._ReadSymbol(Av2CdfLayout.CoeffBrUv + this._CtxCoeffBr(plane, txSz, txClass, pos, (isLf ? 1 : 0)) * 5, 4) : isLf ? this._ReadSymbol(Av2CdfLayout.CoeffBrLf + this._CtxCoeffBr(plane, txSz, txClass, pos, (isLf ? 1 : 0)) * 5, 4) : this._ReadSymbol(Av2CdfLayout.CoeffBr + this._CtxCoeffBr(plane, txSz, txClass, pos, (isLf ? 1 : 0)) * 5, 4);
            level += this._coeffBr;
          }
          if (useTcq) {
            tcqState = TcqNextState[tcqState][level & 1];
          }
          if (parityHiding) {
            if (c > 0) {
              sumAbs1 ^= Math.Min(level, NumBaseLevels + CoeffBaseRange + 1) & 1;
              if (level != 0) {
                numNz += 1;
                isHidden = numNz >= Phthresh;
              }
            }
          }
          this._level[row][col] = level;
        }
        tcqState = 0;
        for (var c = eob - 1; c >= 0; c -= 1) {
          var pos = this._coeffsScan[c];
          (row, col) = this._GetTxRowCol(pos, txSz);
          level = this._level[row][col];
          if (level != 0 || (isHidden && c == 0 && sumAbs1 > 0)) {
            if (row == 0 && col == 0 && plane == 0) {
              this._dcSign = this._ReadSymbolFlag(Av2CdfLayout.DcSign + (ptype ? 1 : 0) * 18 + (isHidden ? 1 : 0) * 9 + this._CtxDcSign(plane, x4, y4, w4, h4) * 3);
              sign = this._dcSign;
            } else if (txClass == TxClassHoriz && col == 0 && plane == 0) {
              this._dcSignHorzVert = this._ReadSymbolFlag(Av2CdfLayout.DcSign + (ptype ? 1 : 0) * 18 + (isHidden ? 1 : 0) * 9);
              sign = this._dcSignHorzVert;
            } else if (txClass == TxClassVert && row == 0 && plane == 0) {
              this._dcSignHorzVert = this._ReadSymbolFlag(Av2CdfLayout.DcSign + (ptype ? 1 : 0) * 18 + (isHidden ? 1 : 0) * 9);
              sign = this._dcSignHorzVert;
            } else {
              this._signBit = this._ReadLiteral(1) != 0;
              sign = this._signBit;
            }
          } else {
            sign = false;
          }
          if (this._GetLfLimits(row, col, txClass, plane)) {
            maxLevel = (plane == 0) ? (LfNumBaseLevels + CoeffBaseRange + 1) : (LfNumBaseLevels + 1);
          } else {
            maxLevel = NumBaseLevels + CoeffBaseRange + 1;
          }
          if (isHidden && c == 0) {
            maxLevel = NumBaseLevels + 1;
          }
          (quant, hrLevelAvg) = this._ReadQuant(level, pos, isHidden, maxLevel, hrLevelAvg, useTcq);
          if (c == 0 && isHidden) {
            quant = 2 * quant + sumAbs1;
          }
          if (pos == 0 && quant > 0) {
            dcCategory = sign ? 1 : 2;
          }
          culLevel = Math.Min(4, culLevel + quant);
          if (!(this._lossless != 0) && useTcq) {
            var q0 = ((tcqState >> 1) & 1);
            tcqState = TcqNextState[tcqState][quant & 1];
            if (quant > 0) {
              quant = quant * 2 - q0;
            }
          }
          if (sign) {
            quant = -quant;
          }
          this._quant[pos] = quant;
        }
      }
    }
    for (var i = 0; i < w4; ++i) {
      this._aboveLevelContext[plane][x4 + i] = culLevel;
      this._aboveDcContext[plane][x4 + i] = dcCategory;
    }
    for (var i = 0; i < h4; ++i) {
      this._leftLevelContext[plane][y4 + i] = culLevel;
      this._leftDcContext[plane][y4 + i] = dcCategory;
    }
    return eob;
  }
}
