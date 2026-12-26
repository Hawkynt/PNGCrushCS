using System;

namespace FileFormat.Codecs.Cavs;

/// <summary>The parts of the decoding process FFmpeg keeps in <c>cavs.c</c>: deblocking, prediction and macroblock bookkeeping.</summary>
internal sealed partial class CavsDecoderCore {

  // ------------------------------------------------------------------------------------------
  // In-loop deblocking filter (ff_cavs_filter)
  // ------------------------------------------------------------------------------------------

  private static int _BoundaryStrength(CavsVector[] mv, int p, int q, bool b) {
    if (mv[p].Ref == _REF_INTRA || mv[q].Ref == _REF_INTRA)
      return 2;
    if (Math.Abs(mv[p].X - mv[q].X) >= 4 || Math.Abs(mv[p].Y - mv[q].Y) >= 4 || mv[p].Ref != mv[q].Ref)
      return 1;
    if (b) {
      p += _MV_BWD_OFFS;
      q += _MV_BWD_OFFS;
      if (Math.Abs(mv[p].X - mv[q].X) >= 4 || Math.Abs(mv[p].Y - mv[q].Y) >= 4 || mv[p].Ref != mv[q].Ref)
        return 1;
    }

    return 0;
  }

  private static int _ClipUnsigned6(int value) => value < 0 ? 0 : value > 63 ? 63 : value;

  /// <summary>The chroma quantisation parameter of <paramref name="qp"/> for plane 0 (Cb) or 1 (Cr), clause 9.6.1.</summary>
  private int _ChromaQp(int qp, int plane) => CavsTables.ChromaQp[_ClipUnsigned6(qp + this._chromaQpDelta[plane])];

  private int _ChromaQpAverage(int neighbourQp, int plane)
    => (this._ChromaQp(this._qp, plane) + this._ChromaQp(neighbourQp, plane) + 1) >> 1;

  private (int Alpha, int Beta, int Tc) _FilterParameters(int qpAverage) => (
    CavsTables.Alpha[_ClipUnsigned6(qpAverage + this._alphaOffset)],
    CavsTables.Beta[_ClipUnsigned6(qpAverage + this._betaOffset)],
    CavsTables.Tc[_ClipUnsigned6(qpAverage + this._alphaOffset)]);

  private void _Filter(int mbType) {
    var cur = this._cur!;
    var y = cur.Luma;
    var u = cur.Cb;
    var v = cur.Cr;
    var ls = this._lStride;
    var cs = this._cStride;
    var mbx = this._mbx;

    // save the un-deblocked lines intra prediction of later macroblocks reads
    this._topLeftBorderY = this._topBorderY[mbx * 16 + 15];
    this._topLeftBorderU = this._topBorderU[mbx * 10 + 8];
    this._topLeftBorderV = this._topBorderV[mbx * 10 + 8];
    Array.Copy(y, this._cy + 15 * ls, this._topBorderY, mbx * 16, 16);
    Array.Copy(u, this._cu + 7 * cs, this._topBorderU, mbx * 10 + 1, 8);
    Array.Copy(v, this._cv + 7 * cs, this._topBorderV, mbx * 10 + 1, 8);
    for (var i = 0; i < 8; ++i) {
      this._leftBorderY[i * 2 + 1] = y[this._cy + 15 + i * 2 * ls];
      this._leftBorderY[i * 2 + 2] = y[this._cy + 15 + (i * 2 + 1) * ls];
      this._leftBorderU[i + 1] = u[this._cu + 7 + i * cs];
      this._leftBorderV[i + 1] = v[this._cv + 7 + i * cs];
    }

    if (this._loopFilterDisable == 0) {
      Span<int> bs = stackalloc int[8];
      if (mbType == _I_8X8)
        bs.Fill(2);
      else {
        var mv = this._mv;
        var b = mbType > _P_8X8;
        if ((_PartitionFlags[mbType] & _SPLITV) != 0) {
          bs[2] = _BoundaryStrength(mv, _MV_FWD_X0, _MV_FWD_X1, b);
          bs[3] = _BoundaryStrength(mv, _MV_FWD_X2, _MV_FWD_X3, b);
        }

        if ((_PartitionFlags[mbType] & _SPLITH) != 0) {
          bs[6] = _BoundaryStrength(mv, _MV_FWD_X0, _MV_FWD_X2, b);
          bs[7] = _BoundaryStrength(mv, _MV_FWD_X1, _MV_FWD_X3, b);
        }

        bs[0] = _BoundaryStrength(mv, _MV_FWD_A1, _MV_FWD_X0, b);
        bs[1] = _BoundaryStrength(mv, _MV_FWD_A3, _MV_FWD_X2, b);
        bs[4] = _BoundaryStrength(mv, _MV_FWD_B2, _MV_FWD_X0, b);
        bs[5] = _BoundaryStrength(mv, _MV_FWD_B3, _MV_FWD_X1, b);
      }

      if (bs[0] != 0 || bs[1] != 0 || bs[2] != 0 || bs[3] != 0 || bs[4] != 0 || bs[5] != 0 || bs[6] != 0 || bs[7] != 0) {
        int alpha, beta, tc;
        if ((this._flags & _A_AVAIL) != 0) {
          (alpha, beta, tc) = this._FilterParameters((this._qp + this._leftQp + 1) >> 1);
          CavsDsp.FilterLumaVertical(y, this._cy, ls, alpha, beta, tc, bs[0], bs[1]);
          (alpha, beta, tc) = this._FilterParameters(this._ChromaQpAverage(this._leftQp, 0));
          CavsDsp.FilterChromaVertical(u, this._cu, cs, alpha, beta, tc, bs[0], bs[1]);
          if (this._chromaQpDelta[0] != this._chromaQpDelta[1])
            (alpha, beta, tc) = this._FilterParameters(this._ChromaQpAverage(this._leftQp, 1));
          CavsDsp.FilterChromaVertical(v, this._cv, cs, alpha, beta, tc, bs[0], bs[1]);
        }

        (alpha, beta, tc) = this._FilterParameters(this._qp);
        CavsDsp.FilterLumaVertical(y, this._cy + 8, ls, alpha, beta, tc, bs[2], bs[3]);
        CavsDsp.FilterLumaHorizontal(y, this._cy + 8 * ls, ls, alpha, beta, tc, bs[6], bs[7]);

        if ((this._flags & _B_AVAIL) != 0) {
          (alpha, beta, tc) = this._FilterParameters((this._qp + this._topQp[mbx] + 1) >> 1);
          CavsDsp.FilterLumaHorizontal(y, this._cy, ls, alpha, beta, tc, bs[4], bs[5]);
          (alpha, beta, tc) = this._FilterParameters(this._ChromaQpAverage(this._topQp[mbx], 0));
          CavsDsp.FilterChromaHorizontal(u, this._cu, cs, alpha, beta, tc, bs[4], bs[5]);
          if (this._chromaQpDelta[0] != this._chromaQpDelta[1])
            (alpha, beta, tc) = this._FilterParameters(this._ChromaQpAverage(this._topQp[mbx], 1));
          CavsDsp.FilterChromaHorizontal(v, this._cv, cs, alpha, beta, tc, bs[4], bs[5]);
        }
      }
    }

    this._leftQp = this._qp;
    this._topQp[mbx] = (byte)this._qp;
  }

  // ------------------------------------------------------------------------------------------
  // Spatial intra prediction
  // ------------------------------------------------------------------------------------------

  /// <summary>Loads the neighbouring samples of luma block <paramref name="block"/> (ff_cavs_load_intra_pred_luma).</summary>
  /// <returns>The left sample array and the offset of its position -1.</returns>
  private (byte[] Left, int LeftOffset) _LoadIntraPredLuma(byte[] top, int block) {
    var y = this._cur!.Luma;
    var ls = this._lStride;
    var mbx = this._mbx;
    switch (block) {
      case 0:
        this._leftBorderY[0] = this._leftBorderY[1];
        this._leftBorderY.AsSpan(17, 9).Fill(this._leftBorderY[16]);
        Array.Copy(this._topBorderY, mbx * 16, top, 1, 16);
        top[17] = top[16];
        top[0] = top[1];
        if ((this._flags & _A_AVAIL) != 0 && (this._flags & _B_AVAIL) != 0)
          this._leftBorderY[0] = top[0] = this._topLeftBorderY;
        return (this._leftBorderY, 0);

      case 1:
        for (var i = 0; i < 8; ++i)
          this._internBorderY[i + 1] = y[this._cy + 7 + i * ls];
        this._internBorderY.AsSpan(9, 9).Fill(this._internBorderY[8]);
        this._internBorderY[0] = this._internBorderY[1];
        Array.Copy(this._topBorderY, mbx * 16 + 8, top, 1, 8);
        if ((this._flags & _C_AVAIL) != 0)
          Array.Copy(this._topBorderY, (mbx + 1) * 16, top, 9, 8);
        else
          top.AsSpan(9, 9).Fill(top[8]);
        top[17] = top[16];
        top[0] = top[1];
        if ((this._flags & _B_AVAIL) != 0)
          this._internBorderY[0] = top[0] = this._topBorderY[mbx * 16 + 7];
        return (this._internBorderY, 0);

      case 2:
        Array.Copy(y, this._cy + 7 * ls, top, 1, 16);
        top[17] = top[16];
        top[0] = top[1];
        if ((this._flags & _A_AVAIL) != 0)
          top[0] = this._leftBorderY[8];
        return (this._leftBorderY, 8);

      default:
        for (var i = 0; i < 8; ++i)
          this._internBorderY[i + 9] = y[this._cy + 7 + (i + 8) * ls];
        this._internBorderY.AsSpan(17, 9).Fill(this._internBorderY[16]);
        Array.Copy(y, this._cy + 7 + 7 * ls, top, 0, 9);
        top.AsSpan(9, 9).Fill(top[8]);
        return (this._internBorderY, 8);
    }
  }

  /// <summary>ff_cavs_load_intra_pred_chroma.</summary>
  private void _LoadIntraPredChroma() {
    var mbx = this._mbx;
    this._leftBorderU[9] = this._leftBorderU[8];
    this._leftBorderV[9] = this._leftBorderV[8];
    if ((this._flags & _C_AVAIL) != 0) {
      this._topBorderU[mbx * 10 + 9] = this._topBorderU[mbx * 10 + 11];
      this._topBorderV[mbx * 10 + 9] = this._topBorderV[mbx * 10 + 11];
    } else {
      this._topBorderU[mbx * 10 + 9] = this._topBorderU[mbx * 10 + 8];
      this._topBorderV[mbx * 10 + 9] = this._topBorderV[mbx * 10 + 8];
    }

    if ((this._flags & _A_AVAIL) != 0 && (this._flags & _B_AVAIL) != 0) {
      this._topBorderU[mbx * 10] = this._leftBorderU[0] = this._topLeftBorderU;
      this._topBorderV[mbx * 10] = this._leftBorderV[0] = this._topLeftBorderV;
    } else {
      this._leftBorderU[0] = this._leftBorderU[1];
      this._leftBorderV[0] = this._leftBorderV[1];
      this._topBorderU[mbx * 10] = this._topBorderU[mbx * 10 + 1];
      this._topBorderV[mbx * 10] = this._topBorderV[mbx * 10 + 1];
    }
  }

  private static int _ModifyPrediction(sbyte[] table, int mode) {
    mode = table[mode];
    return mode < 0 ? 0 : mode;
  }

  /// <summary>ff_cavs_modify_mb_i: saves the coded modes, then adapts them to the neighbours available.</summary>
  private int _ModifyMacroblockI(int chromaMode) {
    this._predModeY[3] = this._predModeY[5];
    this._predModeY[6] = this._predModeY[8];
    this._topPredY[this._mbx * 2] = this._predModeY[7];
    this._topPredY[this._mbx * 2 + 1] = this._predModeY[8];

    if ((this._flags & _A_AVAIL) == 0) {
      this._predModeY[4] = _ModifyPrediction(_LeftModifierLuma, this._predModeY[4]);
      this._predModeY[7] = _ModifyPrediction(_LeftModifierLuma, this._predModeY[7]);
      chromaMode = _ModifyPrediction(_LeftModifierChroma, chromaMode);
    }

    if ((this._flags & _B_AVAIL) == 0) {
      this._predModeY[4] = _ModifyPrediction(_TopModifierLuma, this._predModeY[4]);
      this._predModeY[5] = _ModifyPrediction(_TopModifierLuma, this._predModeY[5]);
      chromaMode = _ModifyPrediction(_TopModifierChroma, chromaMode);
    }

    return chromaMode;
  }

  // ------------------------------------------------------------------------------------------
  // Motion compensation
  // ------------------------------------------------------------------------------------------

  private void _MotionCompensateDirection(
    int reference, bool partition, int destY, int destC, int srcXOffset, int srcYOffset, bool average, in CavsVector mv) {
    var pic = this._refFrame[reference];
    if (pic == null)
      return;

    var cur = this._cur!;
    var parity = this._refParity[reference];
    var mx = mv.X + srcXOffset * 8;
    var my = mv.Y + srcYOffset * 8;
    var lumaXy = (mx & 3) + ((my & 3) << 2);
    var picWidth = 16 * this._mbWidth;
    var picHeight = this._picStructure != 0 ? 16 * this._mbHeight : 8 * this._mbHeight;
    var size = partition ? 8 : 16;
    var windowSize = size + 5;

    var lumaBase = parity * pic.LumaStride;
    var fullX = mx >> 2;
    var fullY = my >> 2;
    for (var j = 0; j < windowSize; ++j) {
      var row = lumaBase + Math.Clamp(fullY - 2 + j, 0, picHeight - 1) * this._lStride;
      for (var i = 0; i < windowSize; ++i)
        this._lumaWindow[j * windowSize + i] = pic.Luma[row + Math.Clamp(fullX - 2 + i, 0, picWidth - 1)];
    }

    CavsDsp.LumaQuarterSample(size, lumaXy, this._lumaWindow, windowSize, cur.Luma, destY, this._lStride, average);

    var chromaWidth = partition ? 4 : 8;
    var chromaBase = parity * pic.ChromaStride;
    var cx = mx >> 3;
    var cyy = my >> 3;
    var chromaW = picWidth >> 1;
    var chromaH = picHeight >> 1;
    for (var plane = 0; plane < 2; ++plane) {
      var source = plane == 0 ? pic.Cb : pic.Cr;
      for (var j = 0; j <= chromaWidth; ++j) {
        var row = chromaBase + Math.Clamp(cyy + j, 0, chromaH - 1) * this._cStride;
        for (var i = 0; i <= chromaWidth; ++i)
          this._chromaWindow[j * 9 + i] = source[row + Math.Clamp(cx + i, 0, chromaW - 1)];
      }

      CavsDsp.Chroma(chromaWidth, chromaWidth, mx & 7, my & 7, this._chromaWindow, 9,
        plane == 0 ? cur.Cb : cur.Cr, destC, this._cStride, average);
    }
  }

  private void _MotionCompensatePart(bool partition, int xOffset, int yOffset, int mvIndex) {
    var destY = this._cy + xOffset * 2 + yOffset * this._lStride * 2;
    var destCb = this._cu + xOffset + yOffset * this._cStride;
    xOffset += 8 * this._mbx;
    yOffset += 8 * this._fieldMby;

    var average = false;
    if (this._mv[mvIndex].Ref >= 0) {
      this._MotionCompensateDirection(this._mv[mvIndex].Ref, partition, destY, destCb, xOffset, yOffset, false, this._mv[mvIndex]);
      average = true;
    }

    var backward = mvIndex + _MV_BWD_OFFS;
    if (this._mv[backward].Ref >= 0)
      this._MotionCompensateDirection(this._mv[backward].Ref, partition, destY, destCb, xOffset, yOffset, average, this._mv[backward]);
  }

  /// <summary>ff_cavs_inter: motion compensates the whole macroblock or its four 8x8 blocks.</summary>
  private void _Inter(int mbType) {
    if (_PartitionFlags[mbType] == 0)
      this._MotionCompensatePart(false, 0, 0, _MV_FWD_X0);
    else {
      this._MotionCompensatePart(true, 0, 0, _MV_FWD_X0);
      this._MotionCompensatePart(true, 4, 0, _MV_FWD_X1);
      this._MotionCompensatePart(true, 0, 4, _MV_FWD_X2);
      this._MotionCompensatePart(true, 4, 4, _MV_FWD_X3);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Motion vector prediction
  // ------------------------------------------------------------------------------------------

  /// <summary>
  /// The vector an encoder wants a coded partition to end up with; while set, <see cref="_Mv"/> takes
  /// the difference to the prediction as the mv_diff instead of reading one.
  /// </summary>
  private CavsVector? _encodeTarget;

  private static int _SignBit(int value) => value >> 31;

  private void _ScaleMv(out int dx, out int dy, in CavsVector source, int distP) {
    long den = this._scaleDen[Math.Max((int)source.Ref, 0)];
    dx = (int)((source.X * distP * den + 256 + _SignBit(source.X)) >> 9);
    dy = (int)((source.Y * distP * den + 256 + _SignBit(source.Y)) >> 9);
  }

  private static int _MidPred(int a, int b, int c) => Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));

  private void _MvPredMedian(int p, int a, int b, int c) {
    var mv = this._mv;
    this._ScaleMv(out var ax, out var ay, mv[a], mv[p].Dist);
    this._ScaleMv(out var bx, out var by, mv[b], mv[p].Dist);
    this._ScaleMv(out var cx, out var cy, mv[c], mv[p].Dist);
    var lenAb = Math.Abs(ax - bx) + Math.Abs(ay - by);
    var lenBc = Math.Abs(bx - cx) + Math.Abs(by - cy);
    var lenCa = Math.Abs(cx - ax) + Math.Abs(cy - ay);
    var lenMid = _MidPred(lenAb, lenBc, lenCa);
    if (lenMid == lenAb) {
      mv[p].X = (short)cx;
      mv[p].Y = (short)cy;
    } else if (lenMid == lenBc) {
      mv[p].X = (short)ax;
      mv[p].Y = (short)ay;
    } else {
      mv[p].X = (short)bx;
      mv[p].Y = (short)by;
    }
  }

  /// <summary>
  /// ff_cavs_mv: predicts a vector and, for coded modes, adds the mv_diff read from the stream or, under
  /// AEC, already in the cache.
  /// </summary>
  private void _Mv(int p, int c, int mode, int size, int reference) {
    var mv = this._mv;
    var a = p - 1;
    var b = p - 4;
    int? source = null;
    var useUnavailable = false;

    mv[p].Ref = (short)reference;
    mv[p].Dist = (short)this._dist[mv[p].Ref];
    if (mode >= _MV_PRED_PSKIP)
      mv[p].RefIdx = 0;
    if (mv[c].Ref == _NOT_AVAIL || p == _MV_FWD_X3 || p == _MV_BWD_OFFS + _MV_FWD_X3)
      c = p - 5;

    if (mode == _MV_PRED_PSKIP
        && (mv[a].Ref == _NOT_AVAIL
            || mv[b].Ref == _NOT_AVAIL
            || ((mv[a].X | mv[a].Y) == 0 && mv[a].Ref == reference)
            || ((mv[b].X | mv[b].Y) == 0 && mv[b].Ref == reference)))
      useUnavailable = true;
    else if (mv[a].Ref >= 0 && mv[b].Ref < 0 && mv[c].Ref < 0)
      source = a;
    else if (mv[a].Ref < 0 && mv[b].Ref >= 0 && mv[c].Ref < 0)
      source = b;
    else if (mv[a].Ref < 0 && mv[b].Ref < 0 && mv[c].Ref >= 0)
      source = c;
    else if (mode == _MV_PRED_LEFT && mv[a].Ref == reference)
      source = a;
    else if (mode == _MV_PRED_TOP && mv[b].Ref == reference)
      source = b;
    else if (mode == _MV_PRED_TOPRIGHT && mv[c].Ref == reference)
      source = c;

    if (useUnavailable) {
      mv[p].X = 0;
      mv[p].Y = 0;
    } else if (source is { } s) {
      mv[p].X = mv[s].X;
      mv[p].Y = mv[s].Y;
    } else
      this._MvPredMedian(p, a, b, c);

    if (mode < _MV_PRED_PSKIP) {
      int dx, dy;
      if (this._encodeTarget is { } target) {
        dx = target.X - mv[p].X;
        dy = target.Y - mv[p].Y;
        this._mvd[p, 0] = (short)dx;
        this._mvd[p, 1] = (short)dy;
      } else if (this._aecEnable) {
        dx = this._mvd[p, 0];
        dy = this._mvd[p, 1];
      } else {
        dx = this._gb.ReadSignedGolomb();
        dy = this._gb.ReadSignedGolomb();
        this._mvd[p, 0] = (short)dx;
        this._mvd[p, 1] = (short)dy;
      }

      var mx = (int)(dx + (uint)mv[p].X);
      var my = (int)(dy + (uint)mv[p].Y);
      if (mx == (short)mx && my == (short)my) {
        mv[p].X = (short)mx;
        mv[p].Y = (short)my;
      }

      this._SetMvds(p, size);
    }

    this._SetMvs(p, size);
  }

  /// <summary>set_mvs: replicates one partition's vector over the 8x8 blocks it covers.</summary>
  private void _SetMvs(int i, int size) {
    var mv = this._mv;
    switch (size) {
      case _BLK_16X16:
        mv[i + 4] = mv[i];
        mv[i + 5] = mv[i];
        mv[i + 1] = mv[i];
        break;
      case _BLK_16X8:
        mv[i + 1] = mv[i];
        break;
      case _BLK_8X16:
        mv[i + 4] = mv[i];
        break;
    }
  }

  /// <summary>set_mvds: replicates one partition's mv_diff over the 8x8 blocks it covers.</summary>
  private void _SetMvds(int i, int size) {
    switch (size) {
      case _BLK_16X16:
        this._CopyMvd(i, i + 4);
        this._CopyMvd(i, i + 5);
        this._CopyMvd(i, i + 1);
        break;
      case _BLK_16X8:
        this._CopyMvd(i, i + 1);
        break;
      case _BLK_8X16:
        this._CopyMvd(i, i + 4);
        break;
    }
  }

  private void _CopyMvd(int from, int to) {
    this._mvd[to, 0] = this._mvd[from, 0];
    this._mvd[to, 1] = this._mvd[from, 1];
  }

  private void _ClearMvd(int at) {
    this._mvd[at, 0] = 0;
    this._mvd[at, 1] = 0;
  }

  // ------------------------------------------------------------------------------------------
  // Macroblock bookkeeping
  // ------------------------------------------------------------------------------------------

  /// <summary>ff_cavs_set_mb_row: points the sample offsets at row <c>_mby</c> inside its field.</summary>
  private void _SetMacroblockRow() {
    var parity = 0;
    this._field = this._picStructure == 0 && this._mby >= this._mbHeight / 2 ? 1 : 0;
    this._fieldMby = this._mby - this._field * (this._mbHeight / 2);
    if (this._fieldMby == 0)
      this._flags &= ~(_B_AVAIL | _C_AVAIL | _D_AVAIL);
    if (this._picStructure == 0)
      parity = this._field ^ (this._topFieldFirst == 0 ? 1 : 0);

    var cur = this._cur!;
    this._cy = parity * cur.LumaStride + this._fieldMby * 16 * this._lStride;
    this._cu = parity * cur.ChromaStride + this._fieldMby * 8 * this._cStride;
    this._cv = this._cu;
  }

  /// <summary>ff_cavs_init_mb: loads the predictors from the line above.</summary>
  private void _InitMacroblock() {
    var mbx = this._mbx;
    this._ClearMvd(_MV_FWD_X0);
    this._ClearMvd(_MV_FWD_X0 + 1);
    this._ClearMvd(_MV_FWD_X2);
    this._ClearMvd(_MV_FWD_X2 + 1);
    this._ClearMvd(_MV_BWD_X0);
    this._ClearMvd(_MV_BWD_X0 + 1);
    this._ClearMvd(_MV_BWD_OFFS + _MV_FWD_X2);
    this._ClearMvd(_MV_BWD_OFFS + _MV_FWD_X2 + 1);
    for (var i = 0; i < 3; ++i) {
      this._mv[_MV_FWD_B2 + i] = this._topMv[0][mbx * 2 + i];
      this._mv[_MV_BWD_B2 + i] = this._topMv[1][mbx * 2 + i];
    }

    this._predModeY[1] = this._topPredY[mbx * 2];
    this._predModeY[2] = this._topPredY[mbx * 2 + 1];
    if ((this._flags & _B_AVAIL) == 0) {
      this._mv[_MV_FWD_B2] = _Unavailable;
      this._mv[_MV_FWD_B3] = _Unavailable;
      this._mv[_MV_BWD_B2] = _Unavailable;
      this._mv[_MV_BWD_B3] = _Unavailable;
      this._predModeY[1] = this._predModeY[2] = _NOT_AVAIL;
      this._flags &= ~(_C_AVAIL | _D_AVAIL);
    } else if (mbx != 0)
      this._flags |= _D_AVAIL;

    if (mbx == this._mbWidth - 1)
      this._flags &= ~_C_AVAIL;
    if ((this._flags & _C_AVAIL) == 0) {
      this._mv[_MV_FWD_C2] = _Unavailable;
      this._mv[_MV_BWD_C2] = _Unavailable;
    }

    if ((this._flags & _D_AVAIL) == 0) {
      this._mv[_MV_FWD_D3] = _Unavailable;
      this._mv[_MV_BWD_D3] = _Unavailable;
    }
  }

  /// <summary>ff_cavs_next_mb: saves predictors and advances; <c>false</c> at the end of the picture.</summary>
  private bool _NextMacroblock() {
    this._flags |= _A_AVAIL;
    this._cy += 16;
    this._cu += 8;
    this._cv += 8;
    for (var i = 0; i <= 20; i += 4) {
      this._mv[i] = this._mv[i + 2];
      this._CopyMvd(i + 2, i);
    }

    var mbx = this._mbx;
    this._topMv[0][mbx * 2] = this._mv[_MV_FWD_X2];
    this._topMv[0][mbx * 2 + 1] = this._mv[_MV_FWD_X3];
    this._topMv[1][mbx * 2] = this._mv[_MV_BWD_OFFS + _MV_FWD_X2];
    this._topMv[1][mbx * 2 + 1] = this._mv[_MV_BWD_OFFS + _MV_FWD_X3];
    ++this._mbidx;
    ++this._mbx;
    if (this._mbx == this._mbWidth) {
      this._flags = _B_AVAIL | _C_AVAIL;
      this._predModeY[3] = this._predModeY[6] = _NOT_AVAIL;
      for (var i = 0; i <= 20; i += 4) {
        this._mv[i] = _Unavailable;
        this._ClearMvd(i);
      }

      this._mbx = 0;
      ++this._mby;
      if (this._mby == this._mbHeight)
        return false;

      this._SetMacroblockRow();
    }

    return true;
  }

  /// <summary>ff_cavs_init_pic.</summary>
  private void _InitPicture() {
    for (var i = 0; i <= 20; i += 4) {
      this._mv[i] = _Unavailable;
      this._ClearMvd(i);
    }

    this._mv[_MV_BWD_X0] = _DirectMv;
    this._SetMvs(_MV_BWD_X0, _BLK_16X16);
    this._mv[_MV_FWD_X0] = _DirectMv;
    this._SetMvs(_MV_FWD_X0, _BLK_16X16);
    this._predModeY[3] = this._predModeY[6] = _NOT_AVAIL;
    var cur = this._cur!;
    this._lStride = cur.LumaStride << (this._picStructure == 0 ? 1 : 0);
    this._cStride = cur.ChromaStride << (this._picStructure == 0 ? 1 : 0);
    this._lumaScan[2] = 8 * this._lStride;
    this._lumaScan[3] = 8 * this._lStride + 8;
    this._mbx = this._mby = this._mbidx = 0;
    this._flags = 0;
    this._SetMacroblockRow();
  }
}
