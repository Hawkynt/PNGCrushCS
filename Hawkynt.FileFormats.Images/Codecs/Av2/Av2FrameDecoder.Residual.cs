using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  /// <summary>5.20.7.27, Coefficients syntax.</summary>
  private (int, int) _GetTxRowCol(int pos, int txSz) {
    var adjTxSz = AdjustedTxSize[txSz];
    var bwl = TxWidthLog2[adjTxSz];
    var row = pos >> bwl;
    var col = pos - (row << bwl);
    return (row, col);
  }

  /// <summary>5.20.7.27, Coefficients syntax.</summary>
  private bool _GetLfLimits(int row, int col, int txClass, int plane) {
    if (txClass == TxClass2d) {
      return plane == 0 ? ((row + col) < 4) : ((row + col) < 1);
    } else if (txClass == TxClassHoriz) {
      return plane == 0 ? (col < 2) : (col < 1);
    } else {
      return plane == 0 ? (row < 2) : (row < 1);
    }
  }

  /// <summary>5.20.7.27, Coefficients syntax.</summary>
  private bool _IsCctxAllowed() {
    var is420 = this._subsamplingX != 0 && this._subsamplingY != 0;
    var planeSz = this._GetPlaneResidualSize(this._chromaMiSize, 1);
    return this._enableCctx && !(this._lossless != 0) && (is420 || BlockWidth[planeSz] < 32 || BlockHeight[planeSz] < 32);
  }

  /// <summary>5.20.7.28, Read quantized coefficient syntax.</summary>
  private (int, int) _ReadQuant(int level, int pos, bool isHidden, int maxLevel, int hrLevelAvg, bool allowTcq) {
    var q = 0;
    var length = 0;
    var xBase = 0;
    var quant = level;
    if (quant >= maxLevel - (allowTcq ? 1 : 0)) {
      var lvlShift = (pos == 0 && isHidden) ? 1 : 0;
      var predLevel = hrLevelAvg >> lvlShift;
      var m = Clip3(1, 6, FloorLog2(predLevel));
      var k = m + 1;
      var cMax = Math.Min(m + 4, 6);
      for (q = 0; q < cMax; ++q) {
        this._qLengthBit = this._ReadLiteral(1) != 0;
        if (this._qLengthBit) {
          break;
        }
      }
      if (q == cMax) {
        length = -1;
        do {
          ++length;
          this._golombLengthBit = this._ReadLiteral(1) != 0;
        } while (!this._golombLengthBit);
        length += k;
        xBase = (q << m) + (1 << length) - (1 << k);
      } else {
        length = m;
        xBase = q << m;
      }
      this._coeffRem = this._ReadLiteral(length);
      var x = xBase + this._coeffRem;
      hrLevelAvg = ((x << lvlShift) + hrLevelAvg) >> 1;
      quant += x << (allowTcq ? 1 : 0);
    }
    return (quant, hrLevelAvg);
  }

  /// <summary>5.20.7.29, Compute transform type function.</summary>
  private int _ComputeTxType(int plane, int txSz, int blockX, int blockY) {
    var txType = 0;
    var mode = 0;
    var unusedAngle = 0;
    if (this._lossless != 0 && plane == 0 && this._fscMode) {
      return Idtx;
    }
    if (this._lossless != 0) {
      if (!this._isInter) {
        var fscMode = this._planeStart == 0 ? (this._fscMode ? 1 : 0) : this._fscModes[this._chromaMiRow][this._chromaMiCol];
        if (fscMode != 0) {
          return Idtx;
        } else {
          return DctDct;
        }
      }
      if (this._isInter && txSz != Tx4x4) {
        return Idtx;
      }
      if (plane > 0) {
        var x4 = Math.Max(this._miCol, blockX << this._subsamplingX);
        var y4 = Math.Max(this._miRow, blockY << this._subsamplingY);
        if (this._isInter && this._lumaTxSizes[y4][x4] != Tx4x4) {
          return Idtx;
        }
        if (!this._frameIsIntra && this._miRow == this._chromaMiRow && this._miCol == this._chromaMiCol) {
          return this._txTypes[y4][x4];
        }
        return this._txTypes[this._miRow][this._miCol];
      }
    }
    var txSet = this._GetTxSet(txSz, plane);
    if (plane == 0) {
      return this._txTypes[blockY][blockX];
    }
    if (this._enableChromaDctonly) {
      return DctDct;
    }
    if (this._isInter) {
      var x4 = Math.Max(this._miCol, blockX << this._subsamplingX);
      var y4 = Math.Max(this._miRow, blockY << this._subsamplingY);
      txType = this._txTypes[y4][x4];
      if (!(this._IsTxTypeInSet(txSet, txType) != 0)) {
        return DctDct;
      }
      return txType;
    }
    if (this._IsDirectionalMode(this._uvMode) != 0) {
      var pAngle = ModeToAngle[this._uvMode] + this._angleDeltaUV * AngleStep;
      (mode, unusedAngle) = this._WideAngleMapping(this._uvMode, TxWidth[txSz], TxHeight[txSz], pAngle);
      txType = ModeToTxfm[mode];
    } else {
      txType = ModeToTxfm[this._uvMode];
    }
    if (!(this._IsTxTypeInSet(txSet, txType) != 0)) {
      return DctDct;
    }
    return txType;
  }

  /// <summary>5.20.7.29, Compute transform type function.</summary>
  private int _IsTxTypeInSet(int txSet, int txType) {
    return this._isInter ? TxTypeInSetInter[txSet][txType] : TxTypeInSetIntra[txSet][txType];
  }

  /// <summary>5.20.7.29, Compute transform type function.</summary>
  private (int, int) _WideAngleMapping(int mode, int w, int h, int pAngle) {
    if ((h == 2 * w && pAngle < WaipWhRatio2Thres) || (h == 4 * w && pAngle < WaipWhRatio4Thres) || (h == 8 * w && pAngle < WaipWhRatio8Thres) || (h == 16 * w && pAngle < WaipWhRatio16Thres)) {
      return (D203Pred, 180 + pAngle);
    } else if ((w == 2 * h && pAngle > 270 - WaipWhRatio2Thres) || (w == 4 * h && pAngle > 270 - WaipWhRatio4Thres) || (w == 8 * h && pAngle > 270 - WaipWhRatio8Thres) || (w == 16 * h && pAngle > 270 - WaipWhRatio16Thres)) {
      return (D45Pred, pAngle - 180);
    }
    return (mode, pAngle);
  }

  /// <summary>5.20.7.30, Get scan function.</summary>
  private int[] _GetScan(int txSz, int txClass) {
    var w = Math.Min(TxWidth[txSz], 32);
    var h = Math.Min(TxHeight[txSz], 32);
    if (txClass == TxClassVert) {
      var c = 0;
      for (var y = 0; y < h; ++y) {
        for (var x = 0; x < w; ++x) {
          this._getScanOutValue[c] = y * w + x;
          c += 1;
        }
      }
    } else if (txClass == TxClassHoriz) {
      var c = 0;
      for (var x = 0; x < w; ++x) {
        for (var y = 0; y < h; ++y) {
          this._getScanOutValue[c] = y * w + x;
          c += 1;
        }
      }
    } else {
      var x = 0;
      var y = 0;
      for (var c = 0; c < w * h; ++c) {
        this._getScanOutValue[c] = y * w + x;
        x += 1;
        y -= 1;
        if (y < 0 || x >= w) {
          x += 1;
          var s = Math.Min(x, h - 1 - y);
          x -= s;
          y += s;
        }
      }
    }
    return this._getScanOutValue;
  }

  /// <summary>5.20.7.31, Is directional mode function.</summary>
  private int _IsDirectionalMode(int mode) {
    if ((mode >= VPred) && (mode <= D67Pred)) {
      return 1;
    }
    return 0;
  }

  /// <summary>5.20.7.32, Read CFL alphas syntax.</summary>
  private void _ReadCflAlphas() {
    if (!this._enableCflIntra) {
      this._cflMhccp = true;
    } else if (this._IsMhccpAllowed()) {
      this._cflMhccp = this._ReadSymbolFlag(Av2CdfLayout.CflMhccp);
    } else {
      this._cflMhccp = false;
    }
    if (this._cflMhccp) {
      this._cflIndex = CflMulti;
    } else {
      this._cflIndex = (this._ReadSymbolFlag(Av2CdfLayout.CflIndex) ? 1 : 0);
    }
    if (this._cflIndex == CflMulti) {
      this._cflMhDir = this._ReadSymbol(Av2CdfLayout.CflMhDir + SizeGroup[this._miSize] * 4, 3);
    }
    if (this._cflIndex != CflExplicit) {
      return;
    }
    this._cflAlphaSigns = this._ReadSymbol(Av2CdfLayout.CflSign, 8);
    var signU = (this._cflAlphaSigns + 1) / 3;
    var signV = (this._cflAlphaSigns + 1) % 3;
    if (signU != CflSignZero) {
      this._codedCflAlphaU = this._ReadSymbol(Av2CdfLayout.CflAlpha + ((signU - 1) * 3 + signV) * 9, 8);
      this._cflAlphaU = 1 + this._codedCflAlphaU;
      if (signU == CflSignNeg) {
        this._cflAlphaU = -this._cflAlphaU;
      }
    } else {
      this._cflAlphaU = 0;
    }
    if (signV != CflSignZero) {
      this._codedCflAlphaV = this._ReadSymbol(Av2CdfLayout.CflAlpha + ((signV - 1) * 3 + signU) * 9, 8);
      this._cflAlphaV = 1 + this._codedCflAlphaV;
      if (signV == CflSignNeg) {
        this._cflAlphaV = -this._cflAlphaV;
      }
    } else {
      this._cflAlphaV = 0;
    }
  }

  /// <summary>5.20.8.1, Palette mode info syntax.</summary>
  private void _PaletteModeInfo() {
    var paletteBits = 0;
    if (this._planeStart == 0 && this._yMode == DcPred) {
      this._hasPaletteY = this._ReadSymbolFlag(Av2CdfLayout.PaletteYMode);
      if (this._hasPaletteY) {
        this._paletteSizeYMinus2 = this._ReadSymbol(Av2CdfLayout.PaletteYSize, 7);
        this._paletteSizeY = this._paletteSizeYMinus2 + 2;
        var cacheN = this._GetPaletteCache();
        var idx = 0;
        for (var i = 0; i < cacheN && idx < this._paletteSizeY; ++i) {
          this._usePaletteColorCacheY = this._ReadLiteral(1) != 0;
          if (this._usePaletteColorCacheY) {
            this._paletteColorsY[idx] = this._paletteCache[i];
            ++idx;
          }
        }
        if (idx < this._paletteSizeY) {
          this._paletteColorsY[idx] = this._ReadLiteral(this._bitDepth);
          ++idx;
        }
        if (idx < this._paletteSizeY) {
          var minBits = this._bitDepth - 3;
          this._paletteNumExtraBitsY = this._ReadLiteral(2);
          paletteBits = minBits + this._paletteNumExtraBitsY;
        }
        while (idx < this._paletteSizeY) {
          this._paletteDeltaY = this._ReadLiteral(paletteBits);
          ++this._paletteDeltaY;
          this._paletteColorsY[idx] = this._Clip1(this._paletteColorsY[idx - 1] + this._paletteDeltaY);
          var range = (1 << this._bitDepth) - this._paletteColorsY[idx] - 1;
          paletteBits = Math.Min(paletteBits, CeilLog2(range));
          ++idx;
        }
        this._Sort(this._paletteColorsY, 0, this._paletteSizeY - 1);
      }
    }
  }

  /// <summary>5.20.8.1, Palette mode info syntax.</summary>
  private int _GetPaletteCache() {
    var r = this._miRow;
    var c = this._miCol;
    var aboveN = 0;
    if (((r * MiSize) % 64) != 0) {
      aboveN = this._paletteSizes[r - 1][c];
    }
    var leftN = 0;
    if (this._availL) {
      leftN = this._paletteSizes[r][c - 1];
    }
    var aboveIdx = 0;
    var leftIdx = 0;
    var n = 0;
    while (aboveIdx < aboveN || leftIdx < leftN) {
      if (aboveIdx < aboveN) {
        var val = this._paletteColors[r - 1][c][aboveIdx];
        ++aboveIdx;
        this._paletteCache[n] = val;
        ++n;
      }
      if (leftIdx < leftN) {
        var val = this._paletteColors[r][c - 1][leftIdx];
        ++leftIdx;
        this._paletteCache[n] = val;
        ++n;
      }
    }
    return n;
  }

  /// <summary>5.20.8.2, Transform type syntax.</summary>
  private void _TransformType(int x4, int y4, int txSz, int eob) {
    var unusedAngle = 0;
    var eobLim = 0;
    var set = this._GetTxSet(txSz, 0);
    if (this._fscMode) {
      this._txType = Idtx;
    } else if (!this._isInter && eob == 1) {
      this._txType = DctDct;
    } else if (this._lossless != 0 && this._isInter) {
      if (txSz == Tx4x4) {
        this._losslessInterTxType = this._ReadSymbolFlag(Av2CdfLayout.LosslessInterTxType);
        this._txType = this._losslessInterTxType ? Idtx : DctDct;
      } else {
        this._txType = Idtx;
      }
    } else if (set > 0 && !(this._lossless != 0) && !(this._reducedTxSet == 2 && !this._isInter)) {
      if (set == TxSetWide32 || set == TxSetHigh32) {
        this._isLongSideDct = this._ReadSymbolFlag(Av2CdfLayout.IsLongSideDct + (this._isInter ? 1 : 0) * 3);
      } else {
        this._isLongSideDct = true;
      }
      if (this._isInter) {
        this._interTxType = set == TxSetInter1 ? (this._ReadSymbolFlag(Av2CdfLayout.InterTxTypeSet1 + this._CtxInterTxType(txSz, eob) * 6 + TxSizeSqr[txSz] * 3) ? 1 : 0) : set == TxSetInter2 ? (this._ReadSymbolFlag(Av2CdfLayout.InterTxTypeSet2 + this._CtxInterTxType(txSz, eob) * 3) ? 1 : 0) : set == TxSetDctIdtx ? (this._ReadSymbolFlag(Av2CdfLayout.InterTxTypeSet3 + this._CtxInterTxType(txSz, eob) * 12 + TxSizeSqr[txSz] * 3) ? 1 : 0) : set == TxSetDctIdtxIddct ? this._ReadSymbol(Av2CdfLayout.InterTxTypeSet4 + this._CtxInterTxType(txSz, eob) * 20 + TxSizeSqr[txSz] * 5, 4) : this._ReadSymbol(Av2CdfLayout.InterTxTypeLong + this._CtxInterTxType(txSz, eob) * 20 + TxSizeSqr[txSz] * 5, 4);
        if (set == TxSetWide64 || set == TxSetWide32) {
          this._txType = TxTypeInvLong[(this._isLongSideDct ? 1 : 0)][0][this._interTxType];
        } else if (set == TxSetHigh64 || set == TxSetHigh32) {
          this._txType = TxTypeInvLong[(this._isLongSideDct ? 1 : 0)][1][this._interTxType];
        } else if (set == TxSetInter1) {
          this._interTxTypeOffset = set == TxSetInter1 ? this._interTxType == 0 ? this._ReadSymbol(Av2CdfLayout.InterTxTypeIndexSet1 + this._CtxInterTxTypeOffset(txSz, eob) * 9, 8) : this._ReadSymbol(Av2CdfLayout.InterTxTypeOffsetSet1 + this._CtxInterTxTypeOffset(txSz, eob) * 9, 8) : this._interTxType == 0 ? this._ReadSymbol(Av2CdfLayout.InterTxTypeIndexSet2 + this._CtxInterTxTypeOffset(txSz, eob) * 9, 8) : this._ReadSymbol(Av2CdfLayout.InterTxTypeOffsetSet2 + this._CtxInterTxTypeOffset(txSz, eob) * 5, 4);
          this._txType = TxTypeInterInvSet1[this._interTxType * 8 + this._interTxTypeOffset];
        } else if (set == TxSetInter2) {
          this._interTxTypeOffset = set == TxSetInter1 ? this._interTxType == 0 ? this._ReadSymbol(Av2CdfLayout.InterTxTypeIndexSet1 + this._CtxInterTxTypeOffset(txSz, eob) * 9, 8) : this._ReadSymbol(Av2CdfLayout.InterTxTypeOffsetSet1 + this._CtxInterTxTypeOffset(txSz, eob) * 9, 8) : this._interTxType == 0 ? this._ReadSymbol(Av2CdfLayout.InterTxTypeIndexSet2 + this._CtxInterTxTypeOffset(txSz, eob) * 9, 8) : this._ReadSymbol(Av2CdfLayout.InterTxTypeOffsetSet2 + this._CtxInterTxTypeOffset(txSz, eob) * 5, 4);
          this._txType = TxTypeInterInvSet2[this._interTxType * 8 + this._interTxTypeOffset];
        } else if (set == TxSetDctIdtx) {
          this._txType = TxTypeInterInvSet3[this._interTxType];
        } else {
          this._txType = TxTypeInterInvSet4[this._interTxType];
        }
      } else {
        this._intraTxType = set == TxSetIntra1 ? this._ReadSymbol(Av2CdfLayout.IntraTxTypeSet1 + TxSizeSqr[txSz] * 8, 7) : set == TxSetIntra2 ? (this._ReadSymbolFlag(Av2CdfLayout.IntraTxTypeSet2 + TxSizeSqr[txSz] * 3) ? 1 : 0) : this._ReadSymbol(Av2CdfLayout.IntraTxTypeLong + TxSizeSqr[txSz] * 5, 4);
        if (set == TxSetWide64 || set == TxSetWide32) {
          this._txType = TxTypeInvLong[(this._isLongSideDct ? 1 : 0)][0][this._intraTxType];
        } else if (set == TxSetHigh64 || set == TxSetHigh32) {
          this._txType = TxTypeInvLong[(this._isLongSideDct ? 1 : 0)][1][this._intraTxType];
        } else {
          var sizeInfo = SizeClass[txSz];
          var intraDir = this._yMode;
          if (this._IsDirectionalMode(intraDir) != 0) {
            var pAngle = ModeToAngle[intraDir] + this._angleDeltaY * AngleStep + MrlIndexToDelta[this._mrlIndex];
            (intraDir, unusedAngle) = this._WideAngleMapping(intraDir, TxWidth[txSz], TxHeight[txSz], pAngle);
          }
          this._txType = MdIdxToType[sizeInfo][intraDir][this._intraTxType];
        }
      }
    } else {
      this._txType = DctDct;
    }
    var large = TxWidth[txSz] >= 8 && TxHeight[txSz] >= 8;
    if (!large) {
      eobLim = Ist4x4Height;
    } else if (txSz == Tx8x8 || this._txType == AdstAdst) {
      eobLim = Ist8x8HeightRed;
    } else {
      eobLim = Ist8x8Height;
    }
    if ((this._isInter ? this._enableInterIst && eob > 3 && this._txType == DctDct && TxWidth[txSz] >= 16 && TxHeight[txSz] >= 16 : this._enableIntraIst && eob != 1) && !(this._lossless != 0) && (this._txType == AdstAdst || this._txType == DctDct) && this._yMode != PaethPred && eob <= eobLim) {
      this._secTxType = this._ReadSymbol(Av2CdfLayout.SecTxType + (this._isInter ? 1 : 0) * 25 + TxSizeSqr[txSz] * 5, 4);
      if (this._secTxType != 0 && !this._isInter) {
        this._mostProbableStxSet = this._txType == AdstAdst && TxWidth[txSz] >= 8 && TxHeight[txSz] >= 8 ? this._ReadSymbol(Av2CdfLayout.MostProbableStxSetAdst, 4) : this._ReadSymbol(Av2CdfLayout.MostProbableStxSet, 7);
      }
    } else {
      this._secTxType = 0;
    }
    for (var i = 0; i < (TxWidth[txSz] >> 2); ++i) {
      for (var j = 0; j < (TxHeight[txSz] >> 2); ++j) {
        this._txTypes[y4 + j][x4 + i] = this._txType;
      }
    }
  }

  /// <summary>5.20.8.3, Get transform set function.</summary>
  private int _GetTxSet(int txSz, int plane) {
    var txSzSqr = TxSizeSqr[txSz];
    var txSzSqrUp = TxSizeSqrUp[txSz];
    if (txSzSqrUp > Tx32x32) {
      if (txSzSqr >= Tx32x32) {
        return TxSetDctonly;
      }
      return (TxWidth[txSz] > TxHeight[txSz]) ? TxSetWide64 : TxSetHigh64;
    }
    if (txSzSqrUp == Tx32x32 && txSzSqr != Tx32x32) {
      return (TxWidth[txSz] > TxHeight[txSz]) ? TxSetWide32 : TxSetHigh32;
    }
    if (!this._isInter && txSzSqrUp == Tx32x32) {
      return TxSetDctonly;
    }
    var reducedTxSet = plane == 0 ? this._reducedTxSet : (this._enableChromaDctonly ? 1 : 0);
    if (txSzSqrUp == Tx32x32 || reducedTxSet == 1) {
      return this._isInter ? TxSetDctIdtx : TxSetIntra2;
    } else if (reducedTxSet == 2) {
      return TxSetDctIdtx;
    } else if (reducedTxSet == 3) {
      return this._isInter ? TxSetDctIdtxIddct : TxSetIntra2;
    }
    if (this._isInter) {
      return (txSzSqr == Tx16x16) ? TxSetInter2 : TxSetInter1;
    }
    return TxSetIntra1;
  }

  /// <summary>5.20.8.4, Palette tokens syntax.</summary>
  private void _PaletteTokens() {
    var outerLim = 0;
    var innerLim = 0;
    var c = 0;
    var r = 0;
    var blockHeight = BlockHeight[this._miSize];
    var blockWidth = BlockWidth[this._miSize];
    var onscreenHeight = Math.Min(blockHeight, (this._miRows - this._miRow) * MiSize);
    var onscreenWidth = Math.Min(blockWidth, (this._miCols - this._miCol) * MiSize);
    if (this._planeStart == 0 && this._paletteSizeY != 0) {
      this._paletteDirection = false;
      if (blockWidth < 64 && blockHeight < 64) {
        this._paletteDirection = this._ReadLiteral(1) != 0;
      }
      var prevIdentityRow = PaletteRowFlagContexts - 1;
      if (this._paletteDirection) {
        outerLim = onscreenWidth;
        innerLim = onscreenHeight;
      } else {
        innerLim = onscreenWidth;
        outerLim = onscreenHeight;
      }
      for (var i = 0; i < outerLim; ++i) {
        this._identityRowY = this._ReadSymbol(Av2CdfLayout.IdentityRowY + prevIdentityRow * 4, 3);
        for (var j = 0; j < innerLim; ++j) {
          if (this._paletteDirection) {
            c = i;
            r = j;
          } else {
            r = i;
            c = j;
          }
          if (this._identityRowY == 2) {
            this._colorMapY[r][c] = this._paletteDirection ? this._colorMapY[r][c - 1] : this._colorMapY[r - 1][c];
          } else if (this._identityRowY == 1 && j > 0) {
            this._colorMapY[r][c] = this._paletteDirection ? this._colorMapY[r - 1][c] : this._colorMapY[r][c - 1];
          } else if (r == 0 && c == 0) {
            this._colorIndexMapY = this._ReadNonSymmetric(this._paletteSizeY);
            this._colorMapY[0][0] = this._colorIndexMapY;
          } else {
            this._GetPaletteColorContext(this._colorMapY, r, c, this._paletteSizeY);
            this._paletteColorIdxY = this._paletteSizeY == 2 ? (this._ReadSymbolFlag(Av2CdfLayout.PaletteSize2YColor + PaletteColorContext[this._colorContextHash] * 3) ? 1 : 0) : this._paletteSizeY == 3 ? this._ReadSymbol(Av2CdfLayout.PaletteSize3YColor + PaletteColorContext[this._colorContextHash] * 4, 3) : this._paletteSizeY == 4 ? this._ReadSymbol(Av2CdfLayout.PaletteSize4YColor + PaletteColorContext[this._colorContextHash] * 5, 4) : this._paletteSizeY == 5 ? this._ReadSymbol(Av2CdfLayout.PaletteSize5YColor + PaletteColorContext[this._colorContextHash] * 6, 5) : this._paletteSizeY == 6 ? this._ReadSymbol(Av2CdfLayout.PaletteSize6YColor + PaletteColorContext[this._colorContextHash] * 7, 6) : this._paletteSizeY == 7 ? this._ReadSymbol(Av2CdfLayout.PaletteSize7YColor + PaletteColorContext[this._colorContextHash] * 8, 7) : this._ReadSymbol(Av2CdfLayout.PaletteSize8YColor + PaletteColorContext[this._colorContextHash] * 9, 8);
            this._colorMapY[r][c] = this._colorOrder[this._paletteColorIdxY];
          }
        }
        prevIdentityRow = this._identityRowY;
      }
      for (var i = 0; i < onscreenHeight; ++i) {
        for (var j = onscreenWidth; j < blockWidth; ++j) {
          this._colorMapY[i][j] = this._colorMapY[i][onscreenWidth - 1];
        }
      }
      for (var i = onscreenHeight; i < blockHeight; ++i) {
        for (var j = 0; j < blockWidth; ++j) {
          this._colorMapY[i][j] = this._colorMapY[onscreenHeight - 1][j];
        }
      }
    }
  }

  /// <summary>5.20.8.5, Palette color context function.</summary>
  private void _GetPaletteColorContext(int[][] colorMap, int r, int c, int n) {
    for (var i = 0; i < PaletteColors; ++i) {
      this._getPaletteColorContextScores[i] = 0;
      this._colorOrder[i] = i;
    }
    if (c > 0) {
      var neighbor = colorMap[r][c - 1];
      this._getPaletteColorContextScores[neighbor] += 2;
    }
    if ((r > 0) && (c > 0)) {
      var neighbor = colorMap[r - 1][c - 1];
      this._getPaletteColorContextScores[neighbor] += 1;
    }
    if (r > 0) {
      var neighbor = colorMap[r - 1][c];
      this._getPaletteColorContextScores[neighbor] += 2;
    }
    for (var i = 0; i < PaletteNumNeighbors; ++i) {
      var maxScore = this._getPaletteColorContextScores[i];
      var maxIdx = i;
      for (var j = i + 1; j < n; ++j) {
        if (this._getPaletteColorContextScores[j] > maxScore) {
          maxScore = this._getPaletteColorContextScores[j];
          maxIdx = j;
        } else if (this._getPaletteColorContextScores[j] > 0 && this._getPaletteColorContextScores[j] == maxScore && c > 0 && j == colorMap[r][c - 1]) {
          maxScore = this._getPaletteColorContextScores[j];
          maxIdx = j;
        }
      }
      if (maxIdx != i) {
        maxScore = this._getPaletteColorContextScores[maxIdx];
        var maxColorOrder = this._colorOrder[maxIdx];
        for (var k = maxIdx; k > i; --k) {
          this._getPaletteColorContextScores[k] = this._getPaletteColorContextScores[k - 1];
          this._colorOrder[k] = this._colorOrder[k - 1];
        }
        this._getPaletteColorContextScores[i] = maxScore;
        this._colorOrder[i] = maxColorOrder;
      }
    }
    this._colorContextHash = 0;
    for (var i = 0; i < PaletteNumNeighbors; ++i) {
      this._colorContextHash += this._getPaletteColorContextScores[i] * PaletteColorHashMultipliers[i];
    }
  }

  /// <summary>5.20.9.1, Is inside function.</summary>
  private bool _IsInside(int candidateR, int candidateC) {
    return (candidateC >= this._miColStart && candidateC < this._miColEnd && candidateR >= this._miRowStart && candidateR < this._miRowEnd);
  }

  /// <summary>5.20.9.4, Clamp MV row function.</summary>
  private int _ClampMvRow(int mvec) {
    var bh4 = Num4x4BlocksHigh[this._miSize];
    var low = -(this._miRow + bh4) * MiSize * 8 - MvBorder;
    var high = (this._miRows - this._miRow) * MiSize * 8 + MvBorder;
    return Clip3(low, high, mvec);
  }

  /// <summary>5.20.9.5, Clamp MV col function.</summary>
  private int _ClampMvCol(int mvec) {
    var bw4 = Num4x4BlocksWide[this._miSize];
    var low = -(this._miCol + bw4) * MiSize * 8 - MvBorder;
    var high = (this._miCols - this._miCol) * MiSize * 8 + MvBorder;
    return Clip3(low, high, mvec);
  }

  /// <summary>5.20.9.6, Clear CDEF function.</summary>
  private void _ClearCdef(int r, int c) {
    this._cdefIdx[r][c] = -1;
    var num4x4 = Num4x4BlocksWide[this._sbSize];
    var cdefSize4 = Num4x4BlocksWide[Block64x64];
    var num64x64 = num4x4 / cdefSize4;
    for (var i = 0; i < num64x64; ++i) {
      for (var j = 0; j < num64x64; ++j) {
        this._cdefIdx[r + i * cdefSize4][c + j * cdefSize4] = -1;
      }
    }
  }

  /// <summary>5.20.10.1, Read CDEF syntax.</summary>
  private void _ReadCdef() {
    if ((this._skipFlag && !this._cdefOnSkipTxfmFrameEnable) || !this._cdefFrameEnable) {
      return;
    }
    var cdefSize4 = Num4x4BlocksWide[Block64x64];
    var cdefMask4 = ~(cdefSize4 - 1);
    var r = this._miRow & cdefMask4;
    var c = this._miCol & cdefMask4;
    if (this._cdefIdx[r][c] == -1) {
      if (this._cdefStrengths == 1) {
        this._cdefIdx[r][c] = 0;
      } else {
        this._cdefIndex0 = this._ReadSymbolFlag(Av2CdfLayout.CdefIndex0 + this._CtxCdefIndex0(cdefSize4, cdefMask4) * 3);
        if (this._cdefIndex0) {
          this._cdefIdx[r][c] = 0;
        } else if (this._cdefStrengths == 2) {
          this._cdefIdx[r][c] = 1;
        } else {
          this._cdefIndexMinus1 = this._cdefStrengths == 3 ? (this._ReadSymbolFlag(Av2CdfLayout.CdefIndexMinus1With3) ? 1 : 0) : this._cdefStrengths == 4 ? this._ReadSymbol(Av2CdfLayout.CdefIndexMinus1With4, 3) : this._cdefStrengths == 5 ? this._ReadSymbol(Av2CdfLayout.CdefIndexMinus1With5, 4) : this._cdefStrengths == 6 ? this._ReadSymbol(Av2CdfLayout.CdefIndexMinus1With6, 5) : this._cdefStrengths == 7 ? this._ReadSymbol(Av2CdfLayout.CdefIndexMinus1With7, 6) : this._ReadSymbol(Av2CdfLayout.CdefIndexMinus1With8, 7);
          this._cdefIdx[r][c] = this._cdefIndexMinus1 + 1;
        }
      }
      var w4 = Num4x4BlocksWide[this._miSize];
      var h4 = Num4x4BlocksHigh[this._miSize];
      for (var i = r; i < r + h4; i += cdefSize4) {
        for (var j = c; j < c + w4; j += cdefSize4) {
          this._cdefIdx[i][j] = this._cdefIdx[r][c];
        }
      }
    }
  }

  /// <summary>5.20.10.2, Read CCSO syntax.</summary>
  private void _ReadCcso() {
    if (!this._enableCcso) {
      return;
    }
    var shiftRow = this._ccsoLumaSizeLog2 - MiSizeLog2;
    var shiftCol = this._ccsoLumaSizeLog2 - MiSizeLog2;
    var blkH4 = 1 << shiftRow;
    var blkW4 = 1 << shiftCol;
    if (((this._miRow & (blkH4 - 1)) != 0) || ((this._miCol & (blkW4 - 1)) != 0)) {
      return;
    }
    for (var plane = 0; plane < this._numPlanes; ++plane) {
      if (this._ccsoPlanes[plane] != 0) {
        if (!(this._sbReuseCcso[plane] != 0)) {
          this._ccsoBlk = this._ReadSymbolFlag(Av2CdfLayout.CcsoBlk + plane * 12 + this._CtxCcsoBlk(plane, blkW4, shiftRow, shiftCol) * 3);
          this._ccsoBlks[plane][this._miRow >> shiftRow][this._miCol >> shiftCol] = (this._ccsoBlk ? 1 : 0);
        }
      }
    }
  }

  /// <summary>5.20.10.3, Read GDF syntax.</summary>
  private void _ReadGdf() {
    if (!this._gdfFrameEnable || !this._gdfPerBlock) {
      return;
    }
    var sbSize4 = Num4x4BlocksWide[this._sbSize];
    if (this._miRow % sbSize4 != 0 || this._miCol % sbSize4 != 0) {
      return;
    }
    var sbRow = this._miRow / sbSize4;
    var sbCol = this._miCol / sbSize4;
    var sbPerGdf = this._gdfBlkSize / BlockWidth[this._sbSize];
    if (sbCol % sbPerGdf != 0) {
      return;
    }
    if (sbRow % sbPerGdf != 0) {
      return;
    }
    this._useGdf = this._ReadSymbolFlag(Av2CdfLayout.UseGdf);
    this._gdfBlks[sbRow / sbPerGdf][sbCol / sbPerGdf] = (this._useGdf ? 1 : 0);
  }

  /// <summary>5.20.10.4, Read loop restoration syntax.</summary>
  private void _ReadLr(int row, int col, int bSize) {
    var w = Num4x4BlocksWide[bSize];
    var h = Num4x4BlocksHigh[bSize];
    for (var plane = this._planeStart; plane < this._planeEnd; ++plane) {
      if (this._frameRestorationType[plane] != RestoreNone) {
        var subX = (plane == 0) ? 0 : this._subsamplingX;
        var subY = (plane == 0) ? 0 : this._subsamplingY;
        var unitSize = this._loopRestorationSize[plane];
        var miCols = this._miColEnd - this._miColStart;
        var miRows = this._miRowEnd - this._miRowStart;
        var lrRowOffset = (this._miRowStart * MiSize >> subY) / unitSize;
        var lrColOffset = (this._miColStart * MiSize >> subX) / unitSize;
        var c = col - this._miColStart;
        var r = row - this._miRowStart;
        var unitRows = this._CountUnitsInFrame(unitSize, miRows * MiSize >> subY);
        var unitCols = this._CountUnitsInFrame(unitSize, miCols * MiSize >> subX);
        var unitRowStart = (r * (MiSize >> subY) + unitSize - 1) / unitSize;
        var unitRowEnd = Math.Min(unitRows, ((r + h) * (MiSize >> subY) + unitSize - 1) / unitSize);
        var unitColStart = (c * (MiSize >> subX) + unitSize - 1) / unitSize;
        var unitColEnd = Math.Min(unitCols, ((c + w) * (MiSize >> subX) + unitSize - 1) / unitSize);
        for (var unitRow = unitRowStart; unitRow < unitRowEnd; ++unitRow) {
          for (var unitCol = unitColStart; unitCol < unitColEnd; ++unitCol) {
            this._ReadLrUnit(plane, unitRow + lrRowOffset, unitCol + lrColOffset);
          }
        }
      }
    }
  }

  /// <summary>5.20.10.4, Read loop restoration syntax.</summary>
  private int _CountUnitsInFrame(int unitSize, int frameSize) {
    return Math.Max((frameSize + (unitSize >> 1)) / unitSize, 1);
  }

  /// <summary>5.20.10.5, Read loop restoration unit syntax.</summary>
  private void _ReadLrUnit(int plane, int unitRow, int unitCol) {
    var restorationType = 0;
    if (this._frameRestorationType[plane] == RestoreWienerNonsep) {
      this._useWienerNs = this._ReadSymbolFlag(Av2CdfLayout.UseWienerNs);
      restorationType = this._useWienerNs ? RestoreWienerNonsep : RestoreNone;
    } else if (this._frameRestorationType[plane] == RestorePcWiener) {
      this._usePcWiener = this._ReadSymbolFlag(Av2CdfLayout.UsePcWiener);
      restorationType = this._usePcWiener ? RestorePcWiener : RestoreNone;
    } else {
      restorationType = RestoreSwitchableTypes - 1;
      for (var tool = 0; tool < RestoreSwitchableTypes - 1; ++tool) {
        this._flexRestorationType = this._ReadSymbolFlag(Av2CdfLayout.FlexRestorationType + tool * 9 + plane * 3);
        if (this._flexRestorationType) {
          restorationType = tool;
          break;
        }
      }
    }
    this._lrType[plane][unitRow][unitCol] = restorationType;
    if (restorationType == RestoreWienerNonsep) {
      this._ReadWienernsFilter(plane, unitRow, unitCol, 0);
    }
  }

  /// <summary>5.20.10.6, Read Wiener NS syntax.</summary>
  private void _ReadWienernsFilter(int plane, int unitRow, int unitCol, int readFrameFilters) {
    var numRefFilters = 0;
    var predGroup = 0;
    var group = 0;
    var k = 0;
    var subset = 0;
    var numClasses = 1;
    if (this._frameFiltersOn[plane] != 0) {
      if (!(readFrameFilters != 0)) {
        return;
      }
      (numClasses, numRefFilters, _, _, _) = this._SearchFrameFilters(plane, -1);
      var nopcw = this._lrToolsDisable[0][RestorePcWiener];
      this._readWienernsFilterGroupCounts[0] = numClasses;
      this._readWienernsFilterGroupCounts[1] = numRefFilters;
      this._readWienernsFilterGroupCounts[2] = (plane > 0 || nopcw != 0) ? 0 : 64 - numClasses - numRefFilters;
      for (var i = 0; i < 3; ++i) {
        this._readWienernsFilterGroupHits[i] = 0;
      }
      this._readWienernsFilterGroupBase[0] = 0;
      for (var i = 1; i < 3; ++i) {
        this._readWienernsFilterGroupBase[i] = this._readWienernsFilterGroupBase[i - 1] + this._readWienernsFilterGroupCounts[i - 1];
      }
      for (var c = 0; c < numClasses; ++c) {
        this._readWienernsFilterGroupCounts[0] = c + 1;
        if (c == 0) {
          predGroup = (this._readWienernsFilterGroupCounts[1] > 2) ? 1 : this._PredictGroup(this._readWienernsFilterGroupCounts);
        } else {
          predGroup = this._PredictGroup(this._readWienernsFilterGroupHits);
        }
        var numZeros = 0;
        var altGroup = 0;
        for (var i = 0; i < 3; ++i) {
          if (i != predGroup) {
            if (this._readWienernsFilterGroupCounts[i] == 0) {
              numZeros += 1;
            } else {
              altGroup = i;
            }
          }
        }
        if (numZeros == 2) {
          this._useAltGroup = false;
        } else {
          this._useAltGroup = this._reader.ReadFlag();
        }
        if (this._useAltGroup) {
          if (numZeros == 1) {
            group = altGroup;
          } else {
            this._groupBit = this._reader.ReadFlag();
            group = predGroup <= (this._groupBit ? 1 : 0) ? (this._groupBit ? 1 : 0) + 1 : (this._groupBit ? 1 : 0);
          }
        } else {
          group = predGroup;
        }
        var n = this._readWienernsFilterGroupCounts[group];
        var reference = this._readWienernsFilterGroupBase[group] + (n >> 1);
        if (n == 1) {
          this._readWienernsFilterMatchIndices[c] = this._readWienernsFilterGroupBase[group];
        } else {
          this._readWienernsFilterMatchIndices[c] = this._DecodeSignedSubexpWithRef(this._readWienernsFilterGroupBase[group], this._readWienernsFilterGroupBase[group] + n, reference, 4);
        }
        ++this._readWienernsFilterGroupHits[group];
      }
    }
    for (var c = 0; c < numClasses; ++c) {
      if (readFrameFilters != 0) {
        this._mergedParam = this._reader.ReadFlag();
      } else {
        this._mergedParam = this._ReadLiteral(1) != 0;
      }
      this._readWienernsFilterMerged[c] = (this._mergedParam ? 1 : 0);
      if (readFrameFilters != 0) {
        this._readWienernsFilterRefBank[c] = 0;
      } else {
        for (k = 0; k < this._wienerNsBankSize[plane][c] - 1; ++k) {
          this._useBank = this._ReadLiteral(1) != 0;
          if (this._useBank) {
            break;
          }
        }
        this._readWienernsFilterRefBank[c] = (this._wienerNsPtr[plane][c] - k + LrBankSize) % LrBankSize;
      }
    }
    for (var c = 0; c < numClasses; ++c) {
      if (this._frameFiltersOn[plane] != 0) {
        this._FillFirstSlotOfBankWithFilterMatch(c, plane, this._readWienernsFilterMatchIndices[c]);
      }
      var nCoeffs = plane > 0 ? WienerNsChromaCoeffs : WienerNsLumaCoeffs;
      if (this._readWienernsFilterMerged[c] != 0) {
        if (this._wienerNsBankSize[plane][c] == 0) {
          this._wienerNsBankSize[plane][c] = 1;
        }
      } else {
        if (this._wienerNsBankSize[plane][c] < LrBankSize) {
          this._wienerNsPtr[plane][c] = this._wienerNsBankSize[plane][c];
          this._wienerNsBankSize[plane][c] += 1;
        } else {
          this._wienerNsPtr[plane][c] = (this._wienerNsPtr[plane][c] + 1) % LrBankSize;
        }
        var numSubsets = plane == 0 ? 4 : 3;
        for (subset = 0; subset < numSubsets - 1; ++subset) {
          if (readFrameFilters != 0) {
            this._wienerNsLength = this._reader.ReadFlag();
          } else {
            this._wienerNsLength = this._ReadSymbolFlag(Av2CdfLayout.WienerNsLength + Math.Min(plane, 1) * 3);
          }
          if (!this._wienerNsLength) {
            break;
          }
        }
        if (plane > 0 && subset > 0) {
          if (readFrameFilters != 0) {
            this._wienerNsUvSym = this._reader.ReadFlag();
          } else {
            this._wienerNsUvSym = this._ReadSymbolFlag(Av2CdfLayout.WienerNsUvSym);
          }
        } else {
          this._wienerNsUvSym = false;
        }
      }
      for (var j = 0; j < nCoeffs; ++j) {
        var min = WienerNsTapsMin[(plane != 0 ? 1 : 0)][j];
        k = WienerNsTapsK[(plane != 0 ? 1 : 0)][j];
        var v = this._refLrWienerNs[plane][c][this._readWienernsFilterRefBank[c]][j];
        if (!(this._readWienernsFilterMerged[c] != 0)) {
          if (WienerNsTapsPresent[(plane != 0 ? 1 : 0)][subset][j] != 0) {
            if (readFrameFilters != 0) {
              v = this._DecodeSignedSubexpWithRef(min, min + (1 << k), v, k - 3);
            } else {
              v = this._DecodeSigned4part(min, k, v);
            }
          } else {
            v = 0;
          }
        }
        if (readFrameFilters != 0) {
          this._frameLrWienerNs[plane][c][j] = v;
          if (!(this._readWienernsFilterMerged[c] != 0) && plane > 0 && j >= WienerNsShortCoeffs && this._wienerNsUvSym) {
            this._frameLrWienerNs[plane][c][j + 1] = v;
            ++j;
          }
        } else {
          (this._lrWienerNs[plane][unitRow][unitCol] ??= new int[WienerNsChromaCoeffs])[j] = v;
          if (!(this._readWienernsFilterMerged[c] != 0)) {
            this._refLrWienerNs[plane][c][this._wienerNsPtr[plane][c]][j] = v;
          }
          if (!(this._readWienernsFilterMerged[c] != 0) && plane > 0 && j >= WienerNsShortCoeffs && this._wienerNsUvSym) {
            (this._lrWienerNs[plane][unitRow][unitCol] ??= new int[WienerNsChromaCoeffs])[j + 1] = v;
            this._refLrWienerNs[plane][c][this._wienerNsPtr[plane][c]][j + 1] = v;
            ++j;
          }
        }
      }
    }
  }

  /// <summary>5.20.10.6, Read Wiener NS syntax.</summary>
  private int _DecodeSigned4part(int low, int k, int r) {
    var rOffset = r - low;
    var xOffset = this._DecodeUnsigned4part(k, rOffset);
    var x = xOffset + low;
    return x;
  }

  /// <summary>5.20.10.6, Read Wiener NS syntax.</summary>
  private int _DecodeUnsigned4part(int k, int r) {
    var offset = 0;
    var mx = 1 << k;
    var v = this._Decode4part(6 - k);
    if ((r << 1) <= mx) {
      offset = this._InverseRecenter(r, v);
    } else {
      offset = mx - 1 - this._InverseRecenter(mx - 1 - r, v);
    }
    return offset;
  }

  /// <summary>5.20.10.6, Read Wiener NS syntax.</summary>
  private int _Decode4part(int num) {
    this._wienerNsBase = this._ReadSymbol(Av2CdfLayout.WienerNsBase, 4);
    var bits = 2 - num + Math.Max(1, this._wienerNsBase);
    var offset = this._wienerNsBase == 0 ? 0 : (1 << bits);
    this._wienerNsRem = this._ReadLiteral(bits);
    return offset + this._wienerNsRem;
  }

  /// <summary>5.20.10.6, Read Wiener NS syntax.</summary>
  private void _FillFirstSlotOfBankWithFilterMatch(int c, int plane, int m) {
    var numClasses = 0;
    var numRefFilters = 0;
    var matchIdx = 0;
    var matchCls = 0;
    var matchPlane = 0;
    var v = 0;
    this._wienerNsPtr[plane][c] = 0;
    this._wienerNsBankSize[plane][c] = 1;
    (numClasses, numRefFilters, matchIdx, matchCls, matchPlane) = this._SearchFrameFilters(plane, m);
    for (var j = 0; j < ((plane > 0) ? WienerNsChromaCoeffs : WienerNsLumaCoeffs); ++j) {
      if (m == 0) {
        v = 0;
      } else if (m < numClasses) {
        var oldCls = m - 1;
        v = this._frameLrWienerNs[plane][oldCls][j];
      } else if (m < numClasses + numRefFilters) {
        v = this._refFrameLrWienerNs[matchIdx][matchPlane][matchCls][j];
      } else {
        v = this._GetTranslatedPcWiener(m - this._numFilterClasses - numRefFilters, j);
      }
      this._refLrWienerNs[plane][c][0][j] = v;
    }
  }

  /// <summary>5.20.10.6, Read Wiener NS syntax.</summary>
  private (int, int, int, int, int) _SearchFrameFilters(int plane, int target) {
    var checkPlane = 0;
    var nopcw = this._lrToolsDisable[0][RestorePcWiener];
    var minPcWiener = (plane > 0 || nopcw != 0) ? 0 : 16;
    var numClasses = (plane == 0) ? this._numFilterClasses : 1;
    var maxRefFilters = (nopcw != 0 ? 16 : 64) - numClasses - minPcWiener;
    var numRefFilters = 0;
    var numCheckPlanes = plane > 0 ? 2 : 1;
    var matchIdx = 0;
    var matchCls = 0;
    var matchPlane = plane;
    for (var reference = 0; reference < this._numTotalRefs; ++reference) {
      if (this._frameType != SwitchFrame && this._orderHints[reference] != RestrictedOh) {
        var idx = this._refFrameIdx[reference];
        for (var check = 0; check < numCheckPlanes; ++check) {
          if (check == 0) {
            checkPlane = plane;
          } else {
            checkPlane = plane == 1 ? 2 : 1;
          }
          if (this._refFrameFiltersOn[idx][checkPlane] != 0) {
            var numRefClasses = (plane == 0) ? this._refNumFilterClasses[idx] : 1;
            for (var i = 0; i < numRefClasses; ++i) {
              if (numRefFilters < maxRefFilters) {
                if (numRefFilters + numClasses == target) {
                  matchIdx = idx;
                  matchCls = i;
                  matchPlane = checkPlane;
                }
                numRefFilters += 1;
              }
            }
          }
        }
      }
    }
    return (numClasses, numRefFilters, matchIdx, matchCls, matchPlane);
  }

  /// <summary>5.20.10.6, Read Wiener NS syntax.</summary>
  private int _GetTranslatedPcWiener(int m, int j) {
    if (j >= 12) {
      return 0;
    }
    var filt = ShuffledIndex[m];
    var coeff = Round2Signed(PcWienerFilters[0][filt][j], PcWienerPrecBits - WienerNsPrecBits);
    var min = WienerNsTapsMin[0][j];
    var max = min + (1 << WienerNsTapsK[0][j]) - 1;
    return Clip3(min, max, coeff);
  }

  /// <summary>5.20.10.6, Read Wiener NS syntax.</summary>
  private int _PredictGroup(Span<int> counts) {
    var pred = 0;
    for (var i = 1; i <= 2; ++i) {
      if (counts[i] > counts[pred]) {
        pred = i;
      }
    }
    return pred;
  }
}
