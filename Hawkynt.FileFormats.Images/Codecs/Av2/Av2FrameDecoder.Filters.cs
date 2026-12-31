using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  /// <summary>7.16, Deblocking filter for TIP process.</summary>
  private void _DeblockTip() {
    var maxWidthPos = 0;
    var maxWidthNeg = 0;
    var tipSize = (this._enableTipRefinemv && this._tipInterpFilter == EighttapSharp) ? Block8x8 : Block16x16;
    for (var plane = 0; plane < this._numPlanes; ++plane) {
      var baseFilterLevel = this._baseQIdx;
      if (plane == 1) {
        baseFilterLevel += this._deltaQUAc + this._baseUVAcDeltaQ;
      } else if (plane == 2) {
        baseFilterLevel += this._deltaQVAc + this._baseUVAcDeltaQ;
      }
      var qThr = Round2(this._GetQ(baseFilterLevel, 0), QuantTableBits) >> 6;
      var qInd = Clip3(0, MaxSideTable - 1, baseFilterLevel - 24 * (this._bitDepth - 8));
      var side = Math.Max(SideThresholds[qInd] + (1 << (12 - this._bitDepth)), 0) >> (13 - this._bitDepth);
      var subX = plane == 0 ? 0 : this._subsamplingX;
      var subY = plane == 0 ? 0 : this._subsamplingY;
      var sw = BlockWidth[tipSize] >> subX;
      var sh = BlockHeight[tipSize] >> subY;
      var h = (this._miRows * MiSize >> subY);
      var w = (this._miCols * MiSize >> subX);
      for (var y = 0; y < h; y += 4) {
        for (var x = 0; x < w; x += sw) {
          if (x > 0) {
            var vertTileEdge = this._IsVertTileEdge(x, subX);
            (maxWidthPos, maxWidthNeg) = this._FilterMaximumWidth(plane, sw, vertTileEdge != 0);
            if (!this._disableLoopfiltersAcrossTiles || !(vertTileEdge != 0)) {
              var width = this._FilterChoice(x, y, plane, qThr, side, 1, 0, maxWidthNeg, maxWidthPos, MiSize);
              if (width > 0) {
                for (var i = 0; i < 4; ++i) {
                  this._SampleFiltering(x, y + i, plane, qThr, 1, 0, Math.Min(width, maxWidthNeg), Math.Min(width, maxWidthPos), 0, 0);
                }
              }
            }
          }
        }
      }
      for (var x = 0; x < w; x += 4) {
        for (var y = 0; y < h; y += sh) {
          if (y > 0) {
            var horzTileEdge = this._IsHorzTileEdge(y, subY);
            if (!this._disableLoopfiltersAcrossTiles || !(horzTileEdge != 0)) {
              var horz64Edge = ((y << subY) % 64) == 0;
              (maxWidthPos, maxWidthNeg) = this._FilterMaximumWidth(plane, sh, horz64Edge);
              var width = this._FilterChoice(x, y, plane, qThr, side, 0, 1, maxWidthNeg, maxWidthPos, MiSize);
              if (width > 0) {
                for (var i = 0; i < MiSize; ++i) {
                  this._SampleFiltering(x + i, y, plane, qThr, 0, 1, Math.Min(width, maxWidthNeg), Math.Min(width, maxWidthPos), 0, 0);
                }
              }
            }
          }
        }
      }
    }
  }

  /// <summary>7.17.1, General.</summary>
  private void _DeblockFrame() {
    for (var plane = 0; plane < this._numPlanes; ++plane) {
      for (var pass = 0; pass < 2; ++pass) {
        if (this._applyDeblockingFilter[plane == 0 ? pass : plane + 1] != 0) {
          var rowStep = (plane == 0) ? 1 : (1 << this._subsamplingY);
          var colStep = (plane == 0) ? 1 : (1 << this._subsamplingX);
          for (var row = 0; row < this._miRows; row += rowStep) {
            for (var col = 0; col < this._miCols; col += colStep) {
              this._DeblockingFilterEdge(plane, pass, row, col);
            }
          }
        }
      }
    }
  }

  /// <summary>7.17.2, Edge deblocking filter process.</summary>
  private void _DeblockingFilterEdge(int plane, int pass, int row, int col) {
    var currQ = 0;
    var currSide = 0;
    var prevQ = 0;
    var prevSide = 0;
    var filterSize = 0;
    var qThr = 0;
    var side = 0;
    var maxWidthPos = 0;
    var maxWidthNeg = 0;
    var sbShift = MiWidthLog2[this._sbSize];
    var sbX = col >> sbShift;
    var sbY = row >> sbShift;
    if (this._useBru && this._bruModes[sbY << sbShift][sbX << sbShift] != BruActive) {
      return;
    }
    var subX = plane > 0 ? this._subsamplingX : 0;
    var subY = plane > 0 ? this._subsamplingY : 0;
    var dx = pass == 0 ? 1 : 0;
    var dy = pass == 0 ? 0 : 1;
    var x = col * MiSize;
    var y = row * MiSize;
    var tileVertEdge = (pass == 0 && this._miColStartGrid[row][col] == col);
    var tileHorzEdge = (pass == 1 && this._miRowStartGrid[row][col] == row);
    var horz64Edge = (pass == 1 && (y % 64) == 0);
    var sbEdge = horz64Edge || tileVertEdge;
    if (this._disableLoopfiltersAcrossTiles && (tileVertEdge || tileHorzEdge)) {
      return;
    }
    if ((pass == 0 && x == 0) || (pass == 1 && y == 0)) {
      return;
    }
    var xP = x >> subX;
    var yP = y >> subY;
    var prevRow = row - (dy << subY);
    var prevCol = col - (dx << subX);
    var subPuColBase = this._subPuColBase[(plane > 0 ? 1 : 0)][row][col];
    var subPuRowBase = this._subPuRowBase[(plane > 0 ? 1 : 0)][row][col];
    var prevSubPuColBase = this._subPuColBase[(plane > 0 ? 1 : 0)][prevRow][prevCol];
    var prevSubPuRowBase = this._subPuRowBase[(plane > 0 ? 1 : 0)][prevRow][prevCol];
    var isSubPuEdge = this._allowDfSubPu && (subPuColBase != prevSubPuColBase || subPuRowBase != prevSubPuRowBase);
    var subPuSize = this._subPuSize[(plane > 0 ? 1 : 0)][row][col];
    var currLossless = this._losslessArray[(plane > 0) ? this._chromaSegmentIds[row][col] : this._segmentIds[row][col]];
    var prevLossless = this._losslessArray[(plane > 0) ? this._chromaSegmentIds[prevRow][prevCol] : this._segmentIds[prevRow][prevCol]];
    var edgeMiSize = this._miSizes[(plane > 0 ? 1 : 0)][row][col];
    var baseRow = this._miRowBase[(plane > 0 ? 1 : 0)][row][col];
    var baseCol = this._miColBase[(plane > 0 ? 1 : 0)][row][col];
    var baseY = (baseRow * MiSize) >> subY;
    var baseX = (baseCol * MiSize) >> subX;
    var txSz = this._deblockingTxSizes[plane][row >> subY][col >> subX];
    var prevSubPuSize = this._subPuSize[(plane > 0 ? 1 : 0)][prevRow][prevCol];
    var prevTxSz = this._deblockingTxSizes[plane][prevRow >> subY][prevCol >> subX];
    var txColBase = this._txColBase[plane][row >> subY][col >> subX];
    var txRowBase = this._txRowBase[plane][row >> subY][col >> subX];
    var prevTxColBase = this._txColBase[plane][prevRow >> subY][prevCol >> subX];
    var prevTxRowBase = this._txRowBase[plane][prevRow >> subY][prevCol >> subX];
    if (plane > 0) {
      row = baseRow + Num4x4BlocksHigh[edgeMiSize] - 1;
      col = baseCol + Num4x4BlocksWide[edgeMiSize] - 1;
    }
    var skip = this._skips[row][col];
    if (plane > 0) {
      if (this._regionTypes[row][col] == IntraRegion || (this._frameIsIntra && this._enableSdp)) {
        skip = 0;
      }
    }
    var xR = xP - baseX;
    var yR = yP - baseY;
    var isBlockEdge = (pass == 0 && xR == 0) || (pass == 1 && yR == 0);
    var isTxEdge = txColBase != prevTxColBase || txRowBase != prevTxRowBase;
    if (isSubPuEdge) {
      var result1 = this._FiltMaxSize(pass, isTxEdge, txSz, subPuSize);
      txSz = result1.Item1;
      isSubPuEdge = result1.Item2 != 0;
      (prevTxSz, _) = this._FiltMaxSize(pass, isTxEdge, prevTxSz, prevSubPuSize);
      if (isBlockEdge) {
        isSubPuEdge = false;
      }
    }
    (currQ, currSide) = this._AdaptiveFilterStrength(row, col, plane, pass);
    (prevQ, prevSide) = this._AdaptiveFilterStrength(prevRow, prevCol, plane, pass);
    if (!isTxEdge && !isSubPuEdge) {
      return;
    }
    if (!(currQ != 0 && currSide != 0) && !(prevQ != 0 && prevSide != 0)) {
      return;
    }
    if (!(isBlockEdge || !(skip != 0) || isSubPuEdge)) {
      return;
    }
    if (pass == 0) {
      filterSize = Math.Min(TxWidth[prevTxSz], TxWidth[txSz]);
    } else {
      filterSize = Math.Min(TxHeight[prevTxSz], TxHeight[txSz]);
    }
    var planeWidth = this._miCols * MiSize >> subX;
    var planeHeight = this._miRows * MiSize >> subY;
    if (plane == 0) {
      if (xP + dx * 16 > planeWidth || yP + dy * 16 > planeHeight) {
        filterSize = Math.Min(filterSize, 16);
      }
    } else {
      if (xP + dx * 8 > planeWidth || yP + dy * 8 > planeHeight) {
        filterSize = Math.Min(filterSize, 8);
      }
    }
    if (currQ != 0 && prevQ != 0) {
      qThr = (currQ + prevQ + 1) >> 1;
    } else {
      qThr = Math.Max(currQ, prevQ);
    }
    if (currSide != 0 && prevSide != 0) {
      side = (currSide + prevSide + 1) >> 1;
    } else {
      side = Math.Max(currSide, prevSide);
    }
    if (isSubPuEdge && !isTxEdge) {
      qThr = qThr >> 3;
      side = side >> 3;
    }
    if (prevLossless != 0 && currLossless != 0) {
      return;
    }
    (maxWidthPos, maxWidthNeg) = this._FilterMaximumWidth(plane, filterSize, sbEdge);
    var width = this._FilterChoice(xP, yP, plane, qThr, side, dx, dy, maxWidthNeg, maxWidthPos, MiSize);
    if (width == 0) {
      return;
    }
    for (var i = 0; i < MiSize; ++i) {
      this._SampleFiltering(xP + dy * i, yP + dx * i, plane, qThr, dx, dy, Math.Min(width, maxWidthNeg), Math.Min(width, maxWidthPos), prevLossless, currLossless);
    }
  }

  /// <summary>7.17.3, Filter maximum width process.</summary>
  private (int, int) _FilterMaximumWidth(int plane, int filterSize, bool sbEdge) {
    var maxWidthPos = 0;
    var maxWidthNeg = 0;
    if (filterSize <= 4) {
      maxWidthPos = 1;
    } else if (filterSize == 8) {
      maxWidthPos = 3;
    } else if (filterSize == 16) {
      maxWidthPos = plane != 0 ? 4 : 6;
    } else {
      maxWidthPos = plane != 0 ? 4 : 8;
    }
    if (sbEdge) {
      maxWidthNeg = Math.Min(maxWidthPos, plane != 0 ? 2 : 6);
    } else {
      maxWidthNeg = maxWidthPos;
    }
    return (maxWidthPos, maxWidthNeg);
  }

  /// <summary>7.17.5, Adaptive filter strength process.</summary>
  private (int, int) _AdaptiveFilterStrength(int row, int col, int plane, int pass) {
    var segment = plane == 0 ? this._segmentIds[row][col] : this._chromaSegmentIds[row][col];
    var qindex = plane == 0 ? this._lumaQIndex[row][col] : this._chromaQIndex[row][col];
    var lvl = this._AdaptiveFilterStrengthSelection(qindex, segment, plane, pass);
    var qThr = Round2(this._GetQ(lvl, 0), QuantTableBits) >> 6;
    var qInd = Clip3(0, MaxSideTable - 1, lvl - 24 * (this._bitDepth - 8));
    var side = Math.Max(SideThresholds[qInd] + (1 << (12 - this._bitDepth)), 0) >> (13 - this._bitDepth);
    return (qThr, side);
  }

  /// <summary>7.17.6, Adaptive filter strength selection process.</summary>
  private int _AdaptiveFilterStrengthSelection(int qindex, int segment, int plane, int pass) {
    var delta = 0;
    var i = plane == 0 ? pass : plane + 1;
    this._currentQIndex = qindex;
    var qindex2 = this._GetQindex(0, segment);
    if (plane == 1) {
      delta = this._deltaQUAc + this._baseUVAcDeltaQ;
    } else if (plane == 2) {
      delta = this._deltaQVAc + this._baseUVAcDeltaQ;
    } else {
      delta = 0;
    }
    var qc = this._QClamped(qindex2, delta);
    var lvlSeg = qc + DfDeltaScale * this._dfDeltaQ[i];
    return lvlSeg;
  }

  /// <summary>7.17.7.1, General.</summary>
  private void _SampleFiltering(int x, int y, int plane, int qThr, int dx, int dy, int maxWidthNeg, int maxWidthPos, int prevLossless, int currLossless) {
    var width = Math.Max(maxWidthNeg, maxWidthPos);
    int q0 = this._currFrame[plane][y][x];
    int q1 = this._currFrame[plane][y + dy][x + dx];
    int p0 = this._currFrame[plane][y - dy][x - dx];
    int p1 = this._currFrame[plane][y - dy * 2][x - dx * 2];
    var qThrClamp = qThr * QThreshMults[width - 1];
    var deltaM2 = p1 - q1 + 3 * (q0 - p0);
    deltaM2 *= 4;
    deltaM2 = Clip3(-qThrClamp, qThrClamp, deltaM2);
    var deltaM2Neg = deltaM2 * WMult[maxWidthNeg - 1];
    var deltaM2Pos = deltaM2 * WMult[maxWidthPos - 1];
    for (var i = 0; i < width; ++i) {
      var diffNeg = Round2(deltaM2Neg * (maxWidthNeg - i), 3 + DfShift);
      var diffPos = Round2(deltaM2Pos * (maxWidthPos - i), 3 + DfShift);
      var qy = y + i * dy;
      var qx = x + i * dx;
      if (!(currLossless != 0)) {
        this._currFrame[plane][qy][qx] = (ushort)this._Clip1(this._currFrame[plane][qy][qx] - diffPos);
      }
      if (i < maxWidthNeg && !(prevLossless != 0)) {
        var pi = -i - 1;
        var py = y + pi * dy;
        var px = x + pi * dx;
        this._currFrame[plane][py][px] = (ushort)this._Clip1(this._currFrame[plane][py][px] + diffNeg);
      }
    }
  }

  /// <summary>7.17.7.2, Filter choice process.</summary>
  private int _FilterChoice(int x, int y, int plane, int qThr, int sideThr, int dx, int dy, int maxWidthNeg, int maxWidthPos, int count) {
    var derivS = 0;
    var derivT = 0;
    if (qThr == 0 || sideThr == 0) {
      return 0;
    }
    var maxSamplesPos = Clip3(3, 8, maxWidthPos + 1);
    var maxSamplesNeg = Clip3(3, 8, maxWidthNeg + 1);
    var x2 = x + (count - 1) * dy;
    var y2 = y + (count - 1) * dx;
    for (var dist = 0; dist < maxSamplesPos; ++dist) {
      this._filterChoiceS[dist + 16] = this._currFrame[plane][y + dist * dy][x + dist * dx];
      this._filterChoiceT[dist + 16] = this._currFrame[plane][y2 + dist * dy][x2 + dist * dx];
    }
    for (var dist = 0; dist < maxSamplesNeg; ++dist) {
      this._filterChoiceS[(-dist - 1) + 16] = this._currFrame[plane][y - (dist + 1) * dy][x - (dist + 1) * dx];
      this._filterChoiceT[(-dist - 1) + 16] = this._currFrame[plane][y2 - (dist + 1) * dy][x2 - (dist + 1) * dx];
    }
    for (var dist = -2; dist < 2; ++dist) {
      var p0 = this._filterChoiceS[(dist - 1) + 16];
      var q0 = this._filterChoiceS[dist + 16];
      var q1 = this._filterChoiceS[(dist + 1) + 16];
      derivS = Math.Abs(p0 - (q0 << 1) + q1);
      p0 = this._filterChoiceT[(dist - 1) + 16];
      q0 = this._filterChoiceT[dist + 16];
      q1 = this._filterChoiceT[(dist + 1) + 16];
      derivT = Math.Abs(p0 - (q0 << 1) + q1);
      this._filterChoiceSecondDeriv[dist + 16] = (derivS + derivT + 1) >> 1;
    }
    if (this._filterChoiceSecondDeriv[(-2) + 16] > sideThr || this._filterChoiceSecondDeriv[1 + 16] > sideThr) {
      return 0;
    }
    if (maxWidthPos == 1) {
      return 1;
    }
    var sideThr2 = sideThr >> 2;
    if (this._filterChoiceSecondDeriv[(-2) + 16] > sideThr2 || this._filterChoiceSecondDeriv[1 + 16] > sideThr2) {
      return 1;
    }
    if (this._filterChoiceSecondDeriv[(-1) + 16] + this._filterChoiceSecondDeriv[0 + 16] > qThr * 4) {
      return 1;
    }
    var sideThr3 = sideThr >> 3;
    if (this._filterChoiceSecondDeriv[(-2) + 16] > sideThr3 || this._filterChoiceSecondDeriv[1 + 16] > sideThr3) {
      return 2;
    }
    if (this._filterChoiceSecondDeriv[(-1) + 16] + this._filterChoiceSecondDeriv[0 + 16] > qThr * 3) {
      return 2;
    }
    var endThr = (sideThr * 3) >> 4;
    if (maxWidthNeg > 2) {
      derivS = Math.Abs(this._filterChoiceS[(-1) + 16] - this._filterChoiceS[(-4) + 16] - 3 * (this._filterChoiceS[(-1) + 16] - this._filterChoiceS[(-2) + 16]));
      derivT = Math.Abs(this._filterChoiceT[(-1) + 16] - this._filterChoiceT[(-4) + 16] - 3 * (this._filterChoiceT[(-1) + 16] - this._filterChoiceT[(-2) + 16]));
      if (((derivS + derivT + 1) >> 1) > endThr) {
        return 2;
      }
    }
    derivS = Math.Abs(this._filterChoiceS[0 + 16] - this._filterChoiceS[3 + 16] - 3 * (this._filterChoiceS[0 + 16] - this._filterChoiceS[1 + 16]));
    derivT = Math.Abs(this._filterChoiceT[0 + 16] - this._filterChoiceT[3 + 16] - 3 * (this._filterChoiceT[0 + 16] - this._filterChoiceT[1 + 16]));
    if (((derivS + derivT + 1) >> 1) > endThr) {
      return 2;
    }
    if (maxWidthPos == 3) {
      return 3;
    }
    var transition = (this._filterChoiceSecondDeriv[(-1) + 16] + this._filterChoiceSecondDeriv[0 + 16]) << 4;
    var prevDist = 3;
    for (var dist = 4; dist <= maxWidthPos; dist += 2) {
      var qThr4 = qThr * QFirst[dist - 4];
      var endThr4 = (sideThr * dist) >> 4;
      if (transition > qThr4) {
        return prevDist;
      }
      var dist2 = Math.Min(7, dist);
      if (maxWidthNeg >= dist2) {
        derivS = Math.Abs(this._filterChoiceS[(-1) + 16] - this._filterChoiceS[(-dist2 - 1) + 16] - dist2 * (this._filterChoiceS[(-1) + 16] - this._filterChoiceS[(-2) + 16]));
        derivT = Math.Abs(this._filterChoiceT[(-1) + 16] - this._filterChoiceT[(-dist2 - 1) + 16] - dist2 * (this._filterChoiceT[(-1) + 16] - this._filterChoiceT[(-2) + 16]));
        if (((derivS + derivT + 1) >> 1) > endThr4) {
          return prevDist;
        }
      }
      derivS = Math.Abs(this._filterChoiceS[0 + 16] - this._filterChoiceS[dist2 + 16] - dist2 * (this._filterChoiceS[0 + 16] - this._filterChoiceS[1 + 16]));
      derivT = Math.Abs(this._filterChoiceT[0 + 16] - this._filterChoiceT[dist2 + 16] - dist2 * (this._filterChoiceT[0 + 16] - this._filterChoiceT[1 + 16]));
      if (((derivS + derivT + 1) >> 1) > endThr4) {
        return prevDist;
      }
      prevDist = dist;
    }
    return maxWidthPos;
  }

  /// <summary>7.18, CDEF process.</summary>
  private void _CdefFrame() {
    var step4 = Num4x4BlocksWide[Block8x8];
    var cdefSize4 = Num4x4BlocksWide[Block64x64];
    var cdefMask4 = ~(cdefSize4 - 1);
    for (var r = 0; r < this._miRows; r += step4) {
      for (var c = 0; c < this._miCols; c += step4) {
        var baseR = r & cdefMask4;
        var baseC = c & cdefMask4;
        var idx = this._cdefIdx[baseR][baseC];
        this._CdefBlock(r, c, idx);
      }
    }
  }

  /// <summary>7.18.1, CDEF block process.</summary>
  private void _CdefBlock(int r, int c, int idx) {
    var skip = 0;
    var yDir = 0;
    var variance = 0;
    var startY = r * MiSize;
    var endY = startY + MiSize * 2;
    var startX = c * MiSize;
    var endX = startX + MiSize * 2;
    for (var y = startY; y < endY; ++y) {
      for (var x = startX; x < endX; ++x) {
        this._cdefFrame[0][y][x] = this._currFrame[0][y][x];
      }
    }
    if (this._numPlanes > 1) {
      startY >>= this._subsamplingY;
      endY >>= this._subsamplingY;
      startX >>= this._subsamplingX;
      endX >>= this._subsamplingX;
      for (var y = startY; y < endY; ++y) {
        for (var x = startX; x < endX; ++x) {
          this._cdefFrame[1][y][x] = this._currFrame[1][y][x];
          this._cdefFrame[2][y][x] = this._currFrame[2][y][x];
        }
      }
    }
    if (idx == -1) {
      return;
    }
    var coeffShift = this._bitDepth - 8;
    if (!this._cdefOnSkipTxfmFrameEnable) {
      skip = (this._skips[r][c] != 0 && this._skips[r + 1][c] != 0 && this._skips[r][c + 1] != 0 && this._skips[r + 1][c + 1] != 0 ? 1 : 0);
    } else {
      skip = 0;
    }
    var skipChroma = 0;
    for (var i = 0; i < 2; ++i) {
      for (var j = 0; j < 2; ++j) {
        var s = this._segmentIds[r + i][c + j];
        skip = skip | this._losslessArray[s];
        if (this._numPlanes > 1) {
          s = this._chromaSegmentIds[r + i][c + j];
          skipChroma = skipChroma | this._losslessArray[s];
        }
      }
    }
    if (skip != 0) {
      return;
    }
    (yDir, variance) = this._CdefDirection(r, c);
    var priStr = this._cdefYPriStrength[idx] << coeffShift;
    var secStr = this._cdefYSecStrength[idx] << coeffShift;
    var dir = (priStr == 0) ? 0 : yDir;
    var varStr = ((variance >> 6) != 0) ? Math.Min(FloorLog2(variance >> 6), 12) : 0;
    priStr = (variance != 0 ? (priStr * (4 + varStr) + 8) >> 4 : 0);
    var damping = this._cdefDamping + coeffShift;
    this._CdefFilter(0, r, c, priStr, secStr, damping, dir);
    if (this._numPlanes == 1 || skipChroma != 0) {
      return;
    }
    priStr = this._cdefUvPriStrength[idx] << coeffShift;
    secStr = this._cdefUvSecStrength[idx] << coeffShift;
    dir = (priStr == 0) ? 0 : CdefUvDir[this._subsamplingX][this._subsamplingY][yDir];
    damping = this._cdefDamping + coeffShift - 1;
    this._CdefFilter(1, r, c, priStr, secStr, damping, dir);
    this._CdefFilter(2, r, c, priStr, secStr, damping, dir);
  }

  /// <summary>7.18.2, CDEF direction process.</summary>
  private (int, int) _CdefDirection(int r, int c) {
    for (var i = 0; i < 8; ++i) {
      this._cdefDirectionCost[i] = 0;
      for (var j = 0; j < 15; ++j) {
        this._cdefDirectionPartial[i][j] = 0;
      }
    }
    var bestCost = 0;
    var yDir = 0;
    var x0 = c << MiSizeLog2;
    var y0 = r << MiSizeLog2;
    for (var i = 0; i < 8; ++i) {
      for (var j = 0; j < 8; ++j) {
        var x = (this._currFrame[0][y0 + i][x0 + j] >> (this._bitDepth - 8)) - 128;
        this._cdefDirectionPartial[0][i + j] += x;
        this._cdefDirectionPartial[1][i + j / 2] += x;
        this._cdefDirectionPartial[2][i] += x;
        this._cdefDirectionPartial[3][3 + i - j / 2] += x;
        this._cdefDirectionPartial[4][7 + i - j] += x;
        this._cdefDirectionPartial[5][3 - i / 2 + j] += x;
        this._cdefDirectionPartial[6][j] += x;
        this._cdefDirectionPartial[7][i / 2 + j] += x;
      }
    }
    for (var i = 0; i < 8; ++i) {
      this._cdefDirectionCost[2] += this._cdefDirectionPartial[2][i] * this._cdefDirectionPartial[2][i];
      this._cdefDirectionCost[6] += this._cdefDirectionPartial[6][i] * this._cdefDirectionPartial[6][i];
    }
    this._cdefDirectionCost[2] *= DivTable[8];
    this._cdefDirectionCost[6] *= DivTable[8];
    for (var i = 0; i < 7; ++i) {
      this._cdefDirectionCost[0] += (this._cdefDirectionPartial[0][i] * this._cdefDirectionPartial[0][i] + this._cdefDirectionPartial[0][14 - i] * this._cdefDirectionPartial[0][14 - i]) * DivTable[i + 1];
      this._cdefDirectionCost[4] += (this._cdefDirectionPartial[4][i] * this._cdefDirectionPartial[4][i] + this._cdefDirectionPartial[4][14 - i] * this._cdefDirectionPartial[4][14 - i]) * DivTable[i + 1];
    }
    this._cdefDirectionCost[0] += this._cdefDirectionPartial[0][7] * this._cdefDirectionPartial[0][7] * DivTable[8];
    this._cdefDirectionCost[4] += this._cdefDirectionPartial[4][7] * this._cdefDirectionPartial[4][7] * DivTable[8];
    for (var i = 1; i < 8; i += 2) {
      for (var j = 0; j < 4 + 1; ++j) {
        this._cdefDirectionCost[i] += this._cdefDirectionPartial[i][3 + j] * this._cdefDirectionPartial[i][3 + j];
      }
      this._cdefDirectionCost[i] *= DivTable[8];
      for (var j = 0; j < 4 - 1; ++j) {
        this._cdefDirectionCost[i] += (this._cdefDirectionPartial[i][j] * this._cdefDirectionPartial[i][j] + this._cdefDirectionPartial[i][10 - j] * this._cdefDirectionPartial[i][10 - j]) * DivTable[2 * j + 2];
      }
    }
    for (var i = 0; i < 8; ++i) {
      if (this._cdefDirectionCost[i] > bestCost) {
        bestCost = this._cdefDirectionCost[i];
        yDir = i;
      }
    }
    var varValue = (bestCost - this._cdefDirectionCost[(yDir + 4) & 7]) >> 10;
    return (yDir, varValue);
  }

  private void _CcsoFrame() {
    for (var plane = 0; plane < this._numPlanes; ++plane) {
      if (this._ccsoPlanes[plane] != 0) {
        this._CcsoFilter(plane);
      }
    }
  }

  /// <summary>7.19.1, Apply CCSO filter process.</summary>
  private void _CcsoFilter(int plane) {
    var subX = 0;
    var subY = 0;
    var miColStart = 0;
    var miColEnd = 0;
    var miRowStart = 0;
    var miRowEnd = 0;
    var cls0 = 0;
    var cls1 = 0;
    if (plane == 0) {
      subX = 0;
      subY = 0;
    } else {
      subX = this._subsamplingX;
      subY = this._subsamplingY;
    }
    var shiftY = this._ccsoLumaSizeLog2 - subY;
    var shiftX = this._ccsoLumaSizeLog2 - subX;
    var blkH = 1 << shiftY;
    var blkW = 1 << shiftX;
    var planeWidth = this._miCols * MiSize >> subX;
    var planeHeight = this._miRows * MiSize >> subY;
    var maxBandLog2 = this._ccsoMaxBandLog2[plane];
    var extFilter = this._ccsoExtFilter[plane];
    var quantStep = CCSOQuantSz[this._ccsoScaleIdx[plane]][this._ccsoQuantIdx[plane]];
    var dy = CcsoPos[extFilter][0];
    var dx = CcsoPos[extFilter][1];
    for (var y = 0; y < planeHeight; y += blkH) {
      for (var x = 0; x < planeWidth; x += blkW) {
        var unitRow = y >> shiftY;
        var unitCol = x >> shiftX;
        var useCcso = this._ccsoBlks[plane][unitRow][unitCol];
        var sbBlkW = BlockWidth[this._sbSize] >> subX;
        var sbBlkH = BlockHeight[this._sbSize] >> subY;
        for (var y2 = y; y2 < Math.Min(planeHeight, y + blkH); y2 += sbBlkH) {
          for (var x2 = x; x2 < Math.Min(planeWidth, x + blkW); x2 += sbBlkW) {
            if (useCcso != 0 && this._bruModes[y2 >> (MiSizeLog2 - subY)][x2 >> (MiSizeLog2 - subX)] == BruActive) {
              var shift = this._bitDepth - maxBandLog2;
              for (var y3 = y2; y3 < Math.Min(planeHeight, y2 + sbBlkH); ++y3) {
                for (var x3 = x2; x3 < Math.Min(planeWidth, x2 + sbBlkW); ++x3) {
                  var yLuma = y3 << subY;
                  var xLuma = x3 << subX;
                  var row = yLuma >> MiSizeLog2;
                  var col = xLuma >> MiSizeLog2;
                  var s = (plane > 0) ? this._chromaSegmentIds[row][col] : this._segmentIds[row][col];
                  if (!(this._losslessArray[s] != 0)) {
                    if (this._disableLoopfiltersAcrossTiles) {
                      miColStart = this._miColStartGrid[row][col];
                      miColEnd = this._miColEndGrid[row][col];
                      miRowStart = this._miRowStartGrid[row][col];
                      miRowEnd = this._miRowEndGrid[row][col];
                    } else {
                      miColStart = 0;
                      miRowStart = 0;
                      miColEnd = this._miCols;
                      miRowEnd = this._miRows;
                    }
                    this._lumaStartX = miColStart * MiSize;
                    this._lumaStartY = miRowStart * MiSize;
                    this._lumaEndX = miColEnd * MiSize - 1;
                    this._lumaEndY = miRowEnd * MiSize - 1;
                    var c = this._GetCcsoLuma(xLuma, yLuma);
                    var band = c >> shift;
                    if (this._ccsoBoOnly[plane] != 0) {
                      cls0 = 0;
                      cls1 = 0;
                    } else {
                      cls0 = this._CcsoScore(this._GetCcsoLuma(xLuma + dx, yLuma + dy) - c, quantStep, this._ccsoEdgeClf[plane]);
                      cls1 = this._CcsoScore(this._GetCcsoLuma(xLuma - dx, yLuma - dy) - c, quantStep, this._ccsoEdgeClf[plane]);
                    }
                    this._cdefFrame[plane][y3][x3] = (ushort)this._Clip1(this._cdefFrame[plane][y3][x3] + this._ccsoFilterOffset[plane][band][cls0][cls1]);
                  }
                }
              }
            }
          }
        }
      }
    }
  }

  /// <summary>7.20.1, Loop restore block process.</summary>
  private void _LoopRestoreBlock(int plane, int row, int col) {
    var refDstIdx = 0;
    var unitSize = this._frameRestorationType[plane] == RestoreNone ? RestorationTilesizeMax : this._loopRestorationSize[plane];
    var subX = plane > 0 ? this._subsamplingX : 0;
    var subY = plane > 0 ? this._subsamplingY : 0;
    if (plane == 0 && this._losslessArray[this._segmentIds[row][col]] != 0) {
      return;
    }
    if (plane > 0 && this._losslessArray[this._chromaSegmentIds[row][col]] != 0) {
      return;
    }
    var x = col * MiSize >> subX;
    var y = row * MiSize >> subY;
    this._miColStart = this._miColStartGrid[row][col];
    this._miColEnd = this._miColEndGrid[row][col];
    this._miRowStart = this._miRowStartGrid[row][col];
    this._miRowEnd = this._miRowEndGrid[row][col];
    var lrRowOffset = (this._miRowStart * MiSize >> subY) / unitSize;
    var lrColOffset = (this._miColStart * MiSize >> subX) / unitSize;
    var sbShift = MiWidthLog2[this._sbSize];
    var stripeRow = Math.Min(this._miRowEnd - 1, ((row + 2) >> 4) << 4);
    if (this._useBru && this._bruModes[(stripeRow >> sbShift) << sbShift][(col >> sbShift) << sbShift] != BruActive) {
      return;
    }
    col = col - this._miColStart;
    row = row - this._miRowStart;
    var miCols = this._miColEnd - this._miColStart;
    var miRows = this._miRowEnd - this._miRowStart;
    var lumaY = row * MiSize;
    var stripeNum = (lumaY + 8) / 64;
    var unitRows = this._CountUnitsInFrame(unitSize, miRows * MiSize >> subY);
    var unitCols = this._CountUnitsInFrame(unitSize, miCols * MiSize >> subX);
    var unitRow = lrRowOffset + Math.Min(unitRows - 1, ((row * MiSize + 8) >> subY) / unitSize);
    var unitCol = lrColOffset + Math.Min(unitCols - 1, (col * MiSize >> subX) / unitSize);
    var w = MiSize >> subX;
    var h = MiSize >> subY;
    var unclippedStripeStartY = this._miRowStart * MiSize + stripeNum * 64 - 8;
    var unclippedStripeEndY = unclippedStripeStartY + 64;
    if (this._disableLoopfiltersAcrossTiles) {
      this._lumaStartX = this._miColStart * MiSize;
      this._lumaEndX = this._miColEnd * MiSize - 1;
      this._lumaStartY = this._miRowStart * MiSize;
      this._lumaEndY = this._miRowEnd * MiSize - 1;
    } else {
      this._lumaStartX = 0;
      this._lumaEndX = this._miCols * MiSize - 1;
      this._lumaStartY = 0;
      this._lumaEndY = this._miRows * MiSize - 1;
    }
    this._lumaStripeStartY = Math.Max(this._lumaStartY, unclippedStripeStartY);
    this._lumaStripeEndY = Math.Min(this._lumaEndY, unclippedStripeEndY - 1);
    this._PrepareWindows(plane, x, unclippedStripeStartY);
    var rType = this._frameRestorationType[plane] == RestoreNone ? RestoreNone : this._lrType[plane][unitRow][unitCol];
    if (rType == RestoreWienerNonsep) {
      if (this._frameFiltersOn[plane] != 0 && plane == 0 && this._numFilterClasses > 1) {
        this._PcWienerFilter(x, y, w, h, 1);
      }
      this._WienerNsFilter(plane, unitRow, unitCol, x, y, w, h);
    } else if (rType == RestorePcWiener) {
      this._PcWienerFilter(x, y, w, h, 0);
    }
    if (plane == 0 && this._gdfFrameEnable && (!this._gdfPerBlock || this._gdfBlks[stripeRow * MiSize / this._gdfBlkSize][x / this._gdfBlkSize] != 0)) {
      var qpBase = this._frameIsIntra ? 85 : 110;
      var qpDiff = this._baseQIdx - qpBase - 24 * (this._bitDepth - 8);
      var qpIdx = Clip3(0, 2, (qpDiff - 37) / 25) + this._gdfPicQcIdx;
      if (this._frameIsIntra) {
        refDstIdx = 0;
      } else {
        var maxDist = 0;
        for (var i = 0; i < Math.Min(this._numTotalRefs, 2); ++i) {
          if (this._orderHints[i] != RestrictedOh) {
            maxDist = Math.Max(Math.Abs(this._frameDistance[i]), maxDist);
          }
        }
        if (maxDist == 0) {
          refDstIdx = 5;
        } else if (maxDist < 2) {
          refDstIdx = 1;
        } else if (maxDist < 3) {
          refDstIdx = 2;
        } else if (maxDist < 6) {
          refDstIdx = 3;
        } else if (maxDist < 11) {
          refDstIdx = 4;
        } else {
          refDstIdx = 5;
        }
      }
      this._ApplyGdfFilter(x, y, qpIdx, refDstIdx, 4, 4, unclippedStripeEndY);
    }
  }

  /// <summary>7.20.4, Pixel classified Wiener filter process.</summary>
  private void _PcWienerFilter(int x, int y, int w, int h, int skipFilter) {
    int[] f = null!;
    var tskip = 0;
    this._blockStartX = (x >> 6) << 6;
    this._blockEndX = Math.Min(this._miColEnd * MiSize - 1, this._blockStartX + 63);
    var qindex = this._baseQIdx;
    var index = this._GetFilterSetIndex(qindex);
    var result1 = this._GetBoxFeatures(x, y);
    f = result1.Item1;
    tskip = result1.Item2;
    var lutInput = 0;
    for (var i = 0; i < PcWienerNumFeatures; ++i) {
      var qval = Round2Signed(f[i] + this._GetQvalGivenTskip(qindex, tskip, i), PcWienerPrecFeature);
      qval = Clip3(0, 255, qval) >> 5;
      lutInput += qval << (3 * (3 - i));
    }
    var cls = PcWienerLutToClass[lutInput];
    if (skipFilter != 0) {
      this._filterClass[y >> 2][x >> 2] = cls;
      return;
    }
    var filt = PcWienerSubClassify[index][cls];
    for (var r2 = 0; r2 < h; ++r2) {
      for (var c2 = 0; c2 < w; ++c2) {
        var m = this._GetSourceSample(0, x + c2, y + r2);
        var s = m << PcWienerPrecBits;
        for (var i = 0; i < PcWienerTaps; ++i) {
          var coeff = PcWienerFilters[index][filt][i >> 1];
          s += this._GetPcWienerSample(x + c2, y + r2, i) * coeff;
        }
        var v = Round2(s, PcWienerPrecBits);
        this._lrFrame[0][y + r2][x + c2] = (ushort)this._Clip1(v);
      }
    }
  }

  /// <summary>7.21.7.3, Generate grain process.</summary>
  private void _GenerateGrain(int subX, int subY, int bitDepth) {
    var g = 0;
    var shift = 12 - bitDepth + this._grain.GrainScaleShift;
    for (var y = 0; y < 73; ++y) {
      for (var x = 0; x < 82; ++x) {
        if (this._grain.NumYPoints > 0) {
          g = GaussianSequence[this._GetRandomNumber(11)];
        } else {
          g = 0;
        }
        this._lumaGrain[y][x] = Round2(g, shift);
      }
    }
    shift = this._grain.ArCoeffShiftMinus6 + 6;
    for (var y = 3; y < 73; ++y) {
      for (var x = 3; x < 82 - 3; ++x) {
        var s = 0;
        var pos = 0;
        for (var deltaRow = -this._grain.ArCoeffLag; deltaRow <= 0; ++deltaRow) {
          for (var deltaCol = -this._grain.ArCoeffLag; deltaCol <= this._grain.ArCoeffLag; ++deltaCol) {
            if (deltaRow == 0 && deltaCol == 0) {
              break;
            }
            var c = this._grain.ArCoeffsY[pos];
            s += this._lumaGrain[y + deltaRow][x + deltaCol] * c;
            ++pos;
          }
        }
        this._lumaGrain[y][x] = Clip3(this._grainMin, this._grainMax, this._lumaGrain[y][x] + Round2(s, shift));
      }
    }
    var chromaW = subX != 0 ? 44 : 82;
    var chromaH = subY != 0 ? 38 : 73;
    shift = 12 - bitDepth + this._grain.GrainScaleShift;
    this._randomRegister = this._grain.GrainSeed ^ 0xb524;
    for (var y = 0; y < chromaH; ++y) {
      for (var x = 0; x < chromaW; ++x) {
        if (this._grain.NumCbPoints > 0 || this._grain.ChromaScalingFromLuma) {
          g = GaussianSequence[this._GetRandomNumber(11)];
        } else {
          g = 0;
        }
        this._cbGrain[y][x] = Round2(g, shift);
      }
    }
    this._randomRegister = this._grain.GrainSeed ^ 0x49d8;
    for (var y = 0; y < chromaH; ++y) {
      for (var x = 0; x < chromaW; ++x) {
        if (this._grain.NumCrPoints > 0 || this._grain.ChromaScalingFromLuma) {
          g = GaussianSequence[this._GetRandomNumber(11)];
        } else {
          g = 0;
        }
        this._crGrain[y][x] = Round2(g, shift);
      }
    }
    shift = this._grain.ArCoeffShiftMinus6 + 6;
    for (var y = 3; y < chromaH; ++y) {
      for (var x = 3; x < chromaW - 3; ++x) {
        var s0 = 0;
        var s1 = 0;
        var pos = 0;
        for (var deltaRow = -this._grain.ArCoeffLag; deltaRow <= 0; ++deltaRow) {
          for (var deltaCol = -this._grain.ArCoeffLag; deltaCol <= this._grain.ArCoeffLag; ++deltaCol) {
            var c0 = this._grain.ArCoeffsCb[pos];
            var c1 = this._grain.ArCoeffsCr[pos];
            if (deltaRow == 0 && deltaCol == 0) {
              if (this._grain.NumYPoints > 0) {
                var luma = 0;
                var lumaX = ((x - 3) << subX) + 3;
                var lumaY = ((y - 3) << subY) + 3;
                for (var i = 0; i <= subY; ++i) {
                  for (var j = 0; j <= subX; ++j) {
                    luma += this._lumaGrain[lumaY + i][lumaX + j];
                  }
                }
                luma = Round2(luma, subX + subY);
                s0 += luma * c0;
                s1 += luma * c1;
              }
              break;
            }
            s0 += this._cbGrain[y + deltaRow][x + deltaCol] * c0;
            s1 += this._crGrain[y + deltaRow][x + deltaCol] * c1;
            ++pos;
          }
        }
        this._cbGrain[y][x] = Clip3(this._grainMin, this._grainMax, this._cbGrain[y][x] + Round2(s0, shift));
        this._crGrain[y][x] = Clip3(this._grainMin, this._grainMax, this._crGrain[y][x] + Round2(s1, shift));
      }
    }
  }

  /// <summary>7.21.7.4, Scaling lookup initialization process.</summary>
  private void _ScalingLookupInit(int numPlanes) {
    var numPoints = 0;
    for (var plane = 0; plane < numPlanes; ++plane) {
      if (plane == 0 || this._grain.ChromaScalingFromLuma) {
        numPoints = this._grain.NumYPoints;
      } else if (plane == 1) {
        numPoints = this._grain.NumCbPoints;
      } else {
        numPoints = this._grain.NumCrPoints;
      }
      if (numPoints == 0) {
        for (var x = 0; x < 256; ++x) {
          this._scalingLut[plane][x] = 0;
        }
      } else {
        for (var x = 0; x < this._GetX(plane, 0); ++x) {
          this._scalingLut[plane][x] = this._GetY(plane, 0);
        }
        for (var i = 0; i < numPoints - 1; ++i) {
          var deltaY = this._GetY(plane, i + 1) - this._GetY(plane, i);
          var deltaX = this._GetX(plane, i + 1) - this._GetX(plane, i);
          var delta = deltaY * ((65536 + (deltaX >> 1)) / deltaX);
          for (var x = 0; x < deltaX; ++x) {
            var v = this._GetY(plane, i) + ((x * delta + 32768) >> 16);
            this._scalingLut[plane][this._GetX(plane, i) + x] = v;
          }
        }
        for (var x = this._GetX(plane, numPoints - 1); x < 256; ++x) {
          this._scalingLut[plane][x] = this._GetY(plane, numPoints - 1);
        }
      }
    }
  }

  /// <summary>7.21.7.5, Add noise synthesis process.</summary>
  private void _AddNoise(int w, int h, int subX, int subY, int bitDepth, int numPlanes) {
    var g = 0;
    var minValue = 0;
    var maxLuma = 0;
    var maxChroma = 0;
    var averageLuma = 0;
    var merged = 0;
    var lumaSize = this._grain.FilmGrainBlockSize ? 32 : 16;
    var lumaNum = 0;
    for (var y = 0; y < (h + 1) / 2; y += (lumaSize >> 1)) {
      this._randomRegister = this._grain.GrainSeed;
      var lumaRand = y >> 3;
      this._randomRegister ^= ((lumaRand * 37 + 178) & 255) << 8;
      this._randomRegister ^= ((lumaRand * 173 + 105) & 255);
      for (var x = 0; x < (w + 1) / 2; x += (lumaSize >> 1)) {
        var offsetY = this._GetRandomNumber(9) * (3 - (this._grain.FilmGrainBlockSize ? 1 : 0)) >> 6;
        this._GetRandomNumber(1);
        this._GetRandomNumber(1);
        this._GetRandomNumber(1);
        var offsetX = this._GetRandomNumber(9) * (3 - (this._grain.FilmGrainBlockSize ? 1 : 0)) >> 6;
        this._GetRandomNumber(1);
        this._GetRandomNumber(1);
        this._GetRandomNumber(1);
        for (var plane = 0; plane < numPlanes; ++plane) {
          var planeSubX = (plane > 0) ? subX : 0;
          var planeSubY = (plane > 0) ? subY : 0;
          var planeOffsetX = planeSubX != 0 ? 6 + offsetX : 9 + offsetX * 2;
          var planeOffsetY = planeSubY != 0 ? 6 + offsetY : 9 + offsetY * 2;
          for (var i = 0; i < (lumaSize + 2) >> planeSubY; ++i) {
            for (var j = 0; j < (lumaSize + 2) >> planeSubX; ++j) {
              if (plane == 0) {
                g = this._lumaGrain[planeOffsetY + i][planeOffsetX + j];
              } else if (plane == 1) {
                g = this._cbGrain[planeOffsetY + i][planeOffsetX + j];
              } else {
                g = this._crGrain[planeOffsetY + i][planeOffsetX + j];
              }
              if (planeSubX == 0) {
                if (j < 2 && this._grain.OverlapFlag && x > 0) {
                  var old = this._addNoiseNoiseStripe[lumaNum][plane][i][x * 2 + j];
                  if (j == 0) {
                    g = old * 27 + g * 17;
                  } else {
                    g = old * 17 + g * 27;
                  }
                  g = Clip3(this._grainMin, this._grainMax, Round2(g, 5));
                }
                this._addNoiseNoiseStripe[lumaNum][plane][i][x * 2 + j] = g;
              } else {
                if (j == 0 && this._grain.OverlapFlag && x > 0) {
                  var old = this._addNoiseNoiseStripe[lumaNum][plane][i][x + j];
                  g = old * 23 + g * 22;
                  g = Clip3(this._grainMin, this._grainMax, Round2(g, 5));
                }
                this._addNoiseNoiseStripe[lumaNum][plane][i][x + j] = g;
              }
            }
          }
        }
      }
      ++lumaNum;
    }
    for (var plane = 0; plane < numPlanes; ++plane) {
      var planeSubX = (plane > 0) ? subX : 0;
      var planeSubY = (plane > 0) ? subY : 0;
      for (var y = 0; y < ((h + planeSubY) >> planeSubY); ++y) {
        lumaNum = y >> (4 + (this._grain.FilmGrainBlockSize ? 1 : 0) - planeSubY);
        var i = y - (lumaNum << (4 + (this._grain.FilmGrainBlockSize ? 1 : 0) - planeSubY));
        for (var x = 0; x < ((w + planeSubX) >> planeSubX); ++x) {
          g = this._addNoiseNoiseStripe[lumaNum][plane][i][x];
          if (planeSubY == 0) {
            if (i < 2 && lumaNum > 0 && this._grain.OverlapFlag) {
              var old = this._addNoiseNoiseStripe[lumaNum - 1][plane][i + lumaSize][x];
              if (i == 0) {
                g = old * 27 + g * 17;
              } else {
                g = old * 17 + g * 27;
              }
              g = Clip3(this._grainMin, this._grainMax, Round2(g, 5));
            }
          } else {
            if (i < 1 && lumaNum > 0 && this._grain.OverlapFlag) {
              var old = this._addNoiseNoiseStripe[lumaNum - 1][plane][i + (lumaSize >> 1)][x];
              g = old * 23 + g * 22;
              g = Clip3(this._grainMin, this._grainMax, Round2(g, 5));
            }
          }
          this._addNoiseNoiseImage[plane][y][x] = g;
        }
      }
    }
    if (this._grain.ClipToRestrictedRange) {
      minValue = 16 << (bitDepth - 8);
      maxLuma = 235 << (bitDepth - 8);
      if (this._grain.FgMcIdentity) {
        maxChroma = maxLuma;
      } else {
        maxChroma = 240 << (bitDepth - 8);
      }
    } else {
      minValue = 0;
      maxLuma = (256 << (bitDepth - 8)) - 1;
      maxChroma = maxLuma;
    }
    this._scalingShift = this._grain.GrainScalingMinus8 + 8;
    for (var y = 0; y < ((h + subY) >> subY); ++y) {
      for (var x = 0; x < ((w + subX) >> subX); ++x) {
        var lumaX = x << subX;
        var lumaY = y << subY;
        var lumaNextX = Math.Min(lumaX + 1, w - 1);
        if (subX != 0) {
          averageLuma = Round2(this._outY[lumaY][lumaX] + this._outY[lumaY][lumaNextX], 1);
        } else {
          averageLuma = this._outY[lumaY][lumaX];
        }
        if (this._grain.NumCbPoints > 0 || this._grain.ChromaScalingFromLuma) {
          int orig = this._outU[y][x];
          if (this._grain.ChromaScalingFromLuma) {
            merged = averageLuma;
          } else {
            var combined = averageLuma * (this._grain.CbLumaMult - 128) + orig * (this._grain.CbMult - 128);
            merged = Clip3(0, (1 << bitDepth) - 1, (combined >> 6) + ((this._grain.CbOffset - 256) << (bitDepth - 8)));
          }
          var noise = this._addNoiseNoiseImage[1][y][x];
          noise = Round2(this._ScaleLut(1, merged, bitDepth) * noise, this._scalingShift);
          this._outU[y][x] = (ushort)Clip3(minValue, maxChroma, orig + noise);
        }
        if (this._grain.NumCrPoints > 0 || this._grain.ChromaScalingFromLuma) {
          int orig = this._outV[y][x];
          if (this._grain.ChromaScalingFromLuma) {
            merged = averageLuma;
          } else {
            var combined = averageLuma * (this._grain.CrLumaMult - 128) + orig * (this._grain.CrMult - 128);
            merged = Clip3(0, (1 << bitDepth) - 1, (combined >> 6) + ((this._grain.CrOffset - 256) << (bitDepth - 8)));
          }
          var noise = this._addNoiseNoiseImage[2][y][x];
          noise = Round2(this._ScaleLut(2, merged, bitDepth) * noise, this._scalingShift);
          this._outV[y][x] = (ushort)Clip3(minValue, maxChroma, orig + noise);
        }
      }
    }
    for (var y = 0; y < h; ++y) {
      for (var x = 0; x < w; ++x) {
        int orig = this._outY[y][x];
        var noise = this._addNoiseNoiseImage[0][y][x];
        noise = Round2(this._ScaleLut(0, orig, bitDepth) * noise, this._scalingShift);
        if (this._grain.NumYPoints > 0) {
          this._outY[y][x] = (ushort)Clip3(minValue, maxLuma, orig + noise);
        }
      }
    }
  }

  /// <summary>7.22, Motion field motion vector storage process.</summary>
  private void _MotionFieldMotionVectorStorage(int r, int c, int bSize, int mvMethod) {
    var mvRow = 0;
    var mvCol = 0;
    var mv = default(Av2Mv);
    var toSwitch = false;
    if (!this._enableRefFrameMvs) {
      return;
    }
    var bw4 = Num4x4BlocksWide[bSize];
    var bh4 = Num4x4BlocksHigh[bSize];
    var n = (bw4 <= 2 && bh4 <= 2 && this._tipFrameMode != TipFrameAsOutput) ? 4 : 8;
    bw4 = Math.Min(this._miCols - c, bw4);
    bh4 = Math.Min(this._miRows - r, bh4);
    var refIdx0 = this._refFrames[r][c * 2];
    var refIdx1 = this._refFrames[r][c * 2 + 1];
    var isWedge = this._IsInterRefFrame(refIdx0) && this._IsInterRefFrame(refIdx1) && refIdx0 != TipFrame && this._compoundType == CompoundWedge;
    var tipPred = refIdx0 == TipFrame;
    if (tipPred) {
      refIdx0 = this._closestPast;
      refIdx1 = this._closestFuture;
    }
    if ((tipPred || this._tipFrameMode == TipFrameAsOutput) && TipWeightingFactor[this._tipGlobalWtdIndex] == 16) {
      refIdx1 = None;
    }
    for (var i8 = 0; i8 < Round2(bh4, 1); ++i8) {
      for (var j8 = 0; j8 < Round2(bw4, 1); ++j8) {
        this._motionFieldMotionVectorStorageAllowList[0] = 1;
        this._motionFieldMotionVectorStorageAllowList[1] = 1;
        if (isWedge) {
          var count0 = 0;
          var count1 = 0;
          for (var i = 0; i < 8; ++i) {
            for (var j = 0; j < 8; ++j) {
              var m = this._mask[i8 * 8 + i][j8 * 8 + j];
              if (m > 60) {
                ++count0;
              }
              if (m < 4) {
                ++count1;
              }
            }
          }
          if (count0 >= 60) {
            this._motionFieldMotionVectorStorageAllowList[1] = 0;
          } else if (count1 >= 60) {
            this._motionFieldMotionVectorStorageAllowList[0] = 0;
          }
        }
        var x8 = (c >> 1) + j8;
        var y8 = (r >> 1) + i8;
        var row = r + (i8 << 1);
        var col = c + (j8 << 1);
        for (var list = 0; list < 2; ++list) {
          this._motionFieldMotionVectorStorageRefs[list] = None;
          for (var comp = 0; comp < 2; ++comp) {
            this._motionFieldMotionVectorStorageMfmvs[list][comp] = 0;
          }
        }
        for (var list = 0; list < 2; ++list) {
          var refIdx = list == 0 ? refIdx0 : refIdx1;
          if (this._IsInterRefFrame(refIdx)) {
            if (mvMethod > 0) {
              var mvs = (this._useRefinemv || tipPred) ? this._refineMvs[i8 << 1][j8 << 1] : this._mvs[row].AsSpan(col * 2, 2);
              mvRow = mvs[list][0];
              mvCol = mvs[list][1];
              if (mvMethod == 1) {
                if (n == 4 && !tipPred) {
                  var totalRow = 0;
                  var totalCol = 0;
                  for (var a = 0; a < 2; ++a) {
                    for (var b = 0; b < 2; ++b) {
                      totalRow += this._mvDeltas[a][b * 2 + list][0];
                      totalCol += this._mvDeltas[a][b * 2 + list][1];
                    }
                  }
                  mvRow += Round2Signed(totalRow, 1 + 2);
                  mvCol += Round2Signed(totalCol, 1 + 2);
                } else {
                  mvRow += Round2Signed(this._mvDeltas[i8 << 1][(j8 << 1) * 2 + list][0], 1);
                  mvCol += Round2Signed(this._mvDeltas[i8 << 1][(j8 << 1) * 2 + list][1], 1);
                }
              }
            } else {
              if (tipPred) {
                Copy(this._GetTipCand(row, col), this._motionFieldMotionVectorStorageCandMvs);
                mv = this._motionFieldMotionVectorStorageCandMvs[list];
              } else if (this._motionMode >= Localwarp && !(this._forceIntegerMv != 0)) {
                mv = this._GetSubBlockWarpMv(this._localWarpParams[list], 0, col * MiSize, row * MiSize, 8, 8, 1);
              } else if (this._IsGlobalMvCand(this._yMode, bSize, refIdx) && !(this._forceIntegerMv != 0)) {
                mv = this._GetSubBlockWarpMv(this._gmParams[refIdx], 0, col * MiSize, row * MiSize, 8, 8, 1);
              } else {
                mv = this._mvs[row][col * 2 + list];
              }
              mvRow = mv[0];
              mvCol = mv[1];
            }
            if (Math.Abs(mvRow) <= RefmvsLimit && Math.Abs(mvCol) <= RefmvsLimit) {
              if (this._motionFieldMotionVectorStorageAllowList[list] != 0) {
                this._motionFieldMotionVectorStorageMfmvs[list][0] = mvRow;
                this._motionFieldMotionVectorStorageMfmvs[list][1] = mvCol;
                this._motionFieldMotionVectorStorageRefs[list] = refIdx;
              }
            }
          }
        }
        var ref0 = this._motionFieldMotionVectorStorageRefs[0];
        var mvRow0 = this._motionFieldMotionVectorStorageMfmvs[0][0];
        var mvCol0 = this._motionFieldMotionVectorStorageMfmvs[0][1];
        var ref1 = this._motionFieldMotionVectorStorageRefs[1];
        var mvRow1 = this._motionFieldMotionVectorStorageMfmvs[1][0];
        var mvCol1 = this._motionFieldMotionVectorStorageMfmvs[1][1];
        if (ref0 != None && ref1 == None) {
          this._motionFieldMotionVectorStorageRefs[1] = ref0;
          this._motionFieldMotionVectorStorageMfmvs[1][0] = mvRow0;
          this._motionFieldMotionVectorStorageMfmvs[1][1] = mvCol0;
        } else if (ref1 != None && ref0 == None) {
          this._motionFieldMotionVectorStorageRefs[0] = ref1;
          this._motionFieldMotionVectorStorageMfmvs[0][0] = mvRow1;
          this._motionFieldMotionVectorStorageMfmvs[0][1] = mvCol1;
        } else if (ref0 != None && this._motionFieldMotionVectorStorageRefs[1] != None) {
          var refOrder0 = this._orderHints[ref0];
          var refOrder1 = this._orderHints[ref1];
          if (this._GetRelativeDist(refOrder0, this._orderHint) < 0 && this._GetRelativeDist(refOrder1, this._orderHint) < 0) {
            toSwitch = this._GetRelativeDist(refOrder0, refOrder1) < 0;
          } else if (this._GetRelativeDist(refOrder0, this._orderHint) > 0 && this._GetRelativeDist(refOrder1, this._orderHint) > 0) {
            toSwitch = this._GetRelativeDist(refOrder0, refOrder1) < 0;
          } else {
            toSwitch = this._GetRelativeDist(refOrder0, this._orderHint) > 0 && this._GetRelativeDist(refOrder1, this._orderHint) < 0;
          }
          if (toSwitch) {
            this._motionFieldMotionVectorStorageRefs[0] = ref1;
            this._motionFieldMotionVectorStorageMfmvs[0][0] = mvRow1;
            this._motionFieldMotionVectorStorageMfmvs[0][1] = mvCol1;
            this._motionFieldMotionVectorStorageRefs[1] = ref0;
            this._motionFieldMotionVectorStorageMfmvs[1][0] = mvRow0;
            this._motionFieldMotionVectorStorageMfmvs[1][1] = mvCol0;
          }
        }
        for (var list = 0; list < 2; ++list) {
          this._mfRefFrames[y8][x8 * 2 + list] = this._motionFieldMotionVectorStorageRefs[list];
          for (var comp = 0; comp < 2; ++comp) {
            this._mfMvs[y8][x8 * 2 + list][comp] = this._CompressionMv(this._motionFieldMotionVectorStorageMfmvs[list][comp]);
          }
        }
      }
    }
  }

  private void _OutputSuccessiveFrames(int orderHint) {
    for (var k = 1; k <= this._numRefFrames; ++k) {
      if (!(this._OutputImplicitFrame(orderHint + k) != 0)) {
        return;
      }
    }
  }

  /// <summary>7.21.4, Output implicit output frame process.</summary>
  private int _OutputImplicitFrame(int targetHint) {
    var madeOutput = 0;
    for (var i = 0; i < this._numRefFrames; ++i) {
      if (this._OutputOrdering(i) == targetHint && this._IsFrameEligibleForOutput(i)) {
        this._OutputProcess(i);
        madeOutput = 1;
      }
    }
    return madeOutput;
  }

  /// <summary>7.21.6, Output frame buffers process.</summary>
  private void _OutputFrameBuffers(int refIdx) {
    var outputHint = 0;
    while (true) {
      outputHint = this._OutputOrdering(refIdx);
      var outIdx = refIdx;
      for (var i = 0; i < this._numRefFrames; ++i) {
        if (this._IsFrameEligibleForOutput(i) && this._OutputOrdering(i) < outputHint) {
          outIdx = i;
          outputHint = this._OutputOrdering(i);
        }
      }
      if (outIdx == refIdx) {
        break;
      } else {
        this._OutputProcess(outIdx);
      }
    }
    this._OutputProcess(refIdx);
    this._OutputSuccessiveFrames(outputHint);
  }

  /// <summary>7.15.4.1, 2D matrix transform process.</summary>
  private int _GetIdentityScale(int log2Sz) {
    if (log2Sz == 2) {
      return 128;
    } else if (log2Sz == 3) {
      return 181;
    } else if (log2Sz == 4) {
      return 256;
    }
    return 362;
  }

  /// <summary>7.16, Deblocking filter for TIP process.</summary>
  private int _IsVertTileEdge(int x, int subX) {
    var lumaX = x << subX;
    var col = lumaX >> MiSizeLog2;
    for (var t = 0; t < this._tileCols; ++t) {
      if (col == this._miColStarts[t]) {
        return 1;
      }
    }
    return 0;
  }

  /// <summary>7.16, Deblocking filter for TIP process.</summary>
  private int _IsHorzTileEdge(int y, int subY) {
    var lumaY = y << subY;
    var row = lumaY >> MiSizeLog2;
    for (var t = 0; t < this._tileRows; ++t) {
      if (row == this._miRowStarts[t]) {
        return 1;
      }
    }
    return 0;
  }

  /// <summary>7.17.2, Edge deblocking filter process.</summary>
  private (int, int) _FiltMaxSize(int pass, bool isTxEdge, int txSz, int subPuSize) {
    var isSubPuEdge = 1;
    if (pass == 0) {
      if (TxWidth[txSz] < TxWidth[subPuSize]) {
        isSubPuEdge = 0;
      } else if (!isTxEdge && TxWidth[txSz] == 8) {
        txSz = Tx4x4;
      } else if (!isTxEdge && TxWidth[txSz] == 16 && TxWidth[subPuSize] == 16) {
        txSz = Tx8x8;
      } else {
        txSz = subPuSize;
      }
    }
    if (pass == 1) {
      if (TxHeight[txSz] < TxHeight[subPuSize]) {
        isSubPuEdge = 0;
      } else if (!isTxEdge && TxHeight[txSz] == 8) {
        txSz = Tx4x4;
      } else if (!isTxEdge && TxHeight[txSz] == 16 && TxHeight[subPuSize] == 16) {
        txSz = Tx8x8;
      } else {
        txSz = subPuSize;
      }
    }
    return (txSz, isSubPuEdge);
  }

  /// <summary>7.17.6, Adaptive filter strength selection process.</summary>
  private int _QClamped(int qindex, int delta) {
    if (qindex == 0 && delta <= 0) {
      return 0;
    }
    return Clip3(1, this._maxQ, qindex + delta);
  }

  /// <summary>7.19.1, Apply CCSO filter process.</summary>
  private int _GetCcsoLuma(int x, int y) {
    return this._currFrame[0][Clip3(this._lumaStartY, this._lumaEndY, y)][Clip3(this._lumaStartX, this._lumaEndX, x)];
  }

  /// <summary>7.19.1, Apply CCSO filter process.</summary>
  private int _CcsoScore(int diff, int quantStep, int edgeClassifier) {
    if (diff > quantStep && edgeClassifier == 0) {
      return 2;
    } else if (diff < -quantStep) {
      return 0;
    } else {
      return 1;
    }
  }

  /// <summary>7.20.3, Non-separable Wiener filter process.</summary>
  private int _GetLumaSample(int x, int y) {
    var subX = this._subsamplingX;
    var subY = this._subsamplingY;
    var lastY = this._miRows * MiSize - 1 - subY;
    var lastX = this._lumaEndX - subX;
    x = x << subX;
    y = y << subY;
    y = Clip3(0, lastY, y);
    x = Clip3(this._lumaStartX, lastX, x);
    var filterIdx = this._cflDsFilterIndex;
    if (filterIdx == 3) {
      filterIdx = 0;
    }
    if (subX != 0 && subY != 0 && filterIdx <= 1) {
      var t = 0;
      for (var dy = 0; dy < 2; ++dy) {
        for (var dx = 0; dx < 2; ++dx) {
          var v = this._GetLumaSourceSample(x + dx, y + dy);
          t += WienerFilters420[filterIdx][dy][dx] * v;
        }
      }
      return t >> 2;
    } else {
      return this._GetLumaSourceSample(x, y);
    }
  }

  /// <summary>7.20.3, Non-separable Wiener filter process.</summary>
  private int _GetLumaSourceSample(int x, int y) {
    return this._GetSourceSample(0, x, y);
  }

  /// <summary>7.20.4, Pixel classified Wiener filter process.</summary>
  private int _GetPcWienerSample(int x, int y, int i) {
    var dy = PcWienerConfig[i][0];
    var dx = PcWienerConfig[i][1];
    return this._GetSourceSample(0, x + dx, y + dy);
  }

  /// <summary>7.20.4, Pixel classified Wiener filter process.</summary>
  private (int[], int) _GetBoxFeatures(int x, int y) {
    var skip = 0;
    for (var i = 0; i < PcWienerNumFeatures; ++i) {
      this._getBoxFeaturesF[i] = 0;
    }
    var s = 0;
    for (var dy = -PcWienerLead; dy <= PcWienerLag; ++dy) {
      for (var dx = -PcWienerLead; dx <= PcWienerLag; ++dx) {
        var result1 = this._GetFeatures(x + dx, y + dy);
        Copy(result1.Item1, this._getBoxFeaturesTf);
        skip = result1.Item2;
        for (var i = 0; i < PcWienerNumFeatures; ++i) {
          this._getBoxFeaturesF[i] += this._getBoxFeaturesTf[i];
        }
        s += skip;
      }
    }
    for (var i = 0; i < PcWienerNumFeatures; ++i) {
      this._getBoxFeaturesNf[i] = Round2(this._getBoxFeaturesF[i] * PcWienerNormalizer[i], this._bitDepth - 8);
    }
    var ns = s * PcWienerNormalizer[PcWienerNumFeatures];
    return (this._getBoxFeaturesNf, ns);
  }

  /// <summary>7.20.4, Pixel classified Wiener filter process.</summary>
  private (int[], int) _GetFeatures(int x, int y) {
    x = Math.Min(this._blockEndX + 2, x);
    var m = this._GetSourceSample(0, x, y);
    var up = this._GetSourceSample(0, x, y - 1);
    var down = this._GetSourceSample(0, x, y + 1);
    var vert = up - 2 * m + down;
    var upright = this._GetSourceSample(0, x + 1, y - 1);
    var downleft = this._GetSourceSample(0, x - 1, y + 1);
    var antiDiag = upright - 2 * m + downleft;
    var downright = this._GetSourceSample(0, x + 1, y + 1);
    var upleft = this._GetSourceSample(0, x - 1, y - 1);
    var diag = upleft - 2 * m + downright;
    this._getFeaturesF[0] = 0;
    this._getFeaturesF[1] = Math.Abs(vert);
    this._getFeaturesF[2] = Math.Abs(antiDiag);
    this._getFeaturesF[3] = Math.Abs(diag);
    return (this._getFeaturesF, this._GetTxSkip(x, y));
  }

  /// <summary>7.20.4, Pixel classified Wiener filter process.</summary>
  private int _GetTxSkip(int x, int y) {
    x = Math.Min(this._blockEndX, x);
    x = Math.Max(this._blockStartX, x);
    y = Clip3(this._lumaStripeStartY, this._lumaStripeEndY, y);
    var tileStartY = this._miRowStart * MiSize;
    var tileEndY = this._miRowEnd * MiSize - 1;
    y = Clip3(tileStartY, tileEndY, y);
    return this._lrTxSkip[y >> 2][x >> 2];
  }

  /// <summary>7.20.4, Pixel classified Wiener filter process.</summary>
  private int _GetQvalGivenTskip(int qindex, int tskip, int i) {
    var qstep = this._GetQ(qindex, 0);
    var qstepShift = QuantTableBits + 10;
    qstep = Round2(qstep, this._bitDepth - 8);
    var diffShift = qstepShift - 8;
    var prod = Round2(tskip * qstep, 8);
    var qval = (ModeWeights[i][0] * (tskip << diffShift)) + (ModeWeights[i][1] * qstep) + (ModeWeights[i][2] * prod);
    return 255 * (ModeOffsets[i] + Round2Signed(qval, qstepShift));
  }

}
