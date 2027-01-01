using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  /// <summary>7.21.6, Output frame buffers process.</summary>
  private int _OutputOrdering(int i) {
    if (i < 0) {
      return this._orderHint * (this._maxMlayerId + 1) + this._obuMlayerId;
    }
    return this._refOrderHint[i] * (this._maxMlayerId + 1) + this._refMLayerId[i];
  }

  /// <summary>7.21.7.2, Random number process.</summary>
  private int _GetRandomNumber(int bits) {
    var r = this._randomRegister;
    var bit = ((r >> 0) ^ (r >> 1) ^ (r >> 3) ^ (r >> 12)) & 1;
    r = (r >> 1) | (bit << 15);
    var result = (r >> (16 - bits)) & ((1 << bits) - 1);
    this._randomRegister = r;
    return result;
  }

  /// <summary>7.21.7.4, Scaling lookup initialization process.</summary>
  private int _GetX(int plane, int i) {
    if (plane == 0 || this._grain.ChromaScalingFromLuma) {
      return this._grain.PointYValue[i];
    } else if (plane == 1) {
      return this._grain.PointCbValue[i];
    } else {
      return this._grain.PointCrValue[i];
    }
  }

  /// <summary>7.21.7.4, Scaling lookup initialization process.</summary>
  private int _GetY(int plane, int i) {
    if (plane == 0 || this._grain.ChromaScalingFromLuma) {
      return this._grain.PointYScaling[i];
    } else if (plane == 1) {
      return this._grain.PointCbScaling[i];
    } else {
      return this._grain.PointCrScaling[i];
    }
  }

  /// <summary>7.21.7.5, Add noise synthesis process.</summary>
  private int _ScaleLut(int plane, int index, int bitDepth) {
    var shift = bitDepth - 8;
    var x = index >> shift;
    var rem = index - (x << shift);
    if (x == 255) {
      return this._scalingLut[plane][x];
    } else {
      var start = this._scalingLut[plane][x];
      var end = this._scalingLut[plane][x + 1];
      return start + Round2((end - start) * rem, shift);
    }
  }

  /// <summary>7.22, Motion field motion vector storage process.</summary>
  private int _ToFullmv(int mv) {
    return (mv + 3 + ((mv >= 0) ? 1 : 0)) >> 3;
  }

  /// <summary>7.22, Motion field motion vector storage process.</summary>
  private Av2Mv[] _GetTipCand(int candRow, int candCol) {
    var refOffset = 0;
    var pastOffset = 0;
    var futureOffset = 0;
    var baseRow = this._miRowBase[0][candRow][candCol];
    var baseCol = this._miColBase[0][candRow][candCol];
    var shift = 1 + this._tipSizes16x16[candRow][candCol];
    candRow = baseRow + (((candRow - baseRow) >> shift) << shift);
    candCol = baseCol + (((candCol - baseCol) >> shift) << shift);
    var x8 = candCol >> 1;
    var y8 = candRow >> 1;
    this._getTipCandCandMvs[0][0] = 0;
    this._getTipCandCandMvs[0][1] = 0;
    this._getTipCandCandMvs[1][0] = 0;
    this._getTipCandCandMvs[1][1] = 0;
    var refX8 = Clip3(0, (this._miCols >> 1) - 1, x8);
    var refY8 = Clip3(0, (this._miRows >> 1) - 1, y8);
    if (this._motionFieldValid[refY8][refX8] != 0) {
      (refOffset, pastOffset, futureOffset) = this._GetTipOffsets();
      this._getTipCandCandMvs[0] = this._GetMvProjection(this._motionFieldMvs[refY8][refX8], pastOffset, refOffset);
      this._getTipCandCandMvs[1] = this._GetMvProjection(this._motionFieldMvs[refY8][refX8], futureOffset, refOffset);
    }
    for (var list = 0; list < 2; ++list) {
      for (var comp = 0; comp < 2; ++comp) {
        this._getTipCandCandMvs[list][comp] += this._mvs[candRow][candCol * 2][comp];
        this._getTipCandCandMvs[list][comp] = Clip3(MvLow + 1, MvUpp - 1, this._getTipCandCandMvs[list][comp]);
      }
    }
    return this._getTipCandCandMvs;
  }

  /// <summary>7.22, Motion field motion vector storage process.</summary>
  private (int, int, int) _GetTipOffsets() {
    var refOffset = 0;
    if (this._numFutureRefs > 0 && this._numPastRefs > 0) {
      refOffset = this._GetRelativeDist(this._orderHints[this._closestFuture], this._orderHints[this._closestPast]);
    } else {
      refOffset = this._GetRelativeDist(this._orderHints[this._closestPast], this._orderHints[this._closestFuture]);
    }
    var pastOffset = this._GetRelativeDist(this._orderHint, this._orderHints[this._closestPast]);
    var futureOffset = this._GetRelativeDist(this._orderHint, this._orderHints[this._closestFuture]);
    refOffset = Math.Min(refOffset, MaxFrameDistance);
    return (refOffset, pastOffset, futureOffset);
  }

  /// <summary>7.22, Motion field motion vector storage process.</summary>
  private Av2Mv _GetSubBlockWarpMv(Span<int> warpParams, int plane, long x, long y, long w, long h, int rnd) {
    var subX = 0;
    var subY = 0;
    var mv = default(Av2Mv);
    if (plane == 0) {
      subX = 0;
      subY = 0;
    } else {
      subX = this._subsamplingX;
      subY = this._subsamplingY;
    }
    long srcX = (x + (w >> 1)) << subX;
    long srcY = (y + (h >> 1)) << subY;
    long dstX = warpParams[2] * srcX + warpParams[3] * srcY + warpParams[0];
    long dstY = warpParams[4] * srcX + warpParams[5] * srcY + warpParams[1];
    if (rnd != 0) {
      mv[0] = (int)Round2Signed(dstY - (srcY << WarpedmodelPrecBits), WarpedmodelPrecBits - 3);
      mv[1] = (int)Round2Signed(dstX - (srcX << WarpedmodelPrecBits), WarpedmodelPrecBits - 3);
    } else {
      mv[0] = (int)((dstY - (srcY << WarpedmodelPrecBits)) >> (WarpedmodelPrecBits - 3));
      mv[1] = (int)((dstX - (srcX << WarpedmodelPrecBits)) >> (WarpedmodelPrecBits - 3));
    }
    mv[0] = Clip3(MvLow + 1, MvUpp - 1, mv[0]);
    mv[1] = Clip3(MvLow + 1, MvUpp - 1, mv[1]);
    return mv;
  }

  /// <summary>7.22, Motion field motion vector storage process.</summary>
  private int _CompressionMv(int v) {
    var a = Math.Abs(v);
    var stepLog2 = Math.Max(0, FloorLog2(a) - 4);
    var c = (a >> stepLog2) + (stepLog2 << 4);
    return v < 0 ? -c : c;
  }

  /// <summary>7.22, Motion field motion vector storage process.</summary>
  private int _UncompressionMv(int v) {
    var c = Math.Abs(v);
    var stepLog2 = Math.Max(0, (c >> 4) - 1);
    var a = (c - (stepLog2 << 4)) << stepLog2;
    return v < 0 ? -a : a;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private bool _CheckBackward(int refFrame) {
    if (refFrame == TipFrame) {
      return true;
    }
    return this._IsInterRefFrame(refFrame) && this._frameDistance[refFrame] < 0;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _CountRefs(int frameType) {
    var c = 0;
    for (var n = 0; n < this._nNumBuf; ++n) {
      for (var list = 0; list < 2; ++list) {
        if (this._nRefFrame[n][list] == frameType) {
          ++c;
        }
      }
    }
    return c;
  }

  /// <summary>8.3.2, Cdf selection process.</summary>
  private int _GetTxClass(int txType) {
    if ((txType == VDct) || (txType == VAdst) || (txType == VFlipadst)) {
      return TxClassVert;
    } else if ((txType == HDct) || (txType == HAdst) || (txType == HFlipadst)) {
      return TxClassHoriz;
    } else {
      return TxClass2d;
    }
  }
}
