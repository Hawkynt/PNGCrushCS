using System;
using System.IO;

namespace FileFormat.Codecs.Cavs;

/// <summary>The macroblock layer of <c>cavsdec.c</c>: residuals under 2D-VLC and AEC, and the I, P and B macroblocks.</summary>
internal sealed partial class CavsDecoderCore {

  // Table 51: start index of each ae(v) element's context models
  private const int _AEC_MB_SKIP_RUN = 0;
  private const int _AEC_MB_TYPE = 4;
  private const int _AEC_MB_PART_TYPE = 19;
  private const int _AEC_INTRA_LUMA_PRED_MODE = 22;
  private const int _AEC_INTRA_CHROMA_PRED_MODE = 26;
  private const int _AEC_MB_REFERENCE_INDEX = 30;
  private const int _AEC_MV_DIFF_X = 36;
  private const int _AEC_MV_DIFF_Y = 42;
  private const int _AEC_CBP = 48;
  private const int _AEC_MB_QP_DELTA = 54;
  private const int _AEC_COEFF_FRAME_LUMA = 58;
  private const int _AEC_COEFF_FRAME_CHROMA = 124;
  private const int _AEC_COEFF_FIELD_LUMA = 190;
  private const int _AEC_COEFF_FIELD_CHROMA = 256;
  private const int _CAVS_MAX_ABS_LEVEL = 2048;
  private const int _AEC_COEFF_NUM_CTX = 66;
  private const int _AEC_COEFF_RUN = 46;
  private const int _AEC_COEFF_RUN_NUM_CTX = 20;

  /// <summary>Table 52: priIdx by lMax, which saturates at 5.</summary>
  private static readonly byte[] _AecPriorityIndex = [0, 1, 2, 3, 3, 4];

  // ------------------------------------------------------------------------------------------
  // Direct and symmetric vectors
  // ------------------------------------------------------------------------------------------

  private void _StoreMvs() {
    for (var i = 0; i < 4; ++i)
      this._colMv[this._mbidx * 4 + i] = this._mv[_MvScan[i]];
  }

  /// <summary>Scales one component of the co-located vector; the products stay unsigned as in the C.</summary>
  private static int _ScaleDirect(uint den, int mv, int dist) {
    var m = _SignBit(mv);
    return (int)((((den + ((den * (uint)mv * (uint)dist) ^ (uint)m) - (uint)m - 1) >> 14) ^ (uint)m) - (uint)m);
  }

  private int _FieldParity(int distanceIndex) => (distanceIndex & 1) ^ (this._topFieldFirst == 0 ? 1 : 0);

  /// <summary>mv_pred_direct: scales the co-located vector by its own BlockDistance (clause 9.9.1 b)).</summary>
  private void _MvPredDirect(int forward, in CavsVector colMv) {
    var mv = this._mv;
    var backward = forward + _MV_BWD_OFFS;
    uint den = this._directDen[colMv.Dist & 511];
    int deltaForward = 0, deltaBackward = 0;
    int mvRefY = colMv.Y;

    mv[forward].Ref = (short)this._refBase[0];
    mv[backward].Ref = (short)this._refBase[1];
    if (this._picStructure == 0) {
      var enhanced = this._bFieldEnhanced != 0;
      var diCol = this._dpbPoc[0] + (enhanced ? 0 : this._field);
      var diRef = (diCol - colMv.Dist) & 511;
      var diFw0 = (this._dpbPoc[1] + 1) & 511;

      if (!enhanced || this._field == 0)
        mv[forward].Ref += (short)(diRef != diFw0 ? 1 : 0);
      if (!enhanced)
        mv[backward].Ref += (short)this._field;
      if (enhanced) {
        var parCur = this._field ^ (this._topFieldFirst == 0 ? 1 : 0);
        var parBw = this._refParity[mv[backward].Ref];
        mvRefY += 2 * (this._FieldParity(diRef) - parBw);
        deltaForward = 2 * (this._refParity[mv[forward].Ref] - parCur);
        deltaBackward = 2 * (parBw - parCur);
      }
    }

    mv[forward].Dist = (short)this._dist[mv[forward].Ref];
    mv[backward].Dist = (short)this._dist[mv[backward].Ref];
    mv[forward].RefIdx = mv[backward].RefIdx = 0;
    mv[forward].X = (short)_ScaleDirect(den, colMv.X, mv[forward].Dist);
    mv[backward].X = (short)-_ScaleDirect(den, colMv.X, mv[backward].Dist);
    mv[forward].Y = (short)(_ScaleDirect(den, mvRefY, mv[forward].Dist) - deltaForward);
    mv[backward].Y = (short)(-_ScaleDirect(den, mvRefY, mv[backward].Dist) - deltaBackward);
  }

  /// <summary>mv_pred_sym: derives the backward vector from the forward one (clause 9.9.1 c)).</summary>
  private void _MvPredSym(int source, int size) {
    var mv = this._mv;
    var destination = source + _MV_BWD_OFFS;
    mv[destination].Ref = this._picStructure != 0
      ? (short)this._refBase[1]
      : (short)(this._refBase[1] + 1 - (mv[source].Ref - this._refBase[0]));
    mv[destination].Dist = (short)this._dist[mv[destination].Ref];
    mv[destination].RefIdx = 0;
    var factor = mv[destination].Dist * this._scaleDen[mv[source].Ref];
    mv[destination].X = (short)-((mv[source].X * factor + 256) >> 9);
    mv[destination].Y = (short)-((mv[source].Y * factor + 256) >> 9);
    this._SetMvs(destination, size);
  }

  // ------------------------------------------------------------------------------------------
  // Residual data
  // ------------------------------------------------------------------------------------------

  /// <summary>get_ue_code: a k-th order exp-Golomb code.</summary>
  private static int _ReadUeCode(CavsBitReader gb, int order) {
    var value = (uint)gb.ReadUnsignedGolomb();
    if (value >= (1u << 31) >> order)
      throw new InvalidDataException("Chinese AVS: get_ue_code value too large.");

    return order != 0 ? (int)((value << order) + gb.ReadBits(order)) : (int)value;
  }

  /// <summary>Inverse scans and dequantises the level/run pairs of one block.</summary>
  private void _Dequant(int multiplier, int shift, int coefficientCount) {
    var round = 1 << (shift - 1);
    var pos = -1;
    var scan = this._scanTable;
    while (--coefficientCount >= 0) {
      pos += this._runBuffer[coefficientCount];
      if (pos > 63)
        throw new InvalidDataException($"Chinese AVS: coefficient position out of block bounds at macroblock ({this._mbx},{this._mby}).");

      var at = scan[pos];
      if (this._weightingQuant) {
        var c = (long)this._levelBuffer[coefficientCount] * this._wqMatrix[at] >> 3;
        this._block[at] = (short)(((c * multiplier >> 4) + round) >> shift);
      } else
        this._block[at] = (short)((this._levelBuffer[coefficientCount] * multiplier + round) >> shift);
    }
  }

  private void _FinishResidualBlock(int qp, byte[] plane, int offset, int stride, int count) {
    try {
      this._Dequant(CavsTables.DequantMultiplier[qp], CavsTables.DequantShift[qp], count);
      CavsDsp.InverseTransformAdd(plane, offset, stride, this._block);
    } finally {
      Array.Clear(this._block);
    }
  }

  /// <summary>decode_residual_block: one 8x8 block of 2D-VLC coefficients.</summary>
  private void _DecodeResidualBlock(CavsVlcTable[] tables, int escapeOrder, int qp, byte[] plane, int offset, int stride) {
    var gb = this._gb;
    var table = 0;
    int i;
    for (i = 0; i < 65; ++i) {
      var r = tables[table];
      var levelCode = (uint)_ReadUeCode(gb, r.GolombOrder);
      int level;
      uint run;
      if (levelCode >= CavsTables.EscapeCode) {
        run = ((levelCode - CavsTables.EscapeCode) >> 1) + 1;
        if (run > 64)
          throw new InvalidDataException($"Chinese AVS: run {run} is too large.");

        var escape = _ReadUeCode(gb, escapeOrder);
        if (escape is < 0 or > 32767)
          throw new InvalidDataException("Chinese AVS: invalid escape code.");

        level = escape + (run > r.MaxRun ? 1 : r.LevelAdd[run]);
        while (level > tables[table].IncLimit)
          ++table;
        var mask = -(int)(levelCode & 1);
        level = (level ^ mask) - mask;
      } else {
        level = r.Level((int)levelCode);
        if (level == 0)
          break;

        run = (uint)r.Run((int)levelCode);
        table += r.Increment((int)levelCode);
      }

      this._levelBuffer[i] = (short)level;
      this._runBuffer[i] = (byte)run;
    }

    this._FinishResidualBlock(qp, plane, offset, stride, i);
  }

  /// <summary>decode_residual_block_aec: one 8x8 block's trans_coefficient pairs (8.4.4.2 j), k)).</summary>
  private void _DecodeResidualBlockAec(bool chroma, int qp, byte[] plane, int offset, int stride) {
    var aec = this._aec;
    var lmax = 0;
    var pos = 0;
    var baseContext = this._picStructure != 0
      ? chroma ? _AEC_COEFF_FRAME_CHROMA : _AEC_COEFF_FRAME_LUMA
      : chroma ? _AEC_COEFF_FIELD_CHROMA : _AEC_COEFF_FIELD_LUMA;

    int i;
    for (i = 0; i < 65; ++i) {
      var priority = _AecPriorityIndex[Math.Min(lmax, 5)];
      var levelContext = baseContext + priority * 3 - (priority != 0 ? 1 : 0);
      var runContext = baseContext + _AEC_COEFF_RUN + priority * 4;
      if (this._gb.BitsLeft <= 0)
        throw new InvalidDataException("Chinese AVS: the AEC coefficient data is truncated.");

      int absLevel;
      if (lmax == 0) {
        absLevel = 0;
        if (aec.Decision(levelContext) == 0)
          do {
            ++absLevel;
            if (absLevel >= _CAVS_MAX_ABS_LEVEL)
              throw new InvalidDataException("Chinese AVS: AbsLevel too large.");
          } while (aec.Decision(levelContext + 1) == 0);

        ++absLevel;
      } else {
        var weightContext = baseContext + 14 + (pos >> 1);
        if (aec.WeightedDecision(levelContext, weightContext) != 0)
          break;

        absLevel = 1;
        if (aec.Decision(levelContext + 1) == 0)
          do {
            ++absLevel;
            if (absLevel > _CAVS_MAX_ABS_LEVEL)
              throw new InvalidDataException("Chinese AVS: AbsLevel too large.");
          } while (aec.Decision(levelContext + 2) == 0);
      }

      var level = aec.Bypass() != 0 ? -absLevel : absLevel;
      if (level < -_CAVS_MAX_ABS_LEVEL || level >= _CAVS_MAX_ABS_LEVEL)
        throw new InvalidDataException("Chinese AVS: coefficient level out of range.");
      this._levelBuffer[i] = (short)level;

      runContext += absLevel > 1 ? 2 : 0;
      var runValue = 0;
      if (aec.Decision(runContext) == 0)
        do {
          ++runValue;
          if (runValue > 64)
            throw new InvalidDataException("Chinese AVS: RunVal too large.");
        } while (aec.Decision(runContext + 1) == 0);

      this._runBuffer[i] = (byte)(runValue + 1);
      lmax = Math.Max(lmax, absLevel);
      pos = Math.Min(pos + runValue + 1, 63);
    }

    this._FinishResidualBlock(qp, plane, offset, stride, i);
  }

  private void _DecodeResidual(CavsVlcTable[] tables, int escapeOrder, bool chroma, int qp, byte[] plane, int offset, int stride) {
    if (this._aecEnable)
      this._DecodeResidualBlockAec(chroma, qp, plane, offset, stride);
    else
      this._DecodeResidualBlock(tables, escapeOrder, qp, plane, offset, stride);
  }

  private void _DecodeResidualChroma() {
    var qpCb = this._ChromaQp(this._qp, 0);
    var qpCr = this._ChromaQp(this._qp, 1);
    if ((this._cbp & (1 << 4)) != 0)
      this._DecodeResidual(CavsTables.Chroma, 0, true, qpCb, this._cur!.Cb, this._cu, this._cStride);
    if ((this._cbp & (1 << 5)) != 0)
      this._DecodeResidual(CavsTables.Chroma, 0, true, qpCr, this._cur!.Cr, this._cv, this._cStride);
  }

  private void _DecodeResidualInter() {
    if (this._aecEnable)
      this._cbp = this._AecCbp();
    else {
      var code = this._gb.ReadUnsignedGolomb();
      if ((uint)code > 63)
        throw new InvalidDataException($"Chinese AVS: illegal inter cbp {code}.");
      this._cbp = CavsTables.CodedBlockPattern[code * 2 + 1];
    }

    this._DecodeMbQpDelta();
    for (var block = 0; block < 4; ++block)
      if ((this._cbp & (1 << block)) != 0)
        this._DecodeResidual(CavsTables.Inter, 0, false, this._qp, this._cur!.Luma, this._cy + this._lumaScan[block], this._lStride);

    this._DecodeResidualChroma();
  }

  private void _DecodeMbQpDelta() {
    var delta = 0;
    if (this._cbp != 0 && this._qpFixed == 0) {
      delta = this._aecEnable ? this._AecMbQpDelta() : this._gb.ReadSignedGolomb();
      this._qp = (int)((this._qp + (uint)delta) & 63);
    }

    this._prevDeltaQp = delta;
  }

  // ------------------------------------------------------------------------------------------
  // AEC syntax elements
  // ------------------------------------------------------------------------------------------

  private int _AecMbSkipRun() {
    var v = 0;
    while (this._aec.Decision(_AEC_MB_SKIP_RUN + Math.Min(v, 3)) == 0)
      if (++v > this._mbWidth * this._mbHeight)
        throw new InvalidDataException("Chinese AVS: mb_skip_run out of range.");

    return v;
  }

  private int _AecMbTypeP() {
    var v = 0;
    while (this._aec.Decision(_AEC_MB_TYPE + Math.Min(v, 4)) == 0)
      if (++v > 5 - this._skipModeFlag)
        throw new InvalidDataException("Chinese AVS: mb_type out of range.");

    return v != 0 ? v - 1 + this._skipModeFlag : 5;
  }

  private int _AecMbTypeB() {
    var a = (this._flags & _A_AVAIL) != 0 && this._leftMbType != _B_SKIP && this._leftMbType != _B_DIRECT ? 1 : 0;
    var b = (this._flags & _B_AVAIL) != 0 && this._topMbType[this._mbx] != _B_SKIP && this._topMbType[this._mbx] != _B_DIRECT ? 1 : 0;
    if (this._aec.Decision(_AEC_MB_TYPE + 5 + a + b) == 0)
      return this._skipModeFlag;

    int v;
    for (v = 1; this._aec.Decision(_AEC_MB_TYPE + 7 + Math.Min(v, 7)) == 0; ++v)
      if (v >= 24 - this._skipModeFlag)
        throw new InvalidDataException("Chinese AVS: mb_type out of range.");

    return v + this._skipModeFlag;
  }

  private int _AecMbPartType() {
    var b0 = this._aec.Decision(_AEC_MB_PART_TYPE);
    var b1 = this._aec.Decision(_AEC_MB_PART_TYPE + (b0 != 0 ? 2 : 1));
    return (b0 << 1) | b1;
  }

  private int _AecRefIndex(int contextIncrement, int max) {
    if (this._aec.Decision(_AEC_MB_REFERENCE_INDEX + contextIncrement) != 0)
      return 0;
    if (this._IsB)
      return 1;
    if (this._aec.Decision(_AEC_MB_REFERENCE_INDEX + 4) != 0)
      return 1;
    for (var v = 2; v <= max; ++v)
      if (this._aec.Decision(_AEC_MB_REFERENCE_INDEX + 5) != 0)
        return v;

    throw new InvalidDataException("Chinese AVS: mb_reference_index out of range.");
  }

  private int _AecMvDiff(int baseContext, int mvda) {
    var aec = this._aec;
    if (aec.Decision(baseContext + (mvda < 2 ? 0 : mvda < 16 ? 1 : 2)) == 0)
      return 0;

    int v;
    if (aec.Decision(baseContext + 3) == 0)
      v = 1;
    else if (aec.Decision(baseContext + 4) == 0)
      v = 2;
    else {
      var even = aec.Decision(baseContext + 5);
      var k = 0;
      while (aec.Bypass() == 0)
        if (++k > 11)
          throw new InvalidDataException("Chinese AVS: mv_diff out of range.");

      v = (1 << k) - 1;
      while (k-- > 0)
        v += aec.Bypass() << k;
      v = 3 + 2 * v + even;
    }

    if (aec.Bypass() != 0)
      v = -v;
    if (v is < -4096 or > 4095)
      throw new InvalidDataException($"Chinese AVS: mv_diff {v} out of range.");

    return v;
  }

  private void _AecMv(int p) {
    for (var i = 0; i < 2; ++i) {
      var baseContext = i != 0 ? _AEC_MV_DIFF_Y : _AEC_MV_DIFF_X;
      this._mvd[p, i] = (short)this._AecMvDiff(baseContext, Math.Abs((int)this._mvd[p - 1, i]));
    }
  }

  private int _AecIntraLumaPredMode(int predicted) {
    var v = 0;
    while (v < 4 && this._aec.Decision(_AEC_INTRA_LUMA_PRED_MODE + v) == 0)
      ++v;

    if (v == 0)
      return predicted;
    if (v == 4)
      v = 0;
    return v < predicted ? v : v + 1;
  }

  private int _AecIntraChromaPredMode() {
    var a = (this._flags & _A_AVAIL) != 0 && this._leftCPredMode != _INTRA_C_LP ? 1 : 0;
    var b = (this._flags & _B_AVAIL) != 0 && this._topCPredMode[this._mbx] != _INTRA_C_LP ? 1 : 0;
    int v;
    if (this._aec.Decision(_AEC_INTRA_CHROMA_PRED_MODE + a + b) == 0)
      v = 0;
    else if (this._aec.Decision(_AEC_INTRA_CHROMA_PRED_MODE + 3) == 0)
      v = 1;
    else
      v = 2 + this._aec.Decision(_AEC_INTRA_CHROMA_PRED_MODE + 3);

    this._leftCPredMode = v;
    this._topCPredMode[this._mbx] = (byte)v;
    return v;
  }

  private int _AecCbp() {
    var left = (this._flags & _A_AVAIL) != 0 ? ~this._leftCbp : 0;
    var top = (this._flags & _B_AVAIL) != 0 ? ~this._topCbp[this._mbx] : 0;
    var cbp = 0;

    var a = (left >> 1) & 1;
    var b = (top >> 2) & 1;
    cbp |= this._aec.Decision(_AEC_CBP + a + 2 * b);

    a = ~cbp & 1;
    b = (top >> 3) & 1;
    cbp |= this._aec.Decision(_AEC_CBP + a + 2 * b) << 1;

    a = (left >> 3) & 1;
    b = ~cbp & 1;
    cbp |= this._aec.Decision(_AEC_CBP + a + 2 * b) << 2;

    a = (~cbp >> 2) & 1;
    b = (~cbp >> 1) & 1;
    cbp |= this._aec.Decision(_AEC_CBP + a + 2 * b) << 3;

    if (this._aec.Decision(_AEC_CBP + 4) != 0) {
      if (this._aec.Decision(_AEC_CBP + 5) != 0)
        cbp |= 3 << 4;
      else
        cbp |= 1 << (4 + this._aec.Decision(_AEC_CBP + 5));
    }

    this._leftCbp = cbp;
    this._topCbp[this._mbx] = (byte)cbp;
    return cbp;
  }

  private int _AecMbQpDelta() {
    var context = _AEC_MB_QP_DELTA + (this._prevDeltaQp != 0 ? 1 : 0);
    var v = 0;
    while (this._aec.Decision(context) == 0) {
      ++v;
      context = _AEC_MB_QP_DELTA + (v == 1 ? 2 : 3);
      if (v > 64)
        throw new InvalidDataException("Chinese AVS: mb_qp_delta out of range.");
    }

    if (v != 0)
      v = (v & 1) != 0 ? (v + 1) / 2 : -((v + 1) / 2);
    if (v is < -32 or > 31)
      throw new InvalidDataException("Chinese AVS: mb_qp_delta out of range.");

    return v;
  }

  // ------------------------------------------------------------------------------------------
  // Macroblocks
  // ------------------------------------------------------------------------------------------

  private void _SetMvIntra() {
    this._mv[_MV_FWD_X0] = _IntraMv;
    this._SetMvs(_MV_FWD_X0, _BLK_16X16);
    this._mv[_MV_BWD_X0] = _IntraMv;
    this._SetMvs(_MV_BWD_X0, _BLK_16X16);
    if (!this._IsB)
      this._colTypeBase[this._mbidx] = _I_8X8;
  }

  private readonly byte[] _intraTop = new byte[18];

  private void _DecodeMacroblockI(int cbpCode) {
    var gb = this._gb;
    this._InitMacroblock();
    this._leftMbType = _I_8X8;
    this._topMbType[this._mbx] = _I_8X8;

    for (var block = 0; block < 4; ++block) {
      var pos = _Scan3x3[block];
      var nA = this._predModeY[pos - 1];
      var nB = this._predModeY[pos - 3];
      var predicted = Math.Min(nA, nB);
      if (predicted == _NOT_AVAIL)
        predicted = _INTRA_L_LP;
      if (this._aecEnable)
        predicted = this._AecIntraLumaPredMode(predicted);
      else if (gb.ReadBit() == 0) {
        var remaining = gb.Read(2);
        predicted = remaining + (remaining >= predicted ? 1 : 0);
      }

      this._predModeY[pos] = predicted;
    }

    int chromaMode;
    if (this._aecEnable)
      chromaMode = this._AecIntraChromaPredMode();
    else {
      chromaMode = gb.ReadUnsignedGolomb();
      if (chromaMode > 6)
        throw new InvalidDataException("Chinese AVS: illegal intra chroma prediction mode.");
    }

    chromaMode = this._ModifyMacroblockI(chromaMode);

    if (this._aecEnable)
      this._cbp = this._AecCbp();
    else {
      if (this._IsI && this._field == 0)
        cbpCode = gb.ReadUnsignedGolomb();
      if ((uint)cbpCode > 63)
        throw new InvalidDataException("Chinese AVS: illegal intra cbp.");
      this._cbp = CavsTables.CodedBlockPattern[cbpCode * 2];
    }

    this._DecodeMbQpDelta();

    var cur = this._cur!;
    var top = this._intraTop;
    for (var block = 0; block < 4; ++block) {
      var d = this._cy + this._lumaScan[block];
      var (left, leftOffset) = this._LoadIntraPredLuma(top, block);
      CavsDsp.IntraPredict(CavsDsp.LumaPredictor[this._predModeY[_Scan3x3[block]]], cur.Luma, d, this._lStride, top, 0, left, leftOffset);
      if ((this._cbp & (1 << block)) != 0)
        this._DecodeResidual(CavsTables.Intra, 1, false, this._qp, cur.Luma, d, this._lStride);
    }

    this._LoadIntraPredChroma();
    var predictor = CavsDsp.ChromaPredictor[chromaMode];
    CavsDsp.IntraPredict(predictor, cur.Cb, this._cu, this._cStride, this._topBorderU, this._mbx * 10, this._leftBorderU, 0);
    CavsDsp.IntraPredict(predictor, cur.Cr, this._cv, this._cStride, this._topBorderV, this._mbx * 10, this._leftBorderV, 0);

    this._DecodeResidualChroma();
    this._Filter(_I_8X8);
    this._SetMvIntra();
  }

  private void _SetIntraModeDefault() {
    var mode = this._streamRevision > 0 ? _NOT_AVAIL : _INTRA_L_LP;
    this._predModeY[3] = this._predModeY[6] = mode;
    this._topPredY[this._mbx * 2] = this._topPredY[this._mbx * 2 + 1] = mode;
  }

  /// <summary>decode_ref_index: one mb_reference_index turned into a reference list index (table 26, 9.4.5).</summary>
  private int _DecodeRefIndex(int list, int p) {
    var baseIndex = this._refBase[list];
    var max = this._picStructure == 0 && this._IsP ? 3 : 1;
    var index = 0;
    if (this._refFlag == 0 && (this._IsP || (this._IsB && this._picStructure == 0))) {
      if (this._aecEnable) {
        var a = this._mv[p - 1].RefIdx > 0 ? 1 : 0;
        var b = this._mv[p - 4].RefIdx > 0 ? 1 : 0;
        index = this._AecRefIndex(a + 2 * b, max);
      } else
        index = this._gb.Read(max > 1 ? 2 : 1);
    }

    this._mv[p].Ref = (short)(baseIndex + index);
    this._mv[p].RefIdx = (short)index;
    return baseIndex + index;
  }

  private void _DecodeMv(int p, int c, int mode, int size, int reference) {
    if (this._aecEnable && mode < _MV_PRED_PSKIP)
      this._AecMv(p);
    this._Mv(p, c, mode, size, reference);
  }

  private void _SetInterMbContext(int mbType, bool skip) {
    this._leftMbType = mbType;
    this._topMbType[this._mbx] = (byte)mbType;
    this._leftCPredMode = _INTRA_C_LP;
    this._topCPredMode[this._mbx] = _INTRA_C_LP;
    if (skip) {
      this._leftCbp = 0;
      this._topCbp[this._mbx] = 0;
      this._prevDeltaQp = 0;
    }
  }

  private void _DecodeMacroblockP(int mbType) {
    this._InitMacroblock();
    this._SetInterMbContext(mbType, mbType == _P_SKIP);
    switch (mbType) {
      case _P_SKIP:
        this._DecodeMv(_MV_FWD_X0, _MV_FWD_C2, _MV_PRED_PSKIP, _BLK_16X16, this._refBase[0] + this._pFieldSkip);
        break;

      case _P_16X16: {
        var r0 = this._DecodeRefIndex(0, _MV_FWD_X0);
        this._DecodeMv(_MV_FWD_X0, _MV_FWD_C2, _MV_PRED_MEDIAN, _BLK_16X16, r0);
        break;
      }

      case _P_16X8: {
        var r0 = this._DecodeRefIndex(0, _MV_FWD_X0);
        var r2 = this._DecodeRefIndex(0, _MV_FWD_X2);
        this._DecodeMv(_MV_FWD_X0, _MV_FWD_C2, _MV_PRED_TOP, _BLK_16X8, r0);
        this._DecodeMv(_MV_FWD_X2, _MV_FWD_A1, _MV_PRED_LEFT, _BLK_16X8, r2);
        break;
      }

      case _P_8X16: {
        var r0 = this._DecodeRefIndex(0, _MV_FWD_X0);
        var r1 = this._DecodeRefIndex(0, _MV_FWD_X1);
        this._DecodeMv(_MV_FWD_X0, _MV_FWD_B3, _MV_PRED_LEFT, _BLK_8X16, r0);
        this._DecodeMv(_MV_FWD_X1, _MV_FWD_C2, _MV_PRED_TOPRIGHT, _BLK_8X16, r1);
        break;
      }

      case _P_8X8: {
        var r0 = this._DecodeRefIndex(0, _MV_FWD_X0);
        var r1 = this._DecodeRefIndex(0, _MV_FWD_X1);
        var r2 = this._DecodeRefIndex(0, _MV_FWD_X2);
        var r3 = this._DecodeRefIndex(0, _MV_FWD_X3);
        this._DecodeMv(_MV_FWD_X0, _MV_FWD_B3, _MV_PRED_MEDIAN, _BLK_8X8, r0);
        this._DecodeMv(_MV_FWD_X1, _MV_FWD_C2, _MV_PRED_MEDIAN, _BLK_8X8, r1);
        this._DecodeMv(_MV_FWD_X2, _MV_FWD_X1, _MV_PRED_MEDIAN, _BLK_8X8, r2);
        this._DecodeMv(_MV_FWD_X3, _MV_FWD_X0, _MV_PRED_MEDIAN, _BLK_8X8, r3);
        break;
      }

      default:
        throw new InvalidDataException($"Chinese AVS: invalid mb_type {mbType} in a P picture.");
    }

    this._Inter(mbType);
    this._SetIntraModeDefault();
    this._StoreMvs();
    if (mbType != _P_SKIP)
      this._DecodeResidualInter();
    this._Filter(mbType);
    this._colTypeBase[this._mbidx] = (byte)mbType;
  }

  private void _DecodeMacroblockB(int mbType) {
    Span<int> subType = stackalloc int[4];
    Span<int> refForward = stackalloc int[4];
    Span<int> refBackward = stackalloc int[4];
    var mv = this._mv;
    var col = this._mbidx - (this._bFieldEnhanced != 0 && this._field != 0 ? this._mbWidth * this._mbHeight / 2 : 0);

    this._InitMacroblock();
    this._SetInterMbContext(mbType, mbType == _B_SKIP);

    mv[_MV_FWD_X0] = _DirectMv;
    this._SetMvs(_MV_FWD_X0, _BLK_16X16);
    mv[_MV_BWD_X0] = _DirectMv;
    this._SetMvs(_MV_BWD_X0, _BLK_16X16);
    switch (mbType) {
      case _B_SKIP:
      case _B_DIRECT:
        if (this._colTypeBase[col] == 0) {
          this._Mv(_MV_FWD_X0, _MV_FWD_C2, _MV_PRED_BSKIP, _BLK_16X16, this._refBase[0]);
          this._Mv(_MV_BWD_X0, _MV_BWD_C2, _MV_PRED_BSKIP, _BLK_16X16, this._refBase[1]);
        } else
          for (var block = 0; block < 4; ++block)
            this._MvPredDirect(_MvScan[block], this._colMv[col * 4 + block]);
        break;

      case _B_FWD_16X16:
        refForward[0] = this._DecodeRefIndex(0, _MV_FWD_X0);
        this._DecodeMv(_MV_FWD_X0, _MV_FWD_C2, _MV_PRED_MEDIAN, _BLK_16X16, refForward[0]);
        break;

      case _B_SYM_16X16:
        refForward[0] = this._DecodeRefIndex(0, _MV_FWD_X0);
        this._DecodeMv(_MV_FWD_X0, _MV_FWD_C2, _MV_PRED_MEDIAN, _BLK_16X16, refForward[0]);
        this._MvPredSym(_MV_FWD_X0, _BLK_16X16);
        break;

      case _B_BWD_16X16:
        refBackward[0] = this._DecodeRefIndex(1, _MV_BWD_X0);
        this._DecodeMv(_MV_BWD_X0, _MV_BWD_C2, _MV_PRED_MEDIAN, _BLK_16X16, refBackward[0]);
        break;

      case _B_8X8: {
        const int temporary = 7;
        var flags = 0;
        for (var block = 0; block < 4; ++block)
          subType[block] = this._aecEnable ? this._AecMbPartType() : this._gb.Read(2);
        for (var block = 0; block < 4; ++block)
          if (subType[block] is _B_SUB_FWD or _B_SUB_SYM)
            refForward[block] = this._DecodeRefIndex(0, _MvScan[block]);
        for (var block = 0; block < 4; ++block)
          if (subType[block] == _B_SUB_BWD)
            refBackward[block] = this._DecodeRefIndex(1, _MvScan[block] + _MV_BWD_OFFS);
        for (var block = 0; block < 4; ++block)
          switch (subType[block]) {
            case _B_SUB_DIRECT:
              if (this._colTypeBase[col] == 0) {
                if (flags == 0) {
                  if (block > 0) {
                    mv[temporary] = mv[_MV_FWD_X0];
                    mv[temporary + _MV_BWD_OFFS] = mv[_MV_FWD_X0 + _MV_BWD_OFFS];
                  }

                  this._Mv(_MV_FWD_X0, _MV_FWD_C2, _MV_PRED_BSKIP, _BLK_8X8, this._refBase[0]);
                  this._Mv(_MV_FWD_X0 + _MV_BWD_OFFS, _MV_FWD_C2 + _MV_BWD_OFFS, _MV_PRED_BSKIP, _BLK_8X8, this._refBase[1]);
                  if (block > 0) {
                    flags = _MvScan[block];
                    mv[flags] = mv[_MV_FWD_X0];
                    mv[flags + _MV_BWD_OFFS] = mv[_MV_FWD_X0 + _MV_BWD_OFFS];
                    mv[_MV_FWD_X0] = mv[temporary];
                    mv[_MV_FWD_X0 + _MV_BWD_OFFS] = mv[temporary + _MV_BWD_OFFS];
                  } else
                    flags = _MV_FWD_X0;
                } else {
                  mv[_MvScan[block]] = mv[flags];
                  mv[_MvScan[block] + _MV_BWD_OFFS] = mv[flags + _MV_BWD_OFFS];
                }
              } else
                this._MvPredDirect(_MvScan[block], this._colMv[col * 4 + block]);
              break;

            case _B_SUB_FWD:
              this._DecodeMv(_MvScan[block], _MvScan[block] - 3, _MV_PRED_MEDIAN, _BLK_8X8, refForward[block]);
              break;

            case _B_SUB_SYM:
              this._DecodeMv(_MvScan[block], _MvScan[block] - 3, _MV_PRED_MEDIAN, _BLK_8X8, refForward[block]);
              this._MvPredSym(_MvScan[block], _BLK_8X8);
              break;
          }

        for (var block = 0; block < 4; ++block)
          if (subType[block] == _B_SUB_BWD)
            this._DecodeMv(_MvScan[block] + _MV_BWD_OFFS, _MvScan[block] + _MV_BWD_OFFS - 3, _MV_PRED_MEDIAN, _BLK_8X8, refBackward[block]);
        break;
      }

      default: {
        if (mbType <= _B_SYM_16X16)
          throw new InvalidDataException($"Chinese AVS: invalid mb_type {mbType} in a B picture.");

        var flags = _PartitionFlags[mbType];
        if ((mbType & 1) != 0) {
          if ((flags & _FWD0) != 0)
            refForward[0] = this._DecodeRefIndex(0, _MV_FWD_X0);
          if ((flags & _FWD1) != 0)
            refForward[2] = this._DecodeRefIndex(0, _MV_FWD_X2);
          if ((flags & _BWD0) != 0)
            refBackward[0] = this._DecodeRefIndex(1, _MV_BWD_X0);
          if ((flags & _BWD1) != 0)
            refBackward[2] = this._DecodeRefIndex(1, _MV_BWD_OFFS + _MV_FWD_X2);
          if ((flags & _FWD0) != 0)
            this._DecodeMv(_MV_FWD_X0, _MV_FWD_C2, _MV_PRED_TOP, _BLK_16X8, refForward[0]);
          if ((flags & _SYM0) != 0)
            this._MvPredSym(_MV_FWD_X0, _BLK_16X8);
          if ((flags & _FWD1) != 0)
            this._DecodeMv(_MV_FWD_X2, _MV_FWD_A1, _MV_PRED_LEFT, _BLK_16X8, refForward[2]);
          if ((flags & _SYM1) != 0)
            this._MvPredSym(_MV_FWD_X2, _BLK_16X8);
          if ((flags & _BWD0) != 0)
            this._DecodeMv(_MV_BWD_X0, _MV_BWD_C2, _MV_PRED_TOP, _BLK_16X8, refBackward[0]);
          if ((flags & _BWD1) != 0)
            this._DecodeMv(_MV_BWD_OFFS + _MV_FWD_X2, _MV_BWD_A1, _MV_PRED_LEFT, _BLK_16X8, refBackward[2]);
        } else {
          if ((flags & _FWD0) != 0)
            refForward[0] = this._DecodeRefIndex(0, _MV_FWD_X0);
          if ((flags & _FWD1) != 0)
            refForward[1] = this._DecodeRefIndex(0, _MV_FWD_X1);
          if ((flags & _BWD0) != 0)
            refBackward[0] = this._DecodeRefIndex(1, _MV_BWD_X0);
          if ((flags & _BWD1) != 0)
            refBackward[1] = this._DecodeRefIndex(1, _MV_BWD_X1);
          if ((flags & _FWD0) != 0)
            this._DecodeMv(_MV_FWD_X0, _MV_FWD_B3, _MV_PRED_LEFT, _BLK_8X16, refForward[0]);
          if ((flags & _SYM0) != 0)
            this._MvPredSym(_MV_FWD_X0, _BLK_8X16);
          if ((flags & _FWD1) != 0)
            this._DecodeMv(_MV_FWD_X1, _MV_FWD_C2, _MV_PRED_TOPRIGHT, _BLK_8X16, refForward[1]);
          if ((flags & _SYM1) != 0)
            this._MvPredSym(_MV_FWD_X1, _BLK_8X16);
          if ((flags & _BWD0) != 0)
            this._DecodeMv(_MV_BWD_X0, _MV_BWD_B3, _MV_PRED_LEFT, _BLK_8X16, refBackward[0]);
          if ((flags & _BWD1) != 0)
            this._DecodeMv(_MV_BWD_X1, _MV_BWD_C2, _MV_PRED_TOPRIGHT, _BLK_8X16, refBackward[1]);
        }

        break;
      }
    }

    this._Inter(mbType);
    this._SetIntraModeDefault();
    if (mbType != _B_SKIP)
      this._DecodeResidualInter();
    this._Filter(mbType);
  }

  /// <summary>decode_mb_pb_layer: one macroblock of a P or B coded macroblock layer (table 25).</summary>
  private void _DecodeMacroblockPb(ref int skipCount) {
    var b = this._IsB;
    var skip = b ? _B_SKIP : _P_SKIP;
    var last = b ? _B_8X8 : _P_8X8;
    var gb = this._gb;

    if (this._skipModeFlag != 0 && skipCount < 0) {
      if (this._aecEnable)
        skipCount = this._AecMbSkipRun();
      else {
        if (gb.BitsLeft < 1)
          throw new InvalidDataException("Chinese AVS: the picture data is truncated.");
        skipCount = gb.ReadUnsignedGolomb();
      }
    }

    var skipped = this._skipModeFlag != 0 && skipCount-- != 0;
    int mbType;
    if (skipped)
      mbType = skip;
    else if (this._aecEnable)
      mbType = (b ? this._AecMbTypeB() : this._AecMbTypeP()) + skip;
    else {
      if (gb.BitsLeft < 1)
        throw new InvalidDataException("Chinese AVS: the picture data is truncated.");
      mbType = gb.ReadUnsignedGolomb() + skip + this._skipModeFlag;
    }

    if (mbType > last)
      this._DecodeMacroblockI(mbType - last - 1);
    else if (b)
      this._DecodeMacroblockB(mbType);
    else
      this._DecodeMacroblockP(mbType);

    if (this._aecEnable && (!skipped || skipCount == 0) && this._aec.StuffingBit() != 0)
      this._AecEndOfSlice();
  }
}
