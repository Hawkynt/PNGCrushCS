using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  /// <summary>7.7, Get ref frames process.</summary>
  private void _GetRefFrames(int checkRes) {
    var score = 0;
    var maxDisp = 0;
    for (var i = 0; i < this._numRefFrames; ++i) {
      this._getRefFramesMapOrderHint[i] = -1;
      if (this._FirstSlotWithRef(i) != 0 && this._refOrderHint[i] != RestrictedOh && (!this._isBridge || i == this._bridgeFrameRefIdx) && ((this._allowedFrames & (1 << i)) != 0) && this._tLayerDependencyMap[this._obuMlayerId][this._obuTlayerId][this._refTLayerId[i]] != 0 && this._mLayerDependencyMap[this._obuMlayerId][this._refMLayerId[i]] != 0) {
        if (this._ValidRefFrameSize(checkRes, i)) {
          this._getRefFramesMapOrderHint[i] = this._refOrderHint[i];
        }
        this._getRefFramesMapBaseQIdx[i] = this._refBaseQIdx[i];
        maxDisp = Math.Max(maxDisp, this._refOrderHint[i]);
      }
    }
    this._nRanked = 0;
    var maxQ = 0;
    var minQ = 0;
    for (var i = 0; i < this._numRefFrames; ++i) {
      var d = this._getRefFramesMapOrderHint[i];
      if (d != -1) {
        var q = this._getRefFramesMapBaseQIdx[i];
        var dispDiff = this._GetRelativeDist(this._orderHint, d);
        var tDist = Math.Abs(dispDiff) + this._obuMlayerId - this._refMLayerId[i];
        if (maxDisp > this._orderHint) {
          score = (tDist << DistWeightBits) + q;
        } else {
          score = DistScoreLookup[Math.Min(tDist, DecayDistCap)] + Math.Max(tDist - DecayDistCap, 0) + q;
        }
        var refRatio = FloorLog2(this._refFrameWidth[i] * this._refFrameHeight[i]);
        score -= refRatio << 5;
        if (this._NewScoreOrDist(d, score, this._refMLayerId[i]) != 0) {
          this._scoresIndex[this._nRanked] = i;
          this._scoresScore[this._nRanked] = score;
          this._scoresOrderHint[this._nRanked] = d;
          this._scoresDistance[this._nRanked] = dispDiff;
          this._scoresBaseQIdx[this._nRanked] = q;
          this._scoresLayer[this._nRanked] = this._refMLayerId[i];
          if (this._nRanked == 0) {
            minQ = q;
            maxQ = q;
          } else {
            minQ = Math.Min(q, minQ);
            maxQ = Math.Max(q, maxQ);
          }
          this._nRanked += 1;
        }
      }
    }
    if (this._nRanked > RefsPerFrame) {
      var qThresh = (maxQ + minQ + 1) / 2;
      var unmappedIdx = this._GetUnmappedRef(qThresh);
      if (unmappedIdx >= 0) {
        this._scoresScore[unmappedIdx] = 0x7fffffff;
      }
    }
    this._BubbleSortRefScores();
    this._numTotalRefs = Math.Min(this._nRanked, this._activeNumRefFrames);
    for (var i = 0; i < this._numTotalRefs; ++i) {
      this._refFrameIdx[i] = this._scoresIndex[i];
    }
    if (checkRes != 0 && !this._isBridge) {
      for (var i = 0; i < this._numRefFrames; ++i) {
        if (this._refValid[i] != 0 && this._refOrderHint[i] == RestrictedOh && this._tLayerDependencyMap[this._obuMlayerId][this._obuTlayerId][this._refTLayerId[i]] != 0 && this._mLayerDependencyMap[this._obuMlayerId][this._refMLayerId[i]] != 0 && ((this._allowedFrames & (1 << i)) != 0) && this._numTotalRefs < this._activeNumRefFrames) {
          this._refFrameIdx[this._numTotalRefs] = i;
          ++this._numTotalRefs;
        }
      }
    }
  }

  /// <summary>7.8, Get past future cur ref lists process.</summary>
  private void _GetPastFutureCurRefLists() {
    this._numPastRefs = 0;
    this._numFutureRefs = 0;
    var numCurRefs = 0;
    this._furthestFuture = None;
    this._closestPast = None;
    this._closestFuture = None;
    for (var i = 0; i < this._numTotalRefs; ++i) {
      if (this._refOrderHint[this._refFrameIdx[i]] != RestrictedOh) {
        if (this._scoresDistance[i] > 0) {
          ++this._numPastRefs;
          if (this._closestPast == None || this._scoresDistance[i] < this._scoresDistance[this._closestPast]) {
            this._closestPast = i;
          }
        } else if (this._scoresDistance[i] < 0) {
          ++this._numFutureRefs;
          if (this._furthestFuture == None || this._refOrderHint[this._refFrameIdx[this._furthestFuture]] < this._refOrderHint[this._refFrameIdx[i]]) {
            this._furthestFuture = i;
          }
          if (this._closestFuture == None || this._refOrderHint[this._refFrameIdx[i]] < this._refOrderHint[this._refFrameIdx[this._closestFuture]]) {
            this._closestFuture = i;
          }
        } else {
          this._getPastFutureCurRefListsCurRefs[numCurRefs] = i;
          ++numCurRefs;
        }
      }
    }
    this._skipSegFrame = numCurRefs > 0 ? this._getPastFutureCurRefListsCurRefs[0] : this._closestPast;
    if (this._skipSegFrame == None) {
      this._skipSegFrame = 0;
    }
    this._origClosestFuture = this._closestFuture;
    this._origClosestPast = this._closestPast;
  }

  /// <summary>7.9.1, General.</summary>
  private void _MotionFieldEstimation() {
    var future = 0;
    var w8 = this._miCols >> 1;
    var h8 = this._miRows >> 1;
    for (var y = 0; y < h8; ++y) {
      for (var x = 0; x < w8; ++x) {
        this._motionFieldValid[y][x] = 0;
        this._motionFieldOffset[y][x] = 0;
        for (var src = 0; src < this._numTotalRefs; ++src) {
          this._trajValid[src][y][x] = 0;
          for (var k = 0; k < 3; ++k) {
            this._trajPosValid[k][src][y][x] = 0;
          }
        }
      }
    }
    for (var i = 0; i < this._numTotalRefs; ++i) {
      this._motionFieldEstimationSortRef[i] = i;
    }
    for (var i = 0; i < this._numTotalRefs; ++i) {
      for (var j = i + 1; j < this._numTotalRefs; ++j) {
        if (this._GetRelativeDist(this._orderHints[this._motionFieldEstimationSortRef[j]], this._orderHints[this._motionFieldEstimationSortRef[i]]) < 0) {
          var tmp = this._motionFieldEstimationSortRef[i];
          this._motionFieldEstimationSortRef[i] = this._motionFieldEstimationSortRef[j];
          this._motionFieldEstimationSortRef[j] = tmp;
        }
      }
    }
    var curIdx = -1;
    for (var i = 0; i < this._numTotalRefs; ++i) {
      if (this._GetRelativeDist(this._orderHints[this._motionFieldEstimationSortRef[i]], this._orderHint) < 0) {
        curIdx = i;
      } else {
        break;
      }
    }
    for (var rf = 0; rf < this._numTotalRefs; ++rf) {
      this._motionFieldVisited[rf] = 0;
      this._motionFieldDepth[rf] = -1;
      this._motionFieldChecked[rf][0] = 0;
      this._motionFieldChecked[rf][1] = 0;
    }
    this._motionFieldStackCount = 0;
    for (var rf = 0; rf < this._numTotalRefs; ++rf) {
      if (this._orderHints[rf] != RestrictedOh) {
        this._TopoSortRefs(rf);
      }
    }
    if (this._motionFieldStackCount < 2) {
      return;
    }
    var processCount = 0;
    if (this._enableTip && ((this._numFutureRefs > 0 && this._numPastRefs > 0) || this._numPastRefs >= 2)) {
      var past = this._motionFieldEstimationSortRef[curIdx];
      if (this._numFutureRefs > 0 && this._numPastRefs > 0) {
        future = this._motionFieldEstimationSortRef[curIdx + 1];
      } else {
        future = this._motionFieldEstimationSortRef[curIdx - 1];
      }
      if (this._motionFieldDepth[past] > this._motionFieldDepth[future]) {
        processCount = this._RecordTipProjection(past, 1, future, processCount);
      } else {
        processCount = this._RecordTipProjection(future, 0, past, processCount);
      }
      this._closestPast = past;
      this._closestFuture = future;
    } else {
      this._closestPast = None;
      this._closestFuture = None;
    }
    for (var groupIdx = 0; groupIdx < 2; ++groupIdx) {
      var pastIdx = curIdx >= groupIdx ? curIdx - groupIdx : -1;
      if (pastIdx >= 0 && !(this._HasFutureRef(this._motionFieldEstimationSortRef[pastIdx]) != 0)) {
        pastIdx = -1;
      }
      var pastDist = pastIdx >= 0 ? this._GetDistToClosestInterpRef(this._motionFieldEstimationSortRef[pastIdx], 0) : -1;
      var futureIdx = curIdx < this._numTotalRefs - groupIdx - 1 ? curIdx + 1 + groupIdx : -1;
      if (futureIdx >= 0 && !(this._HasPastRef(this._motionFieldEstimationSortRef[futureIdx]) != 0)) {
        futureIdx = -1;
      }
      var futureDist = futureIdx >= 0 ? this._GetDistToClosestInterpRef(this._motionFieldEstimationSortRef[futureIdx], 1) : -1;
      if (futureDist < pastDist) {
        if (futureIdx >= 0) {
          processCount = this._RecordProjection(this._motionFieldEstimationSortRef[futureIdx], 0, processCount);
        }
        if (pastIdx >= 0) {
          processCount = this._RecordProjection(this._motionFieldEstimationSortRef[pastIdx], 1, processCount);
        }
      } else {
        if (pastIdx >= 0) {
          processCount = this._RecordProjection(this._motionFieldEstimationSortRef[pastIdx], 1, processCount);
        }
        if (futureIdx >= 0) {
          processCount = this._RecordProjection(this._motionFieldEstimationSortRef[futureIdx], 0, processCount);
        }
      }
    }
    if (curIdx >= 0) {
      processCount = this._RecordProjection(this._motionFieldEstimationSortRef[curIdx], 0, processCount);
    }
    if (curIdx >= 1) {
      processCount = this._RecordProjection(this._motionFieldEstimationSortRef[curIdx - 1], 0, processCount);
    }
    for (var ri = this._motionFieldStackCount - 1; ri > 0; --ri) {
      var reference = this._motionFieldStack[ri];
      var isBwd = (this._orderHints[reference] < this._orderHint ? 1 : 0);
      for (var j = 0; j < 2; ++j) {
        if (!(this._motionFieldChecked[reference][isBwd] != 0)) {
          processCount = this._RecordProjectionWithType(0, reference, isBwd, -1, MfmvStackSize, processCount);
        }
        isBwd = (!(isBwd != 0) ? 1 : 0);
      }
    }
    if (this._reducedRefFrameMvsMode) {
      processCount = Math.Min(1, processCount);
    }
    for (var i = 0; i < processCount; ++i) {
      var reference = this._motionFieldRef[i];
      var isBwd = this._motionFieldBwd[i];
      var targetFrame = this._motionFieldTargetFrame[i];
      this._Projection(reference, isBwd != 0 ? -1 : 1, isBwd, targetFrame);
    }
    if (this._enableMvTraj) {
      this._FillTrajectoryGaps();
    }
  }

  /// <summary>7.9.2, Fill trajectory motion vector gap process.</summary>
  private void _FillTrajectoryGaps() {
    if (this._projStep != 2) {
      return;
    }
    var w8 = this._miCols >> 1;
    var h8 = this._miRows >> 1;
    for (var rf = 0; rf < this._numTotalRefs; ++rf) {
      for (var y8 = 0; y8 < h8; y8 += 2) {
        for (var x8 = 0; x8 < w8; x8 += 2) {
          this._FillTrajMv(rf, y8, x8, 0, 1);
          this._FillTrajMv(rf, y8, x8, 1, 0);
          this._FillTrajMv(rf, y8, x8, 1, 1);
        }
      }
    }
  }

  /// <summary>7.9.3, Projection process.</summary>
  private void _Projection(int src, int dstSign, int isBwd, int targetFrame) {
    var mv2 = default(Av2Mv);
    var posX8 = 0;
    var posY8 = 0;
    var targetValid = false;
    var targetX8 = 0;
    var targetY8 = 0;
    var srcIdx = this._refFrameIdx[src];
    var refToCur = this._GetRelativeDist(this._orderHints[src], this._orderHint);
    for (var k = 0; k < this._refNumTotalRefs[srcIdx]; ++k) {
      this._projectionStartRefMap[k] = None;
      for (var rf = 0; rf < this._numTotalRefs; ++rf) {
        if (this._savedOrderHints[srcIdx][k] == this._orderHints[rf] && this._orderHints[rf] != this._orderHints[src] && !(this._savedOrderHints[srcIdx][k] == RestrictedOh || this._orderHints[rf] == RestrictedOh)) {
          this._projectionStartRefMap[k] = rf;
          break;
        }
      }
    }
    var w8 = this._miCols >> 1;
    var h8 = this._miRows >> 1;
    for (var y8 = 0; y8 < h8; y8 += this._projStep) {
      for (var x8 = 0; x8 < w8; x8 += this._projStep) {
        var list = isBwd;
        var srcRef = this._savedRefFrames[srcIdx][y8][x8 * 2 + list];
        if (this._IsInterRefFrame(srcRef)) {
          if (this._enableMvTraj) {
            mv2[0] = this._UncompressionMv(this._savedMvs[srcIdx][y8][x8 * 2 + list][0]);
            mv2[1] = this._UncompressionMv(this._savedMvs[srcIdx][y8][x8 * 2 + list][1]);
            this._CheckTrajIntersect(src, x8, y8, this._projectionStartRefMap[srcRef], mv2);
          }
          var refOffset = this._GetRelativeDist(this._orderHints[src], this._savedOrderHints[srcIdx][srcRef]);
          if (this._savedOrderHints[srcIdx][srcRef] == RestrictedOh) {
            refOffset = 0;
          }
          var posValid = Math.Abs(refOffset) <= MaxFrameDistance;
          if (isBwd != 0) {
            refOffset = -refOffset;
          }
          if (posValid && refOffset >= 0) {
            var mv = this._savedMvs[srcIdx][y8][x8 * 2 + list];
            mv[0] = this._UncompressionMv(mv[0]);
            mv[1] = this._UncompressionMv(mv[1]);
            var projMv = this._GetMvProjection(mv, refToCur * dstSign, refOffset);
            if (isBwd != 0) {
              var result1 = this._GetSampledPosition(x8, y8, 1, projMv);
              posValid = result1.Item1 != 0;
              posX8 = result1.Item2;
              posY8 = result1.Item3;
            } else {
              var result2 = this._GetSampledPosition(x8, y8, dstSign, projMv);
              posValid = result2.Item1 != 0;
              posX8 = result2.Item2;
              posY8 = result2.Item3;
            }
            posValid = this._CheckBlockPosition(posValid, x8, y8, posX8, posY8);
            if (posValid && (!(this._motionFieldValid[posY8][posX8] != 0) || (targetFrame != -1 && targetFrame == this._projectionStartRefMap[srcRef] && this._motionFieldOffset[posY8][posX8] != refOffset))) {
              if (this._enableMvTraj) {
                var k = this._GetTmvpPhase(posX8);
                this._trajPos[k][src][y8][x8 * 2] = posY8;
                this._trajPos[k][src][y8][x8 * 2 + 1] = posX8;
                this._trajPosValid[k][src][y8][x8] = 1;
                for (var c = 0; c < 2; ++c) {
                  this._trajMv[src][posY8][posX8][c] = Clip3(-RefmvsLimit, RefmvsLimit, -projMv[c]);
                }
                this._trajValid[src][posY8][posX8] = 1;
                var endFrame = this._projectionStartRefMap[srcRef];
                if (endFrame != None) {
                  projMv = this._GetMvProjection(mv, refOffset - refToCur * dstSign, refOffset);
                  for (var c = 0; c < 2; ++c) {
                    this._trajMv[endFrame][posY8][posX8][c] = Clip3(-RefmvsLimit, RefmvsLimit, projMv[c]);
                  }
                  this._trajValid[endFrame][posY8][posX8] = 1;
                  var result3 = this._GetSampledPosition(x8, y8, 1, mv);
                  targetValid = result3.Item1 != 0;
                  targetX8 = result3.Item2;
                  targetY8 = result3.Item3;
                  targetValid = this._CheckBlockPosition(targetValid, targetX8, targetY8, posX8, posY8);
                  if (targetValid) {
                    this._trajPos[k][endFrame][targetY8][targetX8 * 2] = posY8;
                    this._trajPos[k][endFrame][targetY8][targetX8 * 2 + 1] = posX8;
                    this._trajPosValid[k][endFrame][targetY8][targetX8] = 1;
                  }
                }
              }
              if (isBwd != 0) {
                mv[0] = -mv[0];
                mv[1] = -mv[1];
              }
              this._motionFieldValid[posY8][posX8] = 1;
              this._motionFieldMvs[posY8][posX8] = mv;
              this._motionFieldOffset[posY8][posX8] = refOffset;
            }
          }
        }
      }
    }
  }

  /// <summary>7.9.4, Get MV projection process.</summary>
  private Av2Mv _GetMvProjection(Av2Mv mv, int numerator, int denominator) {
    var projMv = default(Av2Mv);
    var clippedDenominator = Math.Min(MaxFrameDistance, denominator);
    var clippedNumerator = Clip3(-MaxFrameDistance, MaxFrameDistance, numerator);
    for (var i = 0; i < 2; ++i) {
      var scaled = Round2Signed(mv[i] * clippedNumerator * DivMult[clippedDenominator], 14);
      projMv[i] = Clip3(MvLow + 1, MvUpp - 1, scaled);
    }
    return projMv;
  }

  /// <summary>7.9.5, Get MV projection clamp process.</summary>
  private Av2Mv _GetMvProjectionClamp(Av2Mv mv, int numerator, int denominator) {
    var projMv = this._GetMvProjection(mv, numerator, denominator);
    for (var i = 0; i < 2; ++i) {
      projMv[i] = Clip3(-RefmvsLimit, RefmvsLimit, projMv[i]);
    }
    return projMv;
  }

  /// <summary>7.9.6, Get sampled position process.</summary>
  private (int, int, int) _GetSampledPosition(int x8, int y8, int dstSign, Av2Mv projMv) {
    this._posValid = 1;
    var posY8 = this._ProjectNoConstraint(y8, projMv[0], dstSign, this._miRows >> 1);
    var posX8 = this._ProjectNoConstraint(x8, projMv[1], dstSign, this._miCols >> 1);
    if (this._projStep == 2) {
      posX8 -= posX8 & 1;
      posY8 -= posY8 & 1;
    }
    return (this._posValid, posX8, posY8);
  }

  /// <summary>7.9.8, Check block position process.</summary>
  private bool _CheckBlockPosition(bool posValid, int posX8, int posY8, int baseX8, int baseY8) {
    var maxOff8 = 0;
    if (!posValid) {
      return false;
    }
    var shift = this._GetTmvpShift();
    for (var ord = 0; ord < 2; ++ord) {
      var v8 = ord != 0 ? baseX8 : baseY8;
      var sbOff8 = 1 << shift;
      if (this._projStep > 1) {
        maxOff8 = ord != 0 ? sbOff8 : 0;
      } else {
        maxOff8 = ord != 0 ? sbOff8 >> 1 : 0;
      }
      var base8 = (v8 >> shift) << shift;
      var pos8 = ord != 0 ? posX8 : posY8;
      if (pos8 < base8 - maxOff8 || pos8 >= base8 + sbOff8 + maxOff8) {
        return false;
      }
    }
    return true;
  }

  private void _SetupTipMotionField() {
    this._TipTemporalScale();
    if (this._allowTipHoleFill) {
      this._TipFillHoles();
      this._TipAverageFilter();
    }
    this._FillTplMvsSampleGap();
    if (this._tipFrameMode == TipFrameAsOutput) {
      this._BuildTip();
    }
  }

  /// <summary>7.10.2, TIP temporal scale motion field process.</summary>
  private void _TipTemporalScale() {
    var refOffset = 0;
    (refOffset, _, _) = this._GetTipOffsets();
    var w8 = this._miCols >> 1;
    var h8 = this._miRows >> 1;
    for (var y8 = 0; y8 < h8; y8 += this._projStep) {
      for (var x8 = 0; x8 < w8; x8 += this._projStep) {
        var mv = this._motionFieldMvs[y8][x8];
        if (this._motionFieldValid[y8][x8] != 0) {
          var startOffset = this._motionFieldOffset[y8][x8];
          this._motionFieldMvs[y8][x8] = this._GetMvProjectionClamp(mv, refOffset, startOffset);
          this._motionFieldValid[y8][x8] = 1;
        }
        this._motionFieldOffset[y8][x8] = refOffset;
      }
    }
  }

  /// <summary>7.10.3, TIP fill motion field holes process.</summary>
  private void _TipFillHoles() {
    var step = this._projStep;
    var sbSize8 = 1 << this._GetTmvpShift();
    var w8 = this._miCols >> 1;
    var h8 = this._miRows >> 1;
    for (var y8 = 0; y8 < h8; y8 += sbSize8) {
      for (var x8 = 0; x8 < w8; x8 += sbSize8) {
        var endRow8 = Math.Min(y8 + sbSize8, h8);
        var endCol8 = Math.Min(x8 + sbSize8, w8);
        for (var row8 = y8; row8 < endRow8; row8 += step) {
          for (var col8 = x8; col8 < endCol8; col8 += step) {
            for (var dir = 0; dir < 4; ++dir) {
              var dstRow8 = row8 + TipDirs[dir][0] * step;
              var dstCol8 = col8 + TipDirs[dir][1] * step;
              if (dstRow8 >= y8 && dstRow8 < endRow8 && dstCol8 >= x8 && dstCol8 < endCol8 && !(this._motionFieldValid[dstRow8][dstCol8] != 0)) {
                this._motionFieldValid[dstRow8][dstCol8] = this._motionFieldValid[row8][col8];
                for (var j = 0; j < 2; ++j) {
                  this._motionFieldMvs[dstRow8][dstCol8][j] = this._motionFieldMvs[row8][col8][j];
                }
                this._motionFieldOffset[dstRow8][dstCol8] = this._motionFieldOffset[row8][col8];
              }
            }
          }
        }
      }
    }
  }

  /// <summary>7.10.4, TIP block average filter motion vector process.</summary>
  private void _TipAverageFilter() {
    var mv = default(Av2Mv);
    var step = this._projStep;
    var sbSize8 = 1 << this._GetTmvpShift();
    var w8 = this._miCols >> 1;
    var h8 = this._miRows >> 1;
    for (var y8 = 0; y8 < h8; y8 += sbSize8) {
      for (var x8 = 0; x8 < w8; x8 += sbSize8) {
        var endRow8 = Math.Min(y8 + sbSize8, h8);
        var endCol8 = Math.Min(x8 + sbSize8, w8);
        for (var row8 = y8; row8 < endRow8; row8 += step) {
          for (var col8 = x8; col8 < endCol8; col8 += step) {
            mv[0] = 0;
            mv[1] = 0;
            var count = 0;
            for (var dir = 0; dir < 5; ++dir) {
              var dstRow8 = row8 + TipDirs[dir][0] * step;
              var dstCol8 = col8 + TipDirs[dir][1] * step;
              if (dstRow8 >= y8 && dstRow8 < endRow8 && dstCol8 >= x8 && dstCol8 < endCol8 && this._motionFieldValid[dstRow8][dstCol8] != 0) {
                for (var j = 0; j < 2; ++j) {
                  mv[j] += this._motionFieldMvs[dstRow8][dstCol8][j];
                }
                count += 1;
              }
            }
            if (count == 0) {
              this._tipAverageFilterAvgValid[row8][col8] = 0;
              this._tipAverageFilterAvgMotionFieldMvs[row8][col8][0] = -(1 << 15);
              this._tipAverageFilterAvgMotionFieldMvs[row8][col8][1] = -(1 << 15);
            } else {
              this._tipAverageFilterAvgValid[row8][col8] = 1;
              for (var j = 0; j < 2; ++j) {
                this._tipAverageFilterAvgMotionFieldMvs[row8][col8][j] = Round2Signed(mv[j] * WeightDivMult[count], 16);
              }
            }
          }
        }
      }
    }
    for (var y8 = 0; y8 < h8; y8 += step) {
      for (var x8 = 0; x8 < w8; x8 += step) {
        for (var comp = 0; comp < 2; ++comp) {
          this._motionFieldMvs[y8][x8][comp] = this._tipAverageFilterAvgMotionFieldMvs[y8][x8][comp];
        }
        this._motionFieldValid[y8][x8] = this._tipAverageFilterAvgValid[y8][x8];
      }
    }
  }

  /// <summary>7.10.5, Fill temporal motion vectors sample gap process.</summary>
  private void _FillTplMvsSampleGap() {
    if (this._projStep != 2) {
      return;
    }
    var w8 = this._miCols >> 1;
    var h8 = this._miRows >> 1;
    for (var y8 = 0; y8 < h8; y8 += 2) {
      for (var x8 = 0; x8 < w8; x8 += 2) {
        this._FillTpl(y8, x8, 0, 1);
        this._FillTpl(y8, x8, 1, 0);
        this._FillTpl(y8, x8, 1, 1);
      }
    }
  }

  /// <summary>7.10.6, Build TIP process.</summary>
  private void _BuildTip() {
    var refOffset = 0;
    var pastOffset = 0;
    var futureOffset = 0;
    var subX = 0;
    var subY = 0;
    this._refFrame[0] = this._closestPast;
    this._refFrame[1] = this._closestFuture;
    this._motionMode = Simple;
    this._useBawp = false;
    this._compoundType = CompoundAverage;
    this._cwpIdx = TipWeightingFactor[this._tipGlobalWtdIndex];
    this._yMode = Newmv;
    this._useIntrabc = false;
    this._useOptflow = this._opflRefineType != RefineNone && this._tipInterpFilter == EighttapSharp && this._enableTipRefinemv;
    this._decidedAgainstRefinemv = 0;
    (refOffset, pastOffset, futureOffset) = this._GetTipOffsets();
    var tipSize = (this._enableTipRefinemv && this._tipInterpFilter == EighttapSharp) ? Block8x8 : Block16x16;
    var storeRefinedMvs = this._StoreRefinedMvs();
    this._useRefinemv = false;
    for (var row = 0; row < this._miRows; row += Num4x4BlocksHigh[tipSize]) {
      for (var col = 0; col < this._miCols; col += Num4x4BlocksWide[tipSize]) {
        for (var i = 0; i < Num4x4BlocksHigh[tipSize]; ++i) {
          for (var j = 0; j < Num4x4BlocksWide[tipSize]; ++j) {
            this._refFrames[row + i][(col + j) * 2] = this._closestPast;
            this._refFrames[row + i][(col + j) * 2 + 1] = this._closestFuture;
          }
        }
        var y8 = row >> 1;
        var x8 = col >> 1;
        if (!(this._motionFieldValid[y8][x8] != 0)) {
          this._buildTipLocalMvs[0][0] = 0;
          this._buildTipLocalMvs[0][1] = 0;
          this._buildTipLocalMvs[1][0] = 0;
          this._buildTipLocalMvs[1][1] = 0;
        } else {
          this._buildTipLocalMvs[0] = this._GetMvProjection(this._motionFieldMvs[y8][x8], pastOffset, refOffset);
          this._buildTipLocalMvs[1] = this._GetMvProjection(this._motionFieldMvs[y8][x8], futureOffset, refOffset);
        }
        for (var comp = 0; comp < 2; ++comp) {
          this._blockMvs[0][comp] = this._buildTipLocalMvs[0][comp] + this._tipGlobalMv[comp];
          this._blockMvs[1][comp] = this._buildTipLocalMvs[1][comp] + this._tipGlobalMv[comp];
        }
        for (var i = 0; i < Num4x4BlocksHigh[tipSize]; ++i) {
          for (var j = 0; j < Num4x4BlocksWide[tipSize]; ++j) {
            for (var list = 0; list < 2; ++list) {
              this._mvs[row + i][(col + j) * 2 + list] = this._blockMvs[list];
            }
          }
        }
        for (var plane = 0; plane < this._numPlanes; ++plane) {
          if (plane == 0) {
            subX = 0;
            subY = 0;
          } else {
            subX = this._subsamplingX;
            subY = this._subsamplingY;
          }
          var bw = BlockWidth[tipSize] >> subX;
          var bh = BlockHeight[tipSize] >> subY;
          var x = (col * MiSize) >> subX;
          var y = (row * MiSize) >> subY;
          this._PredictInter(plane, x, y, bw, bh, row, col, 1, false);
          if (plane == 0) {
            if (storeRefinedMvs) {
              this._MotionFieldMotionVectorStorage(row, col, tipSize, this._lumaUseOptflowRefinement ? 1 : 2);
            } else {
              this._MotionFieldMotionVectorStorage(row, col, tipSize, 0);
            }
          }
        }
      }
    }
  }

  /// <summary>7.11.2, Find mode context process.</summary>
  private void _FindModeCtx(bool isCompound) {
    this._newMvCount = 0;
    this._warpMvCount = 0;
    this._warpSampleFound[0] = 0;
    this._warpSampleFound[1] = 0;
    var bw4 = Num4x4BlocksWide[this._miSize];
    var bh4 = Num4x4BlocksHigh[this._miSize];
    var isSbBorder = (this._miRow & (Num4x4BlocksHigh[this._sbSize] - 1)) == 0 ? 1 : 0;
    this._ScanPointWarpCtx(bh4 - 1, -1);
    var leftA = this._ScanPointCtx(bh4 - 1, -1, isCompound);
    this._ScanPointWarpCtx(-1, isSbBorder != 0 ? Math.Max(0, bw4 - 2) : bw4 - 1);
    var aboveA = this._ScanPointCtx(-1, bw4 - 1, isCompound);
    this._ScanPointWarpCtx(0, -1);
    var leftB = this._ScanPointCtx(0, -1, isCompound);
    if (bw4 >= (isSbBorder != 0 ? 4 : 2)) {
      this._ScanPointWarpCtx(-1, 0);
    }
    var aboveB = this._ScanPointCtx(-1, 0, isCompound);
    var nearestMatch = ((aboveA || aboveB) ? 1 : 0) + ((leftA || leftB) ? 1 : 0);
    this._newMvContext = nearestMatch + ((this._newMvCount > 0) ? 2 : 0);
  }

  /// <summary>7.11.3, Scan point context process.</summary>
  private bool _ScanPointCtx(int deltaRow, int deltaCol, bool isCompound) {
    var mvRow = this._miRow + deltaRow;
    var mvCol = this._miCol + deltaCol;
    var found = 0;
    if (this._IsInside(mvRow, mvCol)) {
      if (this._isInters[mvRow][mvCol] != 0) {
        var candMode = this._yModes[mvRow][mvCol];
        if (!isCompound) {
          for (var candList = 0; candList < 2 - (this._useIntrabc ? 1 : 0); ++candList) {
            if (this._refFrames[mvRow][mvCol * 2 + candList] == this._refFrame[0]) {
              if (this._HasNewmvForList(candMode, candList)) {
                this._newMvCount = Math.Min(3, this._newMvCount + 1);
              }
              found = 1;
              break;
            }
          }
        } else {
          if (this._refFrames[mvRow][mvCol * 2] == TipFrame && this._closestPast == this._refFrame[0] && this._closestFuture == this._refFrame[1]) {
            found = 1;
          }
          if (this._refFrames[mvRow][mvCol * 2] == this._refFrame[0] && this._refFrames[mvRow][mvCol * 2 + 1] == this._refFrame[1]) {
            found = 1;
          }
          if (found > 0) {
            if (this._HasNewmv(candMode)) {
              this._newMvCount = Math.Min(3, this._newMvCount + found);
            }
          }
        }
      }
    }
    return found > 0;
  }

  /// <summary>7.11.4, Scan point warp context process.</summary>
  private void _ScanPointWarpCtx(int deltaRow, int deltaCol) {
    var isSbBorder = (this._miRow & (Num4x4BlocksHigh[this._sbSize] - 1)) == 0;
    if (deltaRow < 0 && isSbBorder) {
      deltaCol -= this._miCol & 1;
    }
    var mvRow = this._miRow + deltaRow;
    var mvCol = this._miCol + deltaCol;
    if (this._IsInside(mvRow, mvCol) && this._IsWritten(mvRow, mvCol) && this._isInters[mvRow][mvCol] != 0) {
      if (this._refFrames[mvRow][mvCol * 2] == this._refFrame[0] || this._refFrames[mvRow][mvCol * 2 + 1] == this._refFrame[0]) {
        if (!(this._warpSampleFound[0] != 0)) {
          this._extendDeltaRow = deltaRow;
          this._extendDeltaCol = deltaCol;
        }
        this._warpSampleFound[0] = 1;
        if (this._motionModes[mvRow][mvCol] >= Localwarp) {
          ++this._warpMvCount;
        }
      }
      if (this._refFrames[mvRow][mvCol * 2] == this._refFrame[1] || this._refFrames[mvRow][mvCol * 2 + 1] == this._refFrame[1]) {
        this._warpSampleFound[1] = 1;
      }
    }
  }

  /// <summary>7.12.2, Find MV stack process.</summary>
  private void _FindMvStack(bool isCompound) {
    this._singleMvCount = 0;
    this._derivedMvCount = 0;
    this._pruneCount = 0;
    this._singlePruneCount = 0;
    this._derivedPruneCount = 0;
    this._numWarpFound = 0;
    for (var i = 0; i < MaxRefMvStackSize; ++i) {
      this._refStackRowOffset[i] = 0;
      this._refStackColOffset[i] = 0;
      for (var list = 0; list < 2; ++list) {
        for (var comp = 0; comp < 2; ++comp) {
          this._refStackMv[i][list][comp] = 0;
        }
      }
      this._refStackCwp[i] = CwpEqual;
      if (i < MaxWarpRefCandidates) {
        for (var j = 0; j < 6; ++j) {
          this._warpParamStack[i][j] = DefaultWarpParams[j];
        }
      }
    }
    var bw4 = Num4x4BlocksWide[this._miSize];
    var bh4 = Num4x4BlocksHigh[this._miSize];
    var useTemporal = (this._useRefFrameMvs && !this._useIntrabc && this._refFrame[0] != TipFrame && (this._skipMode || this._refFrame[0] != this._refFrame[1]));
    var useTemporalFirst = (this._drlReorder != DrlReorderAlways && this._useRefFrameMvs && this._refFrame[1] == None && this._IsInterRefFrame(this._refFrame[0]) && this._refFrame[0] != TipFrame && (this._origClosestFuture == None || this._origClosestPast == None) && Math.Abs(this._GetRelativeDist(this._orderHint, this._orderHints[this._refFrame[0]])) <= 2);
    var isSbBorder = (this._miRow & (Num4x4BlocksHigh[this._sbSize] - 1)) == 0 ? 1 : 0;
    this._numMvFound = 0;
    this._globalMvs[0] = this._SetupGlobalMv(0);
    if (isCompound) {
      this._globalMvs[1] = this._SetupGlobalMv(1);
    }
    if (this._deriveWrl) {
      this._GeneratePointsFromCorners(0);
    }
    if (this._deriveWrl && this._numWarpFound == 0 && Num4x4BlocksWide[this._miSize] <= 16) {
      this._GeneratePointsFromCorners(1);
    }
    if (useTemporal && useTemporalFirst) {
      this._TemporalScan(isCompound);
    }
    this._ScanPoint(bh4 - 1, -1, isCompound);
    this._ScanPoint(-1, Math.Max(0, bw4 - 1 - isSbBorder), isCompound);
    if (bh4 >= 2) {
      this._ScanPoint(0, -1, isCompound);
    }
    if (bw4 >= (isSbBorder != 0 ? 4 : 2)) {
      this._ScanPoint(-1, 0, isCompound);
    }
    if (bh4 <= 16) {
      this._ScanPoint(bh4, -1, isCompound);
    }
    if (bw4 <= 16) {
      this._ScanPoint(-1, isSbBorder != 0 ? Math.Max(2, bw4) : bw4, isCompound);
    }
    if (useTemporal && !useTemporalFirst) {
      this._TemporalScan(isCompound);
    }
    this._ScanPoint(-1, -1 - isSbBorder, isCompound);
    var numNearest = this._numMvFound;
    this._ScanCol(-3, isCompound);
    var useSort = this._drlReorder == DrlReorderAlways || (this._drlReorder == DrlReorderConstraint && !useTemporalFirst && numNearest >= 4);
    if (useSort) {
      this._SortStack(0, numNearest, isCompound);
    }
    if (isCompound) {
      this._FillMvpFromDerivedSmvp(isCompound);
    }
    if (this._enableRefmvbank) {
      this._FillMvpFromRefMvBank(isCompound);
    }
    if (!isCompound) {
      this._FillMvpFromDerivedSmvp(isCompound);
    }
    this._ExtraSearch(isCompound);
    this._ClampStack(isCompound);
  }

  private Av2Mv _SetupGlobalMv(int refList) {
    var mv = default(Av2Mv);
    mv[0] = 0;
    mv[1] = 0;
    var reference = this._refFrame[refList];
    if (reference != IntraFrame && reference != TipFrame) {
      mv = this._GetWarpMotionVector(this._gmParams[reference], this._frameMvPrecision);
    }
    return mv;
  }

  /// <summary>7.12.2.2, Get warp motion vector process.</summary>
  private Av2Mv _GetWarpMotionVector(Span<int> parameters, int precision) {
    var mv = default(Av2Mv);
    long bw = BlockWidth[this._miSize];
    long bh = BlockHeight[this._miSize];
    long x = (long)this._miCol * MiSize + bw / 2 - 1;
    long y = (long)this._miRow * MiSize + bh / 2 - 1;
    long xc = (parameters[2] - (1 << WarpedmodelPrecBits)) * x + parameters[3] * y + parameters[0];
    long yc = parameters[4] * x + (parameters[5] - (1 << WarpedmodelPrecBits)) * y + parameters[1];
    if (precision == MvPrecisionEighthPel) {
      mv[0] = (int)Round2Signed(yc, WarpedmodelPrecBits - 3);
      mv[1] = (int)Round2Signed(xc, WarpedmodelPrecBits - 3);
    } else {
      mv[0] = (int)(Round2Signed(yc, WarpedmodelPrecBits - 2) * 2);
      mv[1] = (int)(Round2Signed(xc, WarpedmodelPrecBits - 2) * 2);
    }
    mv[0] = Clip3(MvLow + 1, MvUpp - 1, mv[0]);
    mv[1] = Clip3(MvLow + 1, MvUpp - 1, mv[1]);
    mv[0] = this._ClampMvRow(mv[0]);
    mv[1] = this._ClampMvCol(mv[1]);
    if (precision < MvPrecisionHalfPel) {
      this._LowerMvPrecision(precision, ref mv);
    }
    return mv;
  }

  /// <summary>7.7, Get ref frames process.</summary>
  private int _FirstSlotWithRef(int i) {
    if (!(this._refValid[i] != 0)) {
      return 0;
    }
    for (var j = 0; j < i; ++j) {
      if (this._refValid[j] != 0 && this._refCounter[j] == this._refCounter[i]) {
        return 0;
      }
    }
    return 1;
  }

  /// <summary>7.7, Get ref frames process.</summary>
  private bool _ValidRefFrameSize(int checkRes, int slot) {
    if (!(checkRes != 0)) {
      return true;
    }
    return (2 * this._frameWidth >= this._refFrameWidth[slot] && 2 * this._frameHeight >= this._refFrameHeight[slot] && this._frameWidth <= 16 * this._refFrameWidth[slot] && this._frameHeight <= 16 * this._refFrameHeight[slot]);
  }

  /// <summary>7.7, Get ref frames process.</summary>
  private int _NewScoreOrDist(int d, int score, int mLayer) {
    for (var i = 0; i < this._nRanked; ++i) {
      if (this._scoresOrderHint[i] == d && this._scoresScore[i] == score && mLayer == this._scoresLayer[i]) {
        return 0;
      }
    }
    return 1;
  }

  /// <summary>7.7, Get ref frames process.</summary>
  private int _GetUnmappedRef(int qThresh) {
    var nPast = 0;
    var nFuture = 0;
    var maxPastDistance = 0;
    var maxFutureDistance = 0;
    var pastIdx = 0;
    var futureIdx = 0;
    for (var i = 0; i < this._nRanked; ++i) {
      if (this._scoresBaseQIdx[i] >= qThresh) {
        var d = this._scoresDistance[i];
        if (d > 0) {
          if (d > maxPastDistance) {
            maxPastDistance = d;
            pastIdx = i;
          }
          ++nPast;
        } else if (d < 0) {
          if (-d > maxFutureDistance) {
            maxFutureDistance = -d;
            futureIdx = i;
          }
          ++nFuture;
        }
      }
    }
    if (nPast > nFuture) {
      return pastIdx;
    }
    if (nPast < nFuture) {
      return futureIdx;
    }
    if (nPast > 0) {
      return maxPastDistance >= maxFutureDistance ? pastIdx : futureIdx;
    }
    return -1;
  }

  /// <summary>7.7, Get ref frames process.</summary>
  private void _BubbleSortRefScores() {
    for (var i = this._nRanked - 1; i > 0; --i) {
      for (var j = 0; j < i; ++j) {
        if (this._scoresScore[j] > this._scoresScore[j + 1]) {
          var index = this._scoresIndex[j];
          var score = this._scoresScore[j];
          var displayOrder = this._scoresOrderHint[j];
          var distance = this._scoresDistance[j];
          var baseQIdx = this._scoresBaseQIdx[j];
          this._scoresIndex[j] = this._scoresIndex[j + 1];
          this._scoresScore[j] = this._scoresScore[j + 1];
          this._scoresOrderHint[j] = this._scoresOrderHint[j + 1];
          this._scoresDistance[j] = this._scoresDistance[j + 1];
          this._scoresBaseQIdx[j] = this._scoresBaseQIdx[j + 1];
          this._scoresIndex[j + 1] = index;
          this._scoresScore[j + 1] = score;
          this._scoresOrderHint[j + 1] = displayOrder;
          this._scoresDistance[j + 1] = distance;
          this._scoresBaseQIdx[j + 1] = baseQIdx;
        }
      }
    }
  }

  /// <summary>7.9.1, General.</summary>
  private void _TopoSortRefs(int rf) {
    if (this._motionFieldVisited[rf] != 0) {
      return;
    }
    this._motionFieldVisited[rf] = 1;
    var refIdx = this._refFrameIdx[rf];
    if (this._refFrameType[refIdx] == InterFrame) {
      for (var i = 0; i < this._refNumTotalRefs[refIdx]; ++i) {
        if (this._savedOrderHints[refIdx][i] != RestrictedOh) {
          for (var j = 0; j < this._numTotalRefs; ++j) {
            if (this._orderHints[j] == this._savedOrderHints[refIdx][i] && !(this._IsRefOverlay(j) != 0)) {
              this._TopoSortRefs(j);
              break;
            }
          }
        }
      }
    }
    this._motionFieldDepth[rf] = this._motionFieldStackCount;
    this._motionFieldStack[this._motionFieldStackCount] = rf;
    ++this._motionFieldStackCount;
  }

  /// <summary>7.9.1, General.</summary>
  private int _IsRefOverlay(int reference) {
    var refIdx = this._refFrameIdx[reference];
    for (var i = 0; i < this._refNumTotalRefs[refIdx]; ++i) {
      if (this._savedOrderHints[refIdx][i] == this._refOrderHint[refIdx]) {
        return 1;
      }
    }
    return 0;
  }

  /// <summary>7.9.1, General.</summary>
  private int _HasFutureRef(int reference) {
    if (this._orderHints[reference] == RestrictedOh) {
      return 0;
    }
    var refIdx = this._refFrameIdx[reference];
    for (var i = 0; i < this._refNumTotalRefs[refIdx]; ++i) {
      if (this._savedOrderHints[refIdx][i] != RestrictedOh && this._savedOrderHints[refIdx][i] > this._refOrderHint[refIdx]) {
        return 1;
      }
    }
    return 0;
  }

  /// <summary>7.9.1, General.</summary>
  private int _HasPastRef(int reference) {
    if (this._orderHints[reference] == RestrictedOh) {
      return 0;
    }
    var refIdx = this._refFrameIdx[reference];
    for (var i = 0; i < this._refNumTotalRefs[refIdx]; ++i) {
      if (this._savedOrderHints[refIdx][i] != RestrictedOh && this._savedOrderHints[refIdx][i] < this._refOrderHint[refIdx]) {
        return 1;
      }
    }
    return 0;
  }

  /// <summary>7.9.1, General.</summary>
  private int _GetDistToClosestInterpRef(int startFrame, int findForwardRef) {
    var absClosestRefOffset = 0x7fffffff;
    var startIdx = this._refFrameIdx[startFrame];
    if (!this._IsRefMotionFieldEligible(startIdx)) {
      return 0x7fffffff;
    }
    for (var reference = 0; reference < this._refNumTotalRefs[startIdx]; ++reference) {
      if (this._savedOrderHints[startIdx][reference] != RestrictedOh) {
        var refOffset = this._savedOrderHints[startIdx][reference];
        var startToRefOffset = this._GetRelativeDist(this._orderHints[startFrame], refOffset);
        var curToRefOffset = this._GetRelativeDist(this._orderHint, refOffset);
        var absStartToRefOffset = Math.Abs(startToRefOffset);
        var isTwoSides = findForwardRef != 0 ? (startToRefOffset > 0 && curToRefOffset > 0) : (startToRefOffset < 0 && curToRefOffset < 0);
        if (isTwoSides) {
          absClosestRefOffset = Math.Min(absClosestRefOffset, absStartToRefOffset);
        }
      }
    }
    return absClosestRefOffset;
  }

  /// <summary>7.9.1, General.</summary>
  private bool _IsRefMotionFieldEligibleByFrameSize(int srcIdx) {
    return this._refFrameWidth[srcIdx] == this._frameWidth && this._refFrameHeight[srcIdx] == this._frameHeight;
  }

  /// <summary>7.9.1, General.</summary>
  private bool _IsRefMotionFieldEligibleByFrameType(int srcIdx) {
    return this._refFrameType[srcIdx] != IntraOnlyFrame && this._refFrameType[srcIdx] != KeyFrame;
  }

  /// <summary>7.9.1, General.</summary>
  private bool _IsRefMotionFieldEligible(int srcIdx) {
    return this._IsRefMotionFieldEligibleByFrameType(srcIdx) && this._IsRefMotionFieldEligibleByFrameSize(srcIdx);
  }

  /// <summary>7.9.1, General.</summary>
  private int _RecordTipProjection(int reference, int isBwd, int targetFrame, int processCount) {
    return this._RecordProjectionWithType(1, reference, isBwd, targetFrame, TipMfmvStackSize, processCount);
  }

  /// <summary>7.9.1, General.</summary>
  private int _RecordProjection(int reference, int isBwd, int processCount) {
    return this._RecordProjectionWithType(0, reference, isBwd, -1, TipMfmvStackSize, processCount);
  }

  private int _RecordProjectionWithType(int doingTip, int reference, int isBwd, int targetFrame, int maxCheck, int processCount) {
    var refIdx = this._refFrameIdx[reference];
    if (!this._IsRefMotionFieldEligible(refIdx)) {
      return processCount;
    }
    var refToCur = this._GetRelativeDist(this._orderHints[reference], this._orderHint);
    if (Math.Abs(refToCur) > MaxFrameDistance) {
      return processCount;
    }
    if (this._useBru) {
      if (this._bruRef == reference || (doingTip != 0 && this._bruRef == targetFrame)) {
        return processCount;
      }
    }
    if (doingTip != 0) {
      isBwd = (this._orderHints[reference] < this._orderHints[targetFrame] ? 1 : 0);
    }
    if (processCount >= maxCheck || this._motionFieldChecked[reference][isBwd] != 0) {
      return processCount;
    }
    this._motionFieldChecked[reference][isBwd] = 1;
    var c = processCount;
    this._motionFieldRef[c] = reference;
    this._motionFieldBwd[c] = isBwd;
    this._motionFieldTargetFrame[c] = targetFrame;
    ++processCount;
    return processCount;
  }

  /// <summary>7.9.2, Fill trajectory motion vector gap process.</summary>
  private void _FillTrajMv(int rf, int y8, int x8, int dy, int dx) {
    var w8 = this._miCols >> 1;
    var h8 = this._miRows >> 1;
    if (!(this._trajValid[rf][y8][x8] != 0) || y8 + dy == h8 || x8 + dx == w8) {
      return;
    }
    var count = 1;
    var avgMv = this._trajMv[rf][y8][x8];
    var rAvail = dx > 0 && this._TmvpAvail(x8, x8 + 2, w8) && this._trajValid[rf][y8][x8 + 2] != 0;
    var bAvail = dy > 0 && this._TmvpAvail(y8, y8 + 2, h8) && this._trajValid[rf][y8 + 2][x8] != 0;
    var brAvail = dy > 0 && dx > 0 && this._TmvpAvail(x8, x8 + 2, w8) && this._TmvpAvail(y8, y8 + 2, h8) && this._trajValid[rf][y8 + 2][x8 + 2] != 0;
    if (rAvail) {
      ++count;
      for (var c = 0; c < 2; ++c) {
        avgMv[c] += this._trajMv[rf][y8][x8 + 2][c];
      }
    }
    if (bAvail) {
      ++count;
      for (var c = 0; c < 2; ++c) {
        avgMv[c] += this._trajMv[rf][y8 + 2][x8][c];
      }
    }
    if (brAvail) {
      ++count;
      for (var c = 0; c < 2; ++c) {
        avgMv[c] += this._trajMv[rf][y8 + 2][x8 + 2][c];
      }
    }
    for (var c = 0; c < 2; ++c) {
      this._trajMv[rf][y8 + dy][x8 + dx][c] = this._CalcAvg(avgMv[c], count);
    }
    this._trajValid[rf][y8 + dy][x8 + dx] = 1;
  }

  /// <summary>7.9.2, Fill trajectory motion vector gap process.</summary>
  private int _GetTmvpShift() {
    if (this._sbSize == Block64x64 || this._projStep == 1) {
      return 3;
    } else {
      return 4;
    }
  }

  /// <summary>7.9.2, Fill trajectory motion vector gap process.</summary>
  private int _GetTmvpUnit(int x8) {
    return x8 >> this._GetTmvpShift();
  }

  /// <summary>7.9.2, Fill trajectory motion vector gap process.</summary>
  private int _GetTmvpPhase(int x8) {
    return this._GetTmvpUnit(x8) % 3;
  }

  /// <summary>7.9.2, Fill trajectory motion vector gap process.</summary>
  private bool _TmvpAvail(int base8, int loc8, int max8) {
    if (loc8 >= max8) {
      return false;
    }
    return this._GetTmvpUnit(base8) == this._GetTmvpUnit(loc8);
  }

  /// <summary>7.9.3, Projection process.</summary>
  private void _CheckTrajIntersect(int srcFrame, int x8, int y8, int endFrame, Av2Mv mv) {
    var posValid = false;
    var posX8 = 0;
    var posY8 = 0;
    var endX8 = 0;
    var endY8 = 0;
    if (endFrame == None) {
      return;
    }
    for (var k = 0; k < 3; ++k) {
      if (this._trajPosValid[k][srcFrame][y8][x8] != 0) {
        var trajY8 = this._trajPos[k][srcFrame][y8][x8 * 2];
        var trajX8 = this._trajPos[k][srcFrame][y8][x8 * 2 + 1];
        if (!(this._trajValid[endFrame][trajY8][trajX8] != 0)) {
          for (var c = 0; c < 2; ++c) {
            var v = this._trajMv[srcFrame][trajY8][trajX8][c] + mv[c];
            this._trajMv[endFrame][trajY8][trajX8][c] = Clip3(-RefmvsLimit, RefmvsLimit, v);
          }
          this._trajValid[endFrame][trajY8][trajX8] = 1;
          var result1 = this._GetSampledPosition(trajX8, trajY8, 1, this._trajMv[endFrame][trajY8][trajX8]);
          posValid = result1.Item1 != 0;
          posX8 = result1.Item2;
          posY8 = result1.Item3;
          posValid = this._CheckBlockPosition(posValid, posX8, posY8, trajX8, trajY8);
          if (posValid) {
            this._trajPos[k][endFrame][posY8][posX8 * 2] = trajY8;
            this._trajPos[k][endFrame][posY8][posX8 * 2 + 1] = trajX8;
            this._trajPosValid[k][endFrame][posY8][posX8] = 1;
          }
        }
      }
    }
    var result2 = this._GetSampledPosition(x8, y8, 1, mv);
    posValid = result2.Item1 != 0;
    endX8 = result2.Item2;
    endY8 = result2.Item3;
    if (!posValid) {
      return;
    }
    for (var k = 0; k < 3; ++k) {
      if (this._trajPosValid[k][endFrame][endY8][endX8] != 0) {
        var trajY8 = this._trajPos[k][endFrame][endY8][endX8 * 2];
        var trajX8 = this._trajPos[k][endFrame][endY8][endX8 * 2 + 1];
        if (this._CheckBlockPosition(true, x8, y8, trajX8, trajY8) && !(this._trajValid[srcFrame][trajY8][trajX8] != 0)) {
          for (var c = 0; c < 2; ++c) {
            var v = this._trajMv[endFrame][trajY8][trajX8][c] - mv[c];
            this._trajMv[srcFrame][trajY8][trajX8][c] = Clip3(-RefmvsLimit, RefmvsLimit, v);
          }
          this._trajValid[srcFrame][trajY8][trajX8] = 1;
          var result3 = this._GetSampledPosition(trajX8, trajY8, 1, this._trajMv[srcFrame][trajY8][trajX8]);
          posValid = result3.Item1 != 0;
          posX8 = result3.Item2;
          posY8 = result3.Item3;
          posValid = this._CheckBlockPosition(posValid, posX8, posY8, trajX8, trajY8);
          if (posValid) {
            this._trajPos[k][srcFrame][posY8][posX8 * 2] = trajY8;
            this._trajPos[k][srcFrame][posY8][posX8 * 2 + 1] = trajX8;
            this._trajPosValid[k][srcFrame][posY8][posX8] = 1;
          }
        }
      }
    }
  }

  /// <summary>7.9.7, Get block position no constraint process.</summary>
  private int _ProjectNoConstraint(int v8, int delta, int dstSign, int max8) {
    var offset8 = 0;
    if (delta >= 0) {
      offset8 = delta >> (3 + 1 + MiSizeLog2);
    } else {
      offset8 = -((-delta) >> (3 + 1 + MiSizeLog2));
    }
    v8 += dstSign * offset8;
    if (v8 < 0 || v8 >= max8) {
      this._posValid = 0;
    }
    return v8;
  }

  /// <summary>7.10.5, Fill temporal motion vectors sample gap process.</summary>
  private void _FillTpl(int y8, int x8, int dy, int dx) {
    var avgMv = default(Av2Mv);
    var projMv = default(Av2Mv);
    var w8 = this._miCols >> 1;
    var h8 = this._miRows >> 1;
    if (!(this._motionFieldValid[y8][x8] != 0) || y8 + dy == h8 || x8 + dx == w8) {
      return;
    }
    var curOffset = this._motionFieldOffset[y8][x8];
    var count = 0;
    for (var c = 0; c < 2; ++c) {
      avgMv[c] = 0;
    }
    for (var i = 0; i < 4; ++i) {
      var candX = i & 1;
      var candY = i >> 1;
      var available = (dy >= candY && dx >= candX && this._TmvpAvail(x8, x8 + 2 * candX, w8) && this._TmvpAvail(y8, y8 + 2 * candY, h8) && this._motionFieldValid[y8 + 2 * candY][x8 + 2 * candX] != 0);
      if (available) {
        ++count;
        if (i == 0) {
          projMv = this._motionFieldMvs[y8 + 2 * candY][x8 + 2 * candX];
        } else {
          projMv = this._GetMvProjectionClamp(this._motionFieldMvs[y8 + 2 * candY][x8 + 2 * candX], curOffset, this._motionFieldOffset[y8 + 2 * candY][x8 + 2 * candX]);
        }
        for (var c = 0; c < 2; ++c) {
          avgMv[c] += projMv[c];
        }
      }
    }
    this._motionFieldOffset[y8 + dy][x8 + dx] = curOffset;
    for (var c = 0; c < 2; ++c) {
      this._motionFieldMvs[y8 + dy][x8 + dx][c] = this._CalcAvg(avgMv[c], count);
    }
    this._motionFieldValid[y8 + dy][x8 + dx] = 1;
  }

  /// <summary>7.10.5, Fill temporal motion vectors sample gap process.</summary>
  private int _CalcAvg(int n, int d) {
    if (d == 1) {
      return n;
    } else if (d == 2) {
      return Round2Signed(n, 1);
    } else if (d == 3) {
      return Round2Signed(n * 85, 8);
    } else {
      return Round2Signed(n, 2);
    }
  }

  /// <summary>7.11.3, Scan point context process.</summary>
  private bool _HasNewmvForList(int candMode, int refList) {
    if (candMode == NewNewmv || candMode == Newmv) {
      return true;
    }
    if (refList == 0) {
      return candMode == NewNearmv || candMode == JointNewmv;
    } else {
      return candMode == NearNewmv;
    }
  }

  /// <summary>7.12.2.4, Warp corner process.</summary>
  private Av2Mv _GetWarpMotionVectorXyPos(Span<int> mat, int posRow, int posCol) {
    var mv = default(Av2Mv);
    long y = (long)posRow * MiSize;
    long x = (long)posCol * MiSize;
    long xc = (mat[2] * x + mat[3] * y + mat[0]) - (x << WarpedmodelPrecBits);
    long yc = (mat[4] * x + mat[5] * y + mat[1]) - (y << WarpedmodelPrecBits);
    mv[0] = (int)Round2Signed(yc, WarpedmodelPrecBits - 3);
    mv[1] = (int)Round2Signed(xc, WarpedmodelPrecBits - 3);
    mv[0] = Clip3(MvLow + 1, MvUpp - 1, mv[0]);
    mv[1] = Clip3(MvLow + 1, MvUpp - 1, mv[1]);
    mv[0] = this._ClampMvRow(mv[0]);
    mv[1] = this._ClampMvCol(mv[1]);
    return mv;
  }

  /// <summary>7.12.2.5, Scan col process.</summary>
  private void _ScanPointIfValid(int deltaRow, int deltaCol, bool isCompound) {
    var mvRow = this._miRow + deltaRow;
    var mvCol = this._miCol + deltaCol;
    var mvOtherCol = this._miCol - 1;
    if (this._IsInside(mvRow, mvCol) && this._miColBase[0][mvRow][mvCol] != this._miColBase[0][mvRow][mvOtherCol]) {
      this._ScanPoint(deltaRow, deltaCol, isCompound);
    }
  }

  /// <summary>7.12.2.8, Temporal sample process.</summary>
  private Av2Mv _GetMotionFieldMv(int dst, int y8, int x8) {
    if (this._trajValid[dst][y8][x8] != 0) {
      return this._trajMv[dst][y8][x8];
    }
    var mv = this._motionFieldMvs[y8][x8];
    var refOffset = this._motionFieldOffset[y8][x8];
    var refToDst = this._GetRelativeDist(this._orderHint, this._orderHints[dst]);
    return this._GetMvProjection(mv, refToDst, refOffset);
  }

  /// <summary>7.12.2.10, Add reference motion vector process.</summary>
  private bool _IsDerivableRefFrame(Span<int> candRefFrames, int candList) {
    return candRefFrames[0] == TipFrame || this._IsInterRefFrame(candRefFrames[candList]);
  }

  /// <summary>7.12.2.14, Compound add derived process.</summary>
  private Av2Mv _GetMv(int mvRow, int mvCol, int refList, int candList) {
    var candMode = this._yModes[mvRow][mvCol];
    var candSize = this._miSizes[this._planeStart][mvRow][mvCol];
    var candRefFrame = this._refFrames[mvRow][mvCol * 2 + candList];
    var large = (Math.Min(BlockWidth[candSize], BlockHeight[candSize]) >= 8);
    if (refList >= 0 && (candMode == Globalmv || candMode == GlobalGlobalmv) && candRefFrame != TipFrame && this._gmType[candRefFrame] > Identity && large) {
      return this._globalMvs[refList];
    } else {
      return this._subMvs[mvRow][mvCol * 2 + candList];
    }
  }

  /// <summary>7.12.2.14, Compound add derived process.</summary>
  private int _CompMvInStack(Av2Mv[][] mvStack, int count, Av2Mv list0Mv, Av2Mv list1Mv) {
    if (this._derivedPruneCount < MaxDrPrNum) {
      for (var i = 0; i < count; ++i) {
        ++this._derivedPruneCount;
        if (mvStack[i][0] == list0Mv && mvStack[i][1] == list1Mv) {
          return 1;
        }
      }
    }
    return 0;
  }

  /// <summary>7.12.2.20, Extra search process.</summary>
  private void _InsertMvpCandidate(bool isCompound, int yCand, int xCand) {
    this._insertMvpCandidateCandMvs[0][0] = this._refStackMv[yCand][0][0];
    this._insertMvpCandidateCandMvs[0][1] = this._refStackMv[xCand][0][1];
    this._insertMvpCandidateCandMvs[1][0] = this._refStackMv[yCand][1][0];
    this._insertMvpCandidateCandMvs[1][1] = this._refStackMv[xCand][1][1];
    if (this._numMvFound < MaxRefMvStackSize) {
      if (this._pruneCount < MaxPrNum) {
        for (var idx = 0; idx < this._numMvFound; ++idx) {
          ++this._pruneCount;
          var match = this._insertMvpCandidateCandMvs[0][0] == this._refStackMv[idx][0][0] && this._insertMvpCandidateCandMvs[0][1] == this._refStackMv[idx][0][1];
          if (!isCompound && match) {
            return;
          }
          if (isCompound && match && this._insertMvpCandidateCandMvs[1][0] == this._refStackMv[idx][1][0] && this._insertMvpCandidateCandMvs[1][1] == this._refStackMv[idx][1][1]) {
            return;
          }
        }
      }
      this._refStackMv[this._numMvFound][0][0] = this._insertMvpCandidateCandMvs[0][0];
      this._refStackMv[this._numMvFound][0][1] = this._insertMvpCandidateCandMvs[0][1];
      this._refStackMv[this._numMvFound][1][0] = this._insertMvpCandidateCandMvs[1][0];
      this._refStackMv[this._numMvFound][1][1] = this._insertMvpCandidateCandMvs[1][1];
      ++this._numMvFound;
    }
  }

  /// <summary>7.12.2.20, Extra search process.</summary>
  private void _AddToRefBv(int dx, int dy) {
    if (this._numMvFound < this._maxBvpDrlBitsMinus1 + 2) {
      this._refStackMv[this._numMvFound][0][0] = dy << 3;
      this._refStackMv[this._numMvFound][0][1] = dx << 3;
      ++this._numMvFound;
    }
  }

  /// <summary>7.12.2.21, Fill mvp from ref mv bank process.</summary>
  private void _CheckRmbCand(Span<Av2Mv> candMvs, bool isCompound, int cwp) {
    var bw = BlockWidth[this._miSize];
    var bh = BlockHeight[this._miSize];
    if (this._pruneCount < MaxPrNum) {
      for (var idx = 0; idx < this._numMvFound; ++idx) {
        ++this._pruneCount;
        if (candMvs[0] == this._refStackMv[idx][0] && (!isCompound || candMvs[1] == this._refStackMv[idx][1])) {
          return;
        }
      }
    }
    for (var i = 0; i < 1 + (isCompound ? 1 : 0); ++i) {
      var refY = this._miRow * MiSize + (candMvs[i][0] / 8);
      var refX = this._miCol * MiSize + (candMvs[i][1] / 8);
      if (refX <= -bw || refY <= -bh || refX >= this._miCols * MiSize || refY >= this._miRows * MiSize) {
        return;
      }
    }
    for (var i = 0; i < 1 + (isCompound ? 1 : 0); ++i) {
      this._refStackMv[this._numMvFound][i][0] = candMvs[i][0];
      this._refStackMv[this._numMvFound][i][1] = candMvs[i][1];
      this._refStackCwp[this._numMvFound] = cwp;
    }
    ++this._numMvFound;
  }

  /// <summary>7.12.2.21, Fill mvp from ref mv bank process.</summary>
  private int _GetRmbListIndex(Span<int> refFrames) {
    if (!this._IsInterRefFrame(refFrames[1]) && refFrames[0] <= 5) {
      return refFrames[0];
    } else if (refFrames[0] == 0 && refFrames[1] == 0) {
      return 6;
    } else if (refFrames[0] == 0 && refFrames[1] == 1) {
      return 7;
    } else {
      return 8;
    }
  }

  /// <summary>7.12.2.22, Fill mvp from derived smvp process.</summary>
  private int _StackMatch(int idx, int derivedIdx, bool isCompound) {
    for (var lst = 0; lst <= (isCompound ? 1 : 0); ++lst) {
      for (var comp = 0; comp < 2; ++comp) {
        if (this._derivedStackMv[derivedIdx][lst][comp] != this._refStackMv[idx][lst][comp]) {
          return 0;
        }
      }
    }
    return 1;
  }

  /// <summary>7.12.3.1, General.</summary>
  private bool _AboveSampleStored(int deltaCol) {
    if (!this._IsInside(this._miRow - 1, this._miCol + deltaCol)) {
      return false;
    }
    var isSbBorder = (this._miRow & (Num4x4BlocksHigh[this._sbSize] - 1)) == 0;
    if (!isSbBorder) {
      return true;
    }
    if ((this._miCol + deltaCol) % 2 == 0) {
      return true;
    }
    var srcW4 = Num4x4BlocksWide[this._miSizes[0][this._miRow - 1][this._miCol + deltaCol]];
    if (srcW4 == 1) {
      return false;
    }
    return this._miCol + deltaCol + 1 < this._miCols;
  }
}
