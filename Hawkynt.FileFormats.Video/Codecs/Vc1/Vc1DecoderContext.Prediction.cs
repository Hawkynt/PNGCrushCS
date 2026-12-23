using System;

namespace FileFormat.Codecs.Vc1;

// Motion vector prediction, converted from FFmpeg's libavcodec/vc1_pred.c and the inline scale_mv of vc1_pred.h
// (LGPL-2.1-or-later, see THIRD-PARTY-NOTICE.FFmpeg-VC1.txt).
internal sealed partial class Vc1DecoderContext {

  /// <summary>Clamps <paramref name="value"/> to [<paramref name="min"/>, <paramref name="max"/>] (FFmpeg's <c>av_clip</c>).</summary>
  private static int _Clip(int value, int min, int max) {
    if (value < min)
      return min;
    if (value > max)
      return max;
    return value;
  }

  /// <summary>The median of three values (FFmpeg's <c>mid_pred</c>).</summary>
  private static int _MidPred(int a, int b, int c) {
    if (a > b) {
      if (c > b) {
        if (c > a)
          b = a;
        else
          b = c;
      }
    } else {
      if (b > c) {
        if (c > a)
          b = c;
        else
          b = a;
      }
    }

    return b;
  }

  /// <summary>
  /// Scales a co-located motion vector component by BFRACTION for direct-mode B prediction (FFmpeg's
  /// <c>scale_mv</c>, SMPTE 421M 8.4.5.4).
  /// </summary>
  internal static int ScaleMv(int value, int bfrac, int inv, int qs) {
    var n = bfrac;
    if (inv != 0)
      n -= 256;
    if (qs == 0)
      return 2 * ((value * n + 255) >> 9);
    return (value * n + 128) >> 8;
  }

  /// <summary>Scales a horizontal predictor from the opposite-field to the same-field reference (FFmpeg's <c>scaleforsame_x</c>).</summary>
  private int _ScaleForSameX(int n, int dir) {
    int refdist;
    var tableIndex = dir ^ this.SecondField;

    if (this.PictType != PictureTypeB)
      refdist = this.Refdist;
    else
      refdist = dir != 0 ? this.Brfd : this.Frfd;
    if (refdist > 3)
      refdist = 3;
    var scalesame1 = Vc1Data.FieldMvpredScales[tableIndex][1][refdist];
    var scalesame2 = Vc1Data.FieldMvpredScales[tableIndex][2][refdist];
    var scalezone1X = Vc1Data.FieldMvpredScales[tableIndex][3][refdist];
    var zone1offsetX = Vc1Data.FieldMvpredScales[tableIndex][5][refdist];

    int scaledvalue;
    if (Math.Abs(n) > 255)
      scaledvalue = n;
    else if (Math.Abs(n) < scalezone1X)
      scaledvalue = (n * scalesame1) >> 8;
    else if (n < 0)
      scaledvalue = ((n * scalesame2) >> 8) - zone1offsetX;
    else
      scaledvalue = ((n * scalesame2) >> 8) + zone1offsetX;

    return _Clip(scaledvalue, -this.RangeX, this.RangeX - 1);
  }

  /// <summary>Scales a vertical predictor from the opposite-field to the same-field reference (FFmpeg's <c>scaleforsame_y</c>).</summary>
  private int _ScaleForSameY(int n, int dir) {
    int refdist;
    var tableIndex = dir ^ this.SecondField;

    if (this.PictType != PictureTypeB)
      refdist = this.Refdist;
    else
      refdist = dir != 0 ? this.Brfd : this.Frfd;
    if (refdist > 3)
      refdist = 3;
    var scalesame1 = Vc1Data.FieldMvpredScales[tableIndex][1][refdist];
    var scalesame2 = Vc1Data.FieldMvpredScales[tableIndex][2][refdist];
    var scalezone1Y = Vc1Data.FieldMvpredScales[tableIndex][4][refdist];
    var zone1offsetY = Vc1Data.FieldMvpredScales[tableIndex][6][refdist];

    int scaledvalue;
    if (Math.Abs(n) > 63)
      scaledvalue = n;
    else if (Math.Abs(n) < scalezone1Y)
      scaledvalue = (n * scalesame1) >> 8;
    else if (n < 0)
      scaledvalue = ((n * scalesame2) >> 8) - zone1offsetY;
    else
      scaledvalue = ((n * scalesame2) >> 8) + zone1offsetY;

    if (this.CurFieldType != 0 && this.RefFieldType[dir] == 0)
      return _Clip(scaledvalue, -this.RangeY / 2 + 1, this.RangeY / 2);
    return _Clip(scaledvalue, -this.RangeY / 2, this.RangeY / 2 - 1);
  }

  /// <summary>Scales a horizontal predictor of the first B field to the opposite field (FFmpeg's <c>scaleforopp_x</c>).</summary>
  private int _ScaleForOppX(int n) {
    var brfd = Math.Min(this.Brfd, 3);
    var scalezone1X = Vc1Data.BFieldMvpredScales[3][brfd];
    var zone1offsetX = Vc1Data.BFieldMvpredScales[5][brfd];
    var scaleopp1 = Vc1Data.BFieldMvpredScales[1][brfd];
    var scaleopp2 = Vc1Data.BFieldMvpredScales[2][brfd];

    int scaledvalue;
    if (Math.Abs(n) > 255)
      scaledvalue = n;
    else if (Math.Abs(n) < scalezone1X)
      scaledvalue = (n * scaleopp1) >> 8;
    else if (n < 0)
      scaledvalue = ((n * scaleopp2) >> 8) - zone1offsetX;
    else
      scaledvalue = ((n * scaleopp2) >> 8) + zone1offsetX;

    return _Clip(scaledvalue, -this.RangeX, this.RangeX - 1);
  }

  /// <summary>Scales a vertical predictor of the first B field to the opposite field (FFmpeg's <c>scaleforopp_y</c>).</summary>
  private int _ScaleForOppY(int n, int dir) {
    var brfd = Math.Min(this.Brfd, 3);
    var scalezone1Y = Vc1Data.BFieldMvpredScales[4][brfd];
    var zone1offsetY = Vc1Data.BFieldMvpredScales[6][brfd];
    var scaleopp1 = Vc1Data.BFieldMvpredScales[1][brfd];
    var scaleopp2 = Vc1Data.BFieldMvpredScales[2][brfd];

    int scaledvalue;
    if (Math.Abs(n) > 63)
      scaledvalue = n;
    else if (Math.Abs(n) < scalezone1Y)
      scaledvalue = (n * scaleopp1) >> 8;
    else if (n < 0)
      scaledvalue = ((n * scaleopp2) >> 8) - zone1offsetY;
    else
      scaledvalue = ((n * scaleopp2) >> 8) + zone1offsetY;

    if (this.CurFieldType != 0 && this.RefFieldType[dir] == 0)
      return _Clip(scaledvalue, -this.RangeY / 2 + 1, this.RangeY / 2);
    return _Clip(scaledvalue, -this.RangeY / 2, this.RangeY / 2 - 1);
  }

  /// <summary>Scales a field predictor to the same-polarity reference (FFmpeg's <c>scaleforsame</c>, SMPTE 421M 10.3.5.4.3.4).</summary>
  private int _ScaleForSame(int n, int dim, int dir) {
    var hpel = 1 - this.QuarterSample;

    n >>= hpel;
    if (this.PictType != PictureTypeB || this.SecondField != 0 || dir == 0) {
      if (dim != 0)
        n = this._ScaleForSameY(n, dir) * (1 << hpel);
      else
        n = this._ScaleForSameX(n, dir) * (1 << hpel);
      return n;
    }

    var brfd = Math.Min(this.Brfd, 3);
    var scalesame = Vc1Data.BFieldMvpredScales[0][brfd];

    n = ((n * scalesame) >> 8) * (1 << hpel);
    return n;
  }

  /// <summary>Scales a field predictor to the opposite-polarity reference (FFmpeg's <c>scaleforopp</c>, SMPTE 421M 10.3.5.4.3.4).</summary>
  private int _ScaleForOpp(int n, int dim, int dir) {
    int refdist;
    var hpel = 1 - this.QuarterSample;

    n >>= hpel;
    if (this.PictType == PictureTypeB && this.SecondField == 0 && dir == 1) {
      if (dim != 0)
        n = this._ScaleForOppY(n, dir) * (1 << hpel);
      else
        n = this._ScaleForOppX(n) * (1 << hpel);
      return n;
    }

    if (this.PictType != PictureTypeB)
      refdist = this.Refdist;
    else
      refdist = dir != 0 ? this.Brfd : this.Frfd;
    refdist = Math.Min(refdist, 3);
    var scaleopp = Vc1Data.FieldMvpredScales[dir ^ this.SecondField][0][refdist];

    n = ((n * scaleopp) >> 8) * (1 << hpel);
    return n;
  }

  /// <summary>
  /// Predicts the motion vector of block <paramref name="n"/> of a progressive or field-picture macroblock, adds the
  /// differential and stores it (FFmpeg's <c>ff_vc1_pred_mv</c>, SMPTE 421M 8.3.5.3 and 10.3.5.4).
  /// </summary>
  /// <remarks><paramref name="isIntra"/> holds the per-block intra flags; callers pass <see cref="MbType"/>.</remarks>
  internal void PredMv(int n, int dmvX, int dmvY, int mv1, int rX, int rY, Vc1OffsetArray<byte> isIntra, int predFlag, int dir) {
    var picture = this.CurPic!;
    var off = 0;
    int px, py;
    int sum;
    int numSamefield = 0, numOppfield = 0;
    int opposite, aF, bF, cF;
    Span<short> fieldPredA = stackalloc short[2];
    Span<short> fieldPredB = stackalloc short[2];
    Span<short> fieldPredC = stackalloc short[2];
    var yBias = 0;

    int mixedmvPic;
    if (this.MvMode == MvPmodeMixedMv || (this.MvMode == MvPmodeIntensityComp && this.MvMode2 == MvPmodeMixedMv))
      mixedmvPic = 1;
    else
      mixedmvPic = 0;

    // scale MV difference to be quad-pel
    if (this.QuarterSample == 0) {
      dmvX *= 2;
      dmvY *= 2;
    }

    var wrap = this.B8Stride;
    var xy = this.BlockIndex[n];
    var mv0 = picture.MotionVal[0];
    var mv1Field = picture.MotionVal[1];
    var mvDir = picture.MotionVal[dir];
    var mvF = this.MvF[dir];
    var bo = this.BlocksOff;

    if (this.MbIntra != 0) {
      this.Mv[0, n, 0] = mv0[xy + bo, 0] = 0;
      this.Mv[0, n, 1] = mv0[xy + bo, 1] = 0;
      mv1Field[xy + bo, 0] = 0;
      mv1Field[xy + bo, 1] = 0;
      if (mv1 != 0) {
        // duplicate motion data for 1-MV block
        mv0[xy + 1 + bo, 0] = 0;
        mv0[xy + 1 + bo, 1] = 0;
        mv0[xy + wrap + bo, 0] = 0;
        mv0[xy + wrap + bo, 1] = 0;
        mv0[xy + wrap + 1 + bo, 0] = 0;
        mv0[xy + wrap + 1 + bo, 1] = 0;
        this.LumaMv[2 * this.MbX] = this.LumaMv[2 * this.MbX + 1] = 0;
        mv1Field[xy + 1 + bo, 0] = 0;
        mv1Field[xy + 1 + bo, 1] = 0;
        mv1Field[xy + wrap + bo, 0] = 0;
        mv1Field[xy + wrap + bo, 1] = 0;
        mv1Field[xy + wrap + 1 + bo, 0] = 0;
        mv1Field[xy + wrap + 1 + bo, 1] = 0;
      }

      return;
    }

    var aValid = !this.FirstSliceLine || n == 2 || n == 3;
    var bValid = aValid;
    var cValid = this.MbX != 0 || n == 1 || n == 3;
    if (mv1 != 0) {
      if (this.FieldMode != 0 && mixedmvPic != 0)
        off = this.MbX == this.MbWidth - 1 ? -2 : 2;
      else
        off = this.MbX == this.MbWidth - 1 ? -1 : 2;
      bValid = bValid && this.MbWidth > 1;
    } else {
      // in 4-MV mode different blocks have different B predictor position
      switch (n) {
        case 0:
          if (this.ResRtmFlag != 0)
            off = this.MbX != 0 ? -1 : 1;
          else
            off = this.MbX != 0 ? -1 : 2 * this.MbWidth - wrap - 1;
          break;
        case 1:
          off = this.MbX == this.MbWidth - 1 ? -1 : 1;
          break;
        case 2:
          off = 1;
          break;
        case 3:
          off = -1;
          break;
      }

      if (this.FieldMode != 0 && this.MbWidth == 1)
        bValid = bValid && cValid;
    }

    if (this.FieldMode != 0) {
      aValid = aValid && isIntra[xy - wrap] == 0;
      bValid = bValid && isIntra[xy - wrap + off] == 0;
      cValid = cValid && isIntra[xy - 1] == 0;
    }

    if (aValid) {
      aF = mvF[xy - wrap + bo];
      numOppfield += aF;
      numSamefield += 1 - aF;
      fieldPredA[0] = mvDir[xy - wrap + bo, 0];
      fieldPredA[1] = mvDir[xy - wrap + bo, 1];
    } else {
      fieldPredA[0] = fieldPredA[1] = 0;
      aF = 0;
    }

    if (bValid) {
      bF = mvF[xy - wrap + off + bo];
      numOppfield += bF;
      numSamefield += 1 - bF;
      fieldPredB[0] = mvDir[xy - wrap + off + bo, 0];
      fieldPredB[1] = mvDir[xy - wrap + off + bo, 1];
    } else {
      fieldPredB[0] = fieldPredB[1] = 0;
      bF = 0;
    }

    if (cValid) {
      cF = mvF[xy - 1 + bo];
      numOppfield += cF;
      numSamefield += 1 - cF;
      fieldPredC[0] = mvDir[xy - 1 + bo, 0];
      fieldPredC[1] = mvDir[xy - 1 + bo, 1];
    } else {
      fieldPredC[0] = fieldPredC[1] = 0;
      cF = 0;
    }

    if (this.FieldMode != 0) {
      if (this.Numref == 0)
        // REFFIELD determines if the last field or the second-last field is to be used as reference
        opposite = 1 - this.Reffield;
      else if (numSamefield <= numOppfield)
        opposite = 1 - predFlag;
      else
        opposite = predFlag;
    } else
      opposite = 0;

    if (opposite != 0) {
      mvF[xy + bo] = 1;
      this.RefFieldType[dir] = this.CurFieldType == 0 ? 1 : 0;
      if (aValid && aF == 0) {
        fieldPredA[0] = (short)this._ScaleForOpp(fieldPredA[0], 0, dir);
        fieldPredA[1] = (short)this._ScaleForOpp(fieldPredA[1], 1, dir);
      }

      if (bValid && bF == 0) {
        fieldPredB[0] = (short)this._ScaleForOpp(fieldPredB[0], 0, dir);
        fieldPredB[1] = (short)this._ScaleForOpp(fieldPredB[1], 1, dir);
      }

      if (cValid && cF == 0) {
        fieldPredC[0] = (short)this._ScaleForOpp(fieldPredC[0], 0, dir);
        fieldPredC[1] = (short)this._ScaleForOpp(fieldPredC[1], 1, dir);
      }
    } else {
      mvF[xy + bo] = 0;
      this.RefFieldType[dir] = this.CurFieldType;
      if (aValid && aF != 0) {
        fieldPredA[0] = (short)this._ScaleForSame(fieldPredA[0], 0, dir);
        fieldPredA[1] = (short)this._ScaleForSame(fieldPredA[1], 1, dir);
      }

      if (bValid && bF != 0) {
        fieldPredB[0] = (short)this._ScaleForSame(fieldPredB[0], 0, dir);
        fieldPredB[1] = (short)this._ScaleForSame(fieldPredB[1], 1, dir);
      }

      if (cValid && cF != 0) {
        fieldPredC[0] = (short)this._ScaleForSame(fieldPredC[0], 0, dir);
        fieldPredC[1] = (short)this._ScaleForSame(fieldPredC[1], 1, dir);
      }
    }

    if (aValid) {
      px = fieldPredA[0];
      py = fieldPredA[1];
    } else if (cValid) {
      px = fieldPredC[0];
      py = fieldPredC[1];
    } else if (bValid) {
      px = fieldPredB[0];
      py = fieldPredB[1];
    } else {
      px = 0;
      py = 0;
    }

    if (numSamefield + numOppfield > 1) {
      px = _MidPred(fieldPredA[0], fieldPredB[0], fieldPredC[0]);
      py = _MidPred(fieldPredA[1], fieldPredB[1], fieldPredC[1]);
    }

    // Pullback MV as specified in 8.3.5.3.4
    if (this.FieldMode == 0) {
      var mvLimit = mv1 != 0 ? -60 : -28;
      var qx = (this.MbX << 6) + (n == 1 || n == 3 ? 32 : 0);
      var qy = (this.MbY << 6) + (n == 2 || n == 3 ? 32 : 0);
      var limitX = (this.MbWidth << 6) - 4;
      var limitY = (this.MbHeight << 6) - 4;
      if (qx + px < mvLimit)
        px = mvLimit - qx;
      if (qy + py < mvLimit)
        py = mvLimit - qy;
      if (qx + px > limitX)
        px = limitX - qx;
      if (qy + py > limitY)
        py = limitY - qy;
    }

    if (this.FieldMode == 0 || this.PictType != PictureTypeB) {
      // Calculate hybrid prediction as specified in 8.3.5.3.5 (also 10.3.5.4.3.5)
      const int hybridmvThresh = 32;
      if (aValid && cValid) {
        if (isIntra[xy - wrap] != 0)
          sum = Math.Abs(px) + Math.Abs(py);
        else
          sum = Math.Abs(px - fieldPredA[0]) + Math.Abs(py - fieldPredA[1]);
        if (sum > hybridmvThresh) {
          if (this.Gb.GetBits1() != 0) {
            // HYBRIDPRED
            px = fieldPredA[0];
            py = fieldPredA[1];
          } else {
            px = fieldPredC[0];
            py = fieldPredC[1];
          }
        } else {
          if (isIntra[xy - 1] != 0)
            sum = Math.Abs(px) + Math.Abs(py);
          else
            sum = Math.Abs(px - fieldPredC[0]) + Math.Abs(py - fieldPredC[1]);
          if (sum > hybridmvThresh) {
            if (this.Gb.GetBits1() != 0) {
              px = fieldPredA[0];
              py = fieldPredA[1];
            } else {
              px = fieldPredC[0];
              py = fieldPredC[1];
            }
          }
        }
      }
    }

    if (this.FieldMode != 0 && this.Numref != 0)
      rY >>= 1;
    if (this.FieldMode != 0 && this.CurFieldType != 0 && this.RefFieldType[dir] == 0)
      yBias = 1;

    // store MV using signed modulus of MV range defined in 4.11
    this.Mv[dir, n, 0] = mvDir[xy + bo, 0] = (short)(((px + dmvX + rX) & ((rX << 1) - 1)) - rX);
    this.Mv[dir, n, 1] = mvDir[xy + bo, 1] = (short)(((py + dmvY + rY - yBias) & ((rY << 1) - 1)) - rY + yBias);
    if (mv1 != 0) {
      // duplicate motion data for 1-MV block
      mvDir[xy + 1 + bo, 0] = mvDir[xy + bo, 0];
      mvDir[xy + 1 + bo, 1] = mvDir[xy + bo, 1];
      mvDir[xy + wrap + bo, 0] = mvDir[xy + bo, 0];
      mvDir[xy + wrap + bo, 1] = mvDir[xy + bo, 1];
      mvDir[xy + wrap + 1 + bo, 0] = mvDir[xy + bo, 0];
      mvDir[xy + wrap + 1 + bo, 1] = mvDir[xy + bo, 1];
      mvF[xy + 1 + bo] = mvF[xy + bo];
      mvF[xy + wrap + bo] = mvF[xy + wrap + 1 + bo] = mvF[xy + bo];
    }
  }

  /// <summary>
  /// Predicts the motion vector of block <paramref name="n"/> of an interlaced frame picture macroblock, adds the
  /// differential and stores it (FFmpeg's <c>ff_vc1_pred_mv_intfr</c>, SMPTE 421M 10.7.3).
  /// </summary>
  /// <remarks><paramref name="mvn"/> is 1 for a 1-MV macroblock, 2 for a 2-field-MV macroblock, otherwise a 4-MV block.</remarks>
  internal void PredMvIntfr(int n, int dmvX, int dmvY, int mvn, int rX, int rY, int dir) {
    var picture = this.CurPic!;
    Span<int> a = stackalloc int[2];
    Span<int> b = stackalloc int[2];
    Span<int> c = stackalloc int[2];
    int px = 0, py = 0;
    int aValid = 0, bValid = 0, cValid = 0;
    int fieldA, fieldB, fieldC; // 0: same, 1: opposite
    int nAdj;
    int posB, posC;

    var wrap = this.B8Stride;
    var xy = this.BlockIndex[n];
    var mv0 = picture.MotionVal[0];
    var mv1Field = picture.MotionVal[1];
    var mvDir = picture.MotionVal[dir];
    var blkMvType = this.BlkMvType;

    if (this.MbIntra != 0) {
      this.Mv[0, n, 0] = mv0[xy, 0] = 0;
      this.Mv[0, n, 1] = mv0[xy, 1] = 0;
      mv1Field[xy, 0] = 0;
      mv1Field[xy, 1] = 0;
      if (mvn == 1) {
        // duplicate motion data for 1-MV block
        mv0[xy + 1, 0] = 0;
        mv0[xy + 1, 1] = 0;
        mv0[xy + wrap, 0] = 0;
        mv0[xy + wrap, 1] = 0;
        mv0[xy + wrap + 1, 0] = 0;
        mv0[xy + wrap + 1, 1] = 0;
        this.LumaMv[2 * this.MbX] = this.LumaMv[2 * this.MbX + 1] = 0;
        mv1Field[xy + 1, 0] = 0;
        mv1Field[xy + 1, 1] = 0;
        mv1Field[xy + wrap, 0] = 0;
        mv1Field[xy + wrap, 1] = 0;
        mv1Field[xy + wrap + 1, 0] = 0;
        mv1Field[xy + wrap + 1, 1] = 0;
      }

      return;
    }

    var off = n == 0 || n == 1 ? 1 : -1;

    // predict A
    if (this.MbX != 0 || n == 1 || n == 3) {
      if (blkMvType[xy] != 0 // current block (MB) has a field MV
          || (blkMvType[xy] == 0 && blkMvType[xy - 1] == 0)) { // or both have frame MV
        a[0] = mvDir[xy - 1, 0];
        a[1] = mvDir[xy - 1, 1];
        aValid = 1;
      } else { // current block has frame mv and cand. has field MV (so average)
        a[0] = (mvDir[xy - 1, 0] + mvDir[xy - 1 + off * wrap, 0] + 1) >> 1;
        a[1] = (mvDir[xy - 1, 1] + mvDir[xy - 1 + off * wrap, 1] + 1) >> 1;
        aValid = 1;
      }

      if ((n & 1) == 0 && this.IsIntra[this.MbX - 1] != 0) {
        aValid = 0;
        a[0] = a[1] = 0;
      }
    } else
      a[0] = a[1] = 0;

    // Predict B and C
    b[0] = b[1] = c[0] = c[1] = 0;
    if (n == 0 || n == 1 || blkMvType[xy] != 0) {
      if (!this.FirstSliceLine) {
        if (this.IsIntra[this.MbX - this.MbStride] == 0) {
          bValid = 1;
          nAdj = n | 2;
          posB = this.BlockIndex[nAdj] - 2 * wrap;
          if (blkMvType[posB] != 0 && blkMvType[xy] != 0)
            nAdj = (n & 2) | (n & 1);
          b[0] = mvDir[this.BlockIndex[nAdj] - 2 * wrap, 0];
          b[1] = mvDir[this.BlockIndex[nAdj] - 2 * wrap, 1];
          if (blkMvType[posB] != 0 && blkMvType[xy] == 0) {
            b[0] = (b[0] + mvDir[this.BlockIndex[nAdj ^ 2] - 2 * wrap, 0] + 1) >> 1;
            b[1] = (b[1] + mvDir[this.BlockIndex[nAdj ^ 2] - 2 * wrap, 1] + 1) >> 1;
          }
        }

        if (this.MbWidth > 1) {
          if (this.IsIntra[this.MbX - this.MbStride + 1] == 0) {
            cValid = 1;
            nAdj = 2;
            posC = this.BlockIndex[2] - 2 * wrap + 2;
            if (blkMvType[posC] != 0 && blkMvType[xy] != 0)
              nAdj = n & 2;
            c[0] = mvDir[this.BlockIndex[nAdj] - 2 * wrap + 2, 0];
            c[1] = mvDir[this.BlockIndex[nAdj] - 2 * wrap + 2, 1];
            if (blkMvType[posC] != 0 && blkMvType[xy] == 0) {
              c[0] = (1 + c[0] + mvDir[this.BlockIndex[nAdj ^ 2] - 2 * wrap + 2, 0]) >> 1;
              c[1] = (1 + c[1] + mvDir[this.BlockIndex[nAdj ^ 2] - 2 * wrap + 2, 1]) >> 1;
            }

            if (this.MbX == this.MbWidth - 1) {
              if (this.IsIntra[this.MbX - this.MbStride - 1] == 0) {
                cValid = 1;
                nAdj = 3;
                posC = this.BlockIndex[3] - 2 * wrap - 2;
                if (blkMvType[posC] != 0 && blkMvType[xy] != 0)
                  nAdj = n | 1;
                c[0] = mvDir[this.BlockIndex[nAdj] - 2 * wrap - 2, 0];
                c[1] = mvDir[this.BlockIndex[nAdj] - 2 * wrap - 2, 1];
                if (blkMvType[posC] != 0 && blkMvType[xy] == 0) {
                  c[0] = (1 + c[0] + mvDir[this.BlockIndex[1] - 2 * wrap - 2, 0]) >> 1;
                  c[1] = (1 + c[1] + mvDir[this.BlockIndex[1] - 2 * wrap - 2, 1]) >> 1;
                }
              } else
                cValid = 0;
            }
          }
        }
      }
    } else {
      posB = this.BlockIndex[1];
      bValid = 1;
      b[0] = mvDir[posB, 0];
      b[1] = mvDir[posB, 1];
      posC = this.BlockIndex[0];
      cValid = 1;
      c[0] = mvDir[posC, 0];
      c[1] = mvDir[posC, 1];
    }

    var totalValid = aValid + bValid + cValid;

    // check if predictor A is out of bounds
    if (this.MbX == 0 && !(n == 1 || n == 3))
      a[0] = a[1] = 0;

    // check if predictor B is out of bounds
    if ((this.FirstSliceLine && blkMvType[xy] != 0) || (this.FirstSliceLine && (n & 2) == 0))
      b[0] = b[1] = c[0] = c[1] = 0;

    if (blkMvType[xy] == 0) {
      if (this.MbWidth == 1) {
        px = b[0];
        py = b[1];
      } else if (totalValid >= 2) {
        px = _MidPred(a[0], b[0], c[0]);
        py = _MidPred(a[1], b[1], c[1]);
      } else if (totalValid != 0) {
        if (aValid != 0) {
          px = a[0];
          py = a[1];
        } else if (bValid != 0) {
          px = b[0];
          py = b[1];
        } else {
          px = c[0];
          py = c[1];
        }
      }
    } else {
      if (aValid != 0)
        fieldA = (a[1] & 4) != 0 ? 1 : 0;
      else
        fieldA = 0;
      if (bValid != 0)
        fieldB = (b[1] & 4) != 0 ? 1 : 0;
      else
        fieldB = 0;
      if (cValid != 0)
        fieldC = (c[1] & 4) != 0 ? 1 : 0;
      else
        fieldC = 0;

      var numOppfield = fieldA + fieldB + fieldC;
      var numSamefield = totalValid - numOppfield;
      if (totalValid == 3) {
        if (numSamefield == 3 || numOppfield == 3) {
          px = _MidPred(a[0], b[0], c[0]);
          py = _MidPred(a[1], b[1], c[1]);
        } else if (numSamefield >= numOppfield) {
          // take one MV from same field set depending on priority; the check for B may not be necessary
          px = fieldA == 0 ? a[0] : b[0];
          py = fieldA == 0 ? a[1] : b[1];
        } else {
          px = fieldA != 0 ? a[0] : b[0];
          py = fieldA != 0 ? a[1] : b[1];
        }
      } else if (totalValid == 2) {
        if (numSamefield >= numOppfield) {
          if (fieldA == 0 && aValid != 0) {
            px = a[0];
            py = a[1];
          } else if (fieldB == 0 && bValid != 0) {
            px = b[0];
            py = b[1];
          } else {
            if (cValid == 0)
              throw new System.IO.InvalidDataException("VC-1 interlaced frame motion vector prediction: no valid same-field predictor.");
            px = c[0];
            py = c[1];
          }
        } else if (fieldA != 0 && aValid != 0) {
          px = a[0];
          py = a[1];
        } else {
          if (!(fieldB != 0 && bValid != 0))
            throw new System.IO.InvalidDataException("VC-1 interlaced frame motion vector prediction: no valid opposite-field predictor.");
          px = b[0];
          py = b[1];
        }
      } else if (totalValid == 1) {
        px = aValid != 0 ? a[0] : (bValid != 0 ? b[0] : c[0]);
        py = aValid != 0 ? a[1] : (bValid != 0 ? b[1] : c[1]);
      }
    }

    // store MV using signed modulus of MV range defined in 4.11
    this.Mv[dir, n, 0] = mvDir[xy, 0] = (short)(((px + dmvX + rX) & ((rX << 1) - 1)) - rX);
    this.Mv[dir, n, 1] = mvDir[xy, 1] = (short)(((py + dmvY + rY) & ((rY << 1) - 1)) - rY);
    if (mvn == 1) {
      // duplicate motion data for 1-MV block
      mvDir[xy + 1, 0] = mvDir[xy, 0];
      mvDir[xy + 1, 1] = mvDir[xy, 1];
      mvDir[xy + wrap, 0] = mvDir[xy, 0];
      mvDir[xy + wrap, 1] = mvDir[xy, 1];
      mvDir[xy + wrap + 1, 0] = mvDir[xy, 0];
      mvDir[xy + wrap + 1, 1] = mvDir[xy, 1];
    } else if (mvn == 2) {
      // duplicate motion data for 2-Field MV block
      mvDir[xy + 1, 0] = mvDir[xy, 0];
      mvDir[xy + 1, 1] = mvDir[xy, 1];
      this.Mv[dir, n + 1, 0] = this.Mv[dir, n, 0];
      this.Mv[dir, n + 1, 1] = this.Mv[dir, n, 1];
    }
  }

  /// <summary>
  /// Predicts the forward and backward motion vectors of a progressive B macroblock, adds the differentials and
  /// stores them (FFmpeg's <c>ff_vc1_pred_b_mv</c>, SMPTE 421M 8.4.5).
  /// </summary>
  /// <remarks>
  /// <paramref name="dmvX"/> and <paramref name="dmvY"/> hold the differentials [forward, backward]; they are scaled to
  /// quarter-sample in place, as FFmpeg does.
  /// </remarks>
  internal void PredBMv(int[] dmvX, int[] dmvY, int direct, int mvtype) {
    var picture = this.CurPic!;

    if (this.FieldMode != 0)
      throw new System.IO.InvalidDataException("VC-1 progressive B motion vector prediction used in a field picture.");

    var rX = this.RangeX;
    var rY = this.RangeY;

    // scale MV difference to be quad-pel
    if (this.QuarterSample == 0) {
      dmvX[0] *= 2;
      dmvY[0] *= 2;
      dmvX[1] *= 2;
      dmvY[1] *= 2;
    }

    var wrap = this.B8Stride;
    var xy = this.BlockIndex[0];
    var mv0 = picture.MotionVal[0];
    var mv1Field = picture.MotionVal[1];

    if (this.MbIntra != 0) {
      mv0[xy, 0] = mv0[xy, 1] = mv1Field[xy, 0] = mv1Field[xy, 1] = 0;
      return;
    }

    var next = this.NextPic!.MotionVal[1];
    this.Mv[0, 0, 0] = ScaleMv(next[xy, 0], this.Bfraction, 0, this.QuarterSample);
    this.Mv[0, 0, 1] = ScaleMv(next[xy, 1], this.Bfraction, 0, this.QuarterSample);
    this.Mv[1, 0, 0] = ScaleMv(next[xy, 0], this.Bfraction, 1, this.QuarterSample);
    this.Mv[1, 0, 1] = ScaleMv(next[xy, 1], this.Bfraction, 1, this.QuarterSample);

    // Pullback predicted motion vectors as specified in 8.4.5.4
    this.Mv[0, 0, 0] = _Clip(this.Mv[0, 0, 0], -60 - (this.MbX << 6), (this.MbWidth << 6) - 4 - (this.MbX << 6));
    this.Mv[0, 0, 1] = _Clip(this.Mv[0, 0, 1], -60 - (this.MbY << 6), (this.MbHeight << 6) - 4 - (this.MbY << 6));
    this.Mv[1, 0, 0] = _Clip(this.Mv[1, 0, 0], -60 - (this.MbX << 6), (this.MbWidth << 6) - 4 - (this.MbX << 6));
    this.Mv[1, 0, 1] = _Clip(this.Mv[1, 0, 1], -60 - (this.MbY << 6), (this.MbHeight << 6) - 4 - (this.MbY << 6));
    if (direct != 0) {
      mv0[xy, 0] = (short)this.Mv[0, 0, 0];
      mv0[xy, 1] = (short)this.Mv[0, 0, 1];
      mv1Field[xy, 0] = (short)this.Mv[1, 0, 0];
      mv1Field[xy, 1] = (short)this.Mv[1, 0, 1];
      return;
    }

    if (mvtype == BmvTypeForward || mvtype == BmvTypeInterpolated) {
      this._PredBMvDirection(0, xy, wrap, out var px, out var py);
      // store MV using signed modulus of MV range defined in 4.11
      this.Mv[0, 0, 0] = ((px + dmvX[0] + rX) & ((rX << 1) - 1)) - rX;
      this.Mv[0, 0, 1] = ((py + dmvY[0] + rY) & ((rY << 1) - 1)) - rY;
    }

    if (mvtype == BmvTypeBackward || mvtype == BmvTypeInterpolated) {
      this._PredBMvDirection(1, xy, wrap, out var px, out var py);
      // store MV using signed modulus of MV range defined in 4.11
      this.Mv[1, 0, 0] = ((px + dmvX[1] + rX) & ((rX << 1) - 1)) - rX;
      this.Mv[1, 0, 1] = ((py + dmvY[1] + rY) & ((rY << 1) - 1)) - rY;
    }

    mv0[xy, 0] = (short)this.Mv[0, 0, 0];
    mv0[xy, 1] = (short)this.Mv[0, 0, 1];
    mv1Field[xy, 0] = (short)this.Mv[1, 0, 0];
    mv1Field[xy, 1] = (short)this.Mv[1, 0, 1];
  }

  /// <summary>
  /// The median prediction and pullback of one direction of <see cref="PredBMv"/> (the two identical blocks of
  /// FFmpeg's <c>ff_vc1_pred_b_mv</c>; the hybrid prediction there is disabled with <c>if (0 &amp;&amp; …)</c>).
  /// </summary>
  private void _PredBMvDirection(int dir, int xy, int wrap, out int px, out int py) {
    var field = this.CurPic!.MotionVal[dir];
    var cIndex = xy - 2;
    var aIndex = xy - wrap * 2;
    var off = this.MbX == this.MbWidth - 1 ? -2 : 2;
    var bIndex = xy - wrap * 2 + off;

    if (this.MbX == 0)
      field[cIndex, 0] = field[cIndex, 1] = 0;
    if (!this.FirstSliceLine) {
      // predictor A is not out of bounds
      if (this.MbWidth == 1) {
        px = field[aIndex, 0];
        py = field[aIndex, 1];
      } else {
        px = _MidPred(field[aIndex, 0], field[bIndex, 0], field[cIndex, 0]);
        py = _MidPred(field[aIndex, 1], field[bIndex, 1], field[cIndex, 1]);
      }
    } else if (this.MbX != 0) {
      // predictor C is not out of bounds
      px = field[cIndex, 0];
      py = field[cIndex, 1];
    } else {
      px = py = 0;
    }

    // Pullback MV as specified in 8.3.5.3.4
    var sh = this.Profile < ProfileAdvanced ? 5 : 6;
    var mvLimit = 4 - (1 << sh);
    var qx = this.MbX << sh;
    var qy = this.MbY << sh;
    var limitX = (this.MbWidth << sh) - 4;
    var limitY = (this.MbHeight << sh) - 4;
    if (qx + px < mvLimit)
      px = mvLimit - qx;
    if (qy + py < mvLimit)
      py = mvLimit - qy;
    if (qx + px > limitX)
      px = limitX - qx;
    if (qy + py > limitY)
      py = limitY - qy;
  }

  /// <summary>
  /// Predicts and stores the motion vectors of a field B macroblock or block for the current BMVTYPE (FFmpeg's
  /// <c>ff_vc1_pred_b_mv_intfi</c>, SMPTE 421M 10.4.5).
  /// </summary>
  /// <remarks>
  /// <paramref name="dmvX"/> and <paramref name="dmvY"/> hold the differentials and <paramref name="predFlag"/> the
  /// PREDFLAG of each direction, [forward, backward].
  /// </remarks>
  internal void PredBMvIntfi(int n, int[] dmvX, int[] dmvY, int mv1, int[] predFlag) {
    var dir = this.Bmvtype == BmvTypeBackward ? 1 : 0;
    var mbPos = this.MbX + this.MbY * this.MbStride;

    if (this.Bmvtype == BmvTypeDirect) {
      var picture = this.CurPic!;
      var nextPicture = this.NextPic!;
      int f;
      if (nextPicture.MbType[mbPos + this.MbOff] != MbTypeIntra) {
        var next = nextPicture.MotionVal[1];
        var co = this.BlockIndex[0] + this.BlocksOff;
        this.Mv[0, 0, 0] = ScaleMv(next[co, 0], this.Bfraction, 0, this.QuarterSample);
        this.Mv[0, 0, 1] = ScaleMv(next[co, 1], this.Bfraction, 0, this.QuarterSample);
        this.Mv[1, 0, 0] = ScaleMv(next[co, 0], this.Bfraction, 1, this.QuarterSample);
        this.Mv[1, 0, 1] = ScaleMv(next[co, 1], this.Bfraction, 1, this.QuarterSample);

        var totalOpp = this.MvFNext[0][this.BlockIndex[0] + this.BlocksOff]
                       + this.MvFNext[0][this.BlockIndex[1] + this.BlocksOff]
                       + this.MvFNext[0][this.BlockIndex[2] + this.BlocksOff]
                       + this.MvFNext[0][this.BlockIndex[3] + this.BlocksOff];
        f = totalOpp > 2 ? 1 : 0;
      } else {
        this.Mv[0, 0, 0] = this.Mv[0, 0, 1] = 0;
        this.Mv[1, 0, 0] = this.Mv[1, 0, 1] = 0;
        f = 0;
      }

      this.RefFieldType[0] = this.RefFieldType[1] = this.CurFieldType ^ f;
      for (var k = 0; k < 4; ++k) {
        var index = this.BlockIndex[k] + this.BlocksOff;
        picture.MotionVal[0][index, 0] = (short)this.Mv[0, 0, 0];
        picture.MotionVal[0][index, 1] = (short)this.Mv[0, 0, 1];
        picture.MotionVal[1][index, 0] = (short)this.Mv[1, 0, 0];
        picture.MotionVal[1][index, 1] = (short)this.Mv[1, 0, 1];
        this.MvF[0][index] = (byte)f;
        this.MvF[1][index] = (byte)f;
      }

      return;
    }

    if (this.Bmvtype == BmvTypeInterpolated) {
      this.PredMv(0, dmvX[0], dmvY[0], 1, this.RangeX, this.RangeY, this.MbType, predFlag[0], 0);
      this.PredMv(0, dmvX[1], dmvY[1], 1, this.RangeX, this.RangeY, this.MbType, predFlag[1], 1);
      return;
    }

    if (dir != 0) {
      // backward
      this.PredMv(n, dmvX[1], dmvY[1], mv1, this.RangeX, this.RangeY, this.MbType, predFlag[1], 1);
      if (n == 3 || mv1 != 0)
        this.PredMv(0, dmvX[0], dmvY[0], 1, this.RangeX, this.RangeY, this.MbType, 0, 0);
    } else {
      // forward
      this.PredMv(n, dmvX[0], dmvY[0], mv1, this.RangeX, this.RangeY, this.MbType, predFlag[0], 0);
      if (n == 3 || mv1 != 0)
        this.PredMv(0, dmvX[1], dmvY[1], 1, this.RangeX, this.RangeY, this.MbType, 0, 1);
    }
  }
}
