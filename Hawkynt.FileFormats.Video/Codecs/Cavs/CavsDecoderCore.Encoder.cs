using System;

namespace FileFormat.Codecs.Cavs;

/// <summary>
/// The encoding side: the same macroblock process with the decisions taken from a source picture
/// instead of read from a bitstream.
/// </summary>
/// <remarks>
/// Every reconstruction step an encoder must mirror — the neighbour loading and availability rules
/// of intra prediction, motion vector prediction, motion compensation, dequantisation, the inverse
/// transform and the deblocking filter — is the decoder's own code here, called in the decoder's
/// order. The encoder therefore cannot drift from what a decoder reconstructs; what remains its own
/// is choosing, the forward transform and quantiser, and writing the syntax the decoder will read.
/// <para/>
/// The pictures it codes are JiZhun, progressive and 2D-VLC: intra pictures, and P pictures
/// predicting from the one previous picture with <c>skip_mode_flag</c> set, so a macroblock is
/// skipped, coded as P_16X16 with one motion vector, or coded intra. Every intra 8x8 block uses the
/// most probable luma mode and every intra macroblock DC chroma, both of which the decoder adapts to
/// the neighbours available. The picture quantisation parameter is fixed and one slice covers the
/// picture.
/// </remarks>
internal sealed partial class CavsDecoderCore {

  private readonly short[][] _codedLevels = [new short[65], new short[65], new short[65], new short[65], new short[65], new short[65]];
  private readonly byte[][] _codedRuns = [new byte[65], new byte[65], new byte[65], new byte[65], new byte[65], new byte[65]];
  private readonly int[] _codedCounts = new int[6];
  private readonly double[] _transformScratch = new double[64];
  private readonly int[] _residual = new int[64];
  private readonly byte[] _savedLuma = new byte[16 * 16];

  /// <summary>The basis rows of the 8x8 integer transform (clause 9.6.3).</summary>
  private static readonly int[] _TransformBasis = [
    8, 8, 8, 8, 8, 8, 8, 8,
    10, 9, 6, 2, -2, -6, -9, -10,
    10, 4, -4, -10, -10, -4, 4, 10,
    9, -2, -10, -6, 6, 10, 2, -9,
    8, -8, -8, 8, 8, -8, -8, 8,
    6, -10, 2, 9, -9, -2, 10, -6,
    4, -10, 10, -4, -4, 10, -10, 4,
    2, -6, 9, -10, 10, -9, 6, -2,
  ];

  /// <summary>The squared norms of <see cref="_TransformBasis"/>'s rows; the rows are orthogonal.</summary>
  private static readonly int[] _BasisNormSquared = [512, 442, 464, 442, 512, 442, 464, 442];

  /// <summary>The intra (even) and inter (odd) cbp code of each coded block pattern, inverting table 27.</summary>
  private static readonly int[] _CbpCodes = _InvertCodedBlockPattern();

  private static int[] _InvertCodedBlockPattern() {
    var codes = new int[128];
    for (var code = 0; code < 64; ++code) {
      codes[CavsTables.CodedBlockPattern[code * 2] * 2] = code;
      codes[CavsTables.CodedBlockPattern[code * 2 + 1] * 2 + 1] = code;
    }

    return codes;
  }

  /// <summary>Takes the sequence parameters from a sequence header the encoder wrote.</summary>
  internal void AdoptSequenceHeader(byte[] unit) {
    this.DecodeUnit(unit);
    this._gotKeyframe = true;
  }

  /// <summary>
  /// Codes one progressive picture of <paramref name="source"/> after its picture start code, returning
  /// the reconstruction. <paramref name="source"/> holds the coded area: luma at stride
  /// <c>16*mbWidth</c>, then Cb and Cr at half that.
  /// </summary>
  internal CavsFrame EncodePicture(CavsBitWriter w, byte[] source, bool intra, int distance, int qp) {
    var codedWidth = this._mbWidth * 16;
    var codedHeight = this._mbHeight * 16;
    var type = intra || this._dpb[0] == null ? CavsPictureType.Intra : CavsPictureType.Predicted;

    // the header, as _DecodePicture reads it
    w.PreventStartCodeEmulation = false;
    w.WriteStartCode(type == CavsPictureType.Intra ? IntraPictureStartCode : InterPictureStartCode);
    w.PreventStartCodeEmulation = true;
    w.WriteBits(16, 0xFFFF);                      // bbv_delay
    if (type == CavsPictureType.Intra) {
      w.WriteBit(0);                              // time_code_flag
      w.WriteBit(1);                              // marker_bit
    } else
      w.WriteBits(2, 1);                          // picture_coding_type: P
    w.WriteBits(8, (uint)(distance & 0xFF));      // picture_distance
    if (this._lowDelay != 0)
      w.WriteUnsignedGolomb(0);                   // bbv_check_times
    w.WriteBit(1);                                // progressive_frame
    w.WriteBit(0);                                // top_field_first
    w.WriteBit(0);                                // repeat_first_field
    w.WriteBit(1);                                // fixed_picture_qp
    w.WriteBits(6, (uint)qp);                     // picture_qp
    if (type == CavsPictureType.Intra)
      w.WriteBits(4, 0);                          // reserved_bits
    else {
      w.WriteBit(1);                              // picture_reference_flag
      w.WriteBit(0);                              // no_forward_reference_flag
      w.WriteBit(0);                              // pb_field_enhanced_flag
      w.WriteBits(2, 0);                          // reserved_bits
      w.WriteBit(1);                              // skip_mode_flag
    }

    w.WriteBit(0);                                // loop_filter_disable
    w.WriteBit(0);                                // loop_filter_parameter_flag
    w.WriteStuffing();

    // the state those fields leave
    this._stc = type == CavsPictureType.Intra ? IntraPictureStartCode : InterPictureStartCode;
    this._cur = new(codedWidth, codedHeight) { Type = type, Poc = (distance & 0xFF) * 2 };
    if (type == CavsPictureType.Intra)
      this._streamRevision = 1;
    this._progressive = 1;
    this._picStructure = 1;
    this._scanTable = CavsTables.FrameScan;
    this._topFieldFirst = 0;
    this._picQpFixed = this._qpFixed = 1;
    this._qp = qp;
    this._skipModeFlag = type == CavsPictureType.Intra ? 0 : 1;
    this._refFlag = 1;
    this._loopFilterDisable = 0;
    this._alphaOffset = this._betaOffset = 0;
    this._aecEnable = false;
    this._weightingQuant = false;
    this._chromaQpDelta[0] = this._chromaQpDelta[1] = 0;
    this._bFieldEnhanced = this._pFieldSkip = 0;
    this._InitPicture();
    this._SetRefList();

    // one slice from row 0
    w.PreventStartCodeEmulation = false;
    w.WriteStartCode(0);
    w.PreventStartCodeEmulation = true;
    if (this._height > 2800)
      w.WriteBits(3, 0);                          // slice_vertical_position_extension
    this._mby = 0;
    this._mbidx = 0;
    this._SetMacroblockRow();
    this._flags &= ~(_B_AVAIL | _C_AVAIL);
    if (type != CavsPictureType.Intra)
      w.WriteBit(0);                              // slice_weighting_flag

    var skipRun = 0;
    do {
      if (type == CavsPictureType.Intra)
        this._EncodeMacroblockI(w, source, false);
      else
        this._EncodeMacroblockP(w, source, ref skipRun);
    } while (this._NextMacroblock());

    if (skipRun > 0)
      w.WriteUnsignedGolomb(skipRun);
    w.WriteStuffing();
    w.PreventStartCodeEmulation = false;

    var cur = this._cur;
    this._dpb[1] = this._dpb[0];
    this._dpbPoc[1] = this._dpbPoc[0];
    this._dpb[0] = cur;
    this._dpbPoc[0] = cur.Poc;
    return cur;
  }

  // ------------------------------------------------------------------------------------------
  // Macroblocks
  // ------------------------------------------------------------------------------------------

  private int _SourceLumaOffset() => this._mby * 16 * this._mbWidth * 16 + this._mbx * 16;

  private int _SourceChromaOffset(int plane) {
    var chromaWidth = this._mbWidth * 8;
    var planeOffset = this._mbWidth * 16 * this._mbHeight * 16 + plane * chromaWidth * this._mbHeight * 8;
    return planeOffset + this._mby * 8 * chromaWidth + this._mbx * 8;
  }

  /// <summary>An intra macroblock with the most probable luma modes and DC chroma, as _DecodeMacroblockI decodes it.</summary>
  private void _EncodeMacroblockI(CavsBitWriter w, byte[] source, bool inPredictedPicture) {
    this._InitMacroblock();
    this._leftMbType = _I_8X8;
    this._topMbType[this._mbx] = _I_8X8;

    for (var block = 0; block < 4; ++block) {
      var pos = _Scan3x3[block];
      var predicted = Math.Min(this._predModeY[pos - 1], this._predModeY[pos - 3]);
      this._predModeY[pos] = predicted == _NOT_AVAIL ? _INTRA_L_LP : predicted;
    }

    var chromaMode = this._ModifyMacroblockI(_INTRA_C_LP);

    var cur = this._cur!;
    var top = this._intraTop;
    var cbp = 0;
    var lumaSource = this._SourceLumaOffset();
    var sourceStride = this._mbWidth * 16;
    for (var block = 0; block < 4; ++block) {
      var d = this._cy + this._lumaScan[block];
      var (left, leftOffset) = this._LoadIntraPredLuma(top, block);
      CavsDsp.IntraPredict(CavsDsp.LumaPredictor[this._predModeY[_Scan3x3[block]]], cur.Luma, d, this._lStride, top, 0, left, leftOffset);
      var s = lumaSource + (block & 1) * 8 + (block >> 1) * 8 * sourceStride;
      if (this._CodeBlock(block, source, s, sourceStride, cur.Luma, d, this._lStride, this._qp, true, CavsTables.Intra, 1))
        cbp |= 1 << block;
    }

    this._LoadIntraPredChroma();
    var predictor = CavsDsp.ChromaPredictor[chromaMode];
    CavsDsp.IntraPredict(predictor, cur.Cb, this._cu, this._cStride, this._topBorderU, this._mbx * 10, this._leftBorderU, 0);
    CavsDsp.IntraPredict(predictor, cur.Cr, this._cv, this._cStride, this._topBorderV, this._mbx * 10, this._leftBorderV, 0);
    cbp |= this._CodeChroma(source, true);

    this._cbp = cbp;
    this._DecodeMbQpDelta();
    this._Filter(_I_8X8);
    this._SetMvIntra();

    var cbpCode = _CbpCodes[cbp * 2];
    if (inPredictedPicture)
      w.WriteUnsignedGolomb(4 + cbpCode);         // mb_type above P_8X8
    for (var block = 0; block < 4; ++block)
      w.WriteBit(1);                              // pred_mode_flag: the most probable mode
    w.WriteUnsignedGolomb(_INTRA_C_LP);           // intra_chroma_pred_mode
    if (!inPredictedPicture)
      w.WriteUnsignedGolomb(cbpCode);
    this._WriteCodedBlocks(w, cbp, CavsTables.Intra, 1);
  }

  /// <summary>A P macroblock: skipped, P_16X16 from the previous picture, or intra.</summary>
  private void _EncodeMacroblockP(CavsBitWriter w, byte[] source, ref int skipRun) {
    var cur = this._cur!;
    var reference = this._refFrame[0]!;
    var sourceStride = this._mbWidth * 16;
    var lumaSource = this._SourceLumaOffset();

    // what P_SKIP would give
    this._InitMacroblock();
    this._SetInterMbContext(_P_SKIP, true);
    this._Mv(_MV_FWD_X0, _MV_FWD_C2, _MV_PRED_PSKIP, _BLK_16X16, this._refBase[0]);
    var skipMv = this._mv[_MV_FWD_X0];
    this._Inter(_P_SKIP);
    var skipCost = this._PredictionSad(source, lumaSource, sourceStride);
    var skipIsExact = this._ResidualQuantisesToZero(source);

    if (!skipIsExact) {
      // whole-sample search around zero and the skip vector
      var bestX = 0;
      var bestY = 0;
      var bestCost = int.MaxValue;
      var centres = (ReadOnlySpan<(int X, int Y)>)[(0, 0), ((skipMv.X + 2) >> 2, (skipMv.Y + 2) >> 2)];
      foreach (var (cx, cy) in centres)
        for (var dy = -_SEARCH_RANGE; dy <= _SEARCH_RANGE; ++dy)
          for (var dx = -_SEARCH_RANGE; dx <= _SEARCH_RANGE; ++dx) {
            var cost = this._IntegerSad(source, lumaSource, sourceStride, reference, cx + dx, cy + dy, bestCost);
            if (cost < bestCost) {
              bestCost = cost;
              bestX = cx + dx;
              bestY = cy + dy;
            }
          }

      var target = new CavsVector(bestX * 4, bestY * 4, 0, 0, 0);
      if (skipCost <= bestCost) {
        target = new(skipMv.X, skipMv.Y, 0, 0, 0);
        bestCost = skipCost;
      }

      if (bestCost > this._IntraEstimate(source, lumaSource, sourceStride) + 512) {
        w.WriteUnsignedGolomb(skipRun);
        skipRun = 0;
        this._EncodeMacroblockI(w, source, true);
        return;
      }

      // P_16X16 at the chosen vector, as _DecodeMacroblockP decodes it
      this._InitMacroblock();
      this._SetInterMbContext(_P_16X16, false);
      this._mv[_MV_FWD_X0].Ref = (short)this._refBase[0];
      this._mv[_MV_FWD_X0].RefIdx = 0;
      this._encodeTarget = target;
      this._Mv(_MV_FWD_X0, _MV_FWD_C2, _MV_PRED_MEDIAN, _BLK_16X16, this._refBase[0]);
      this._encodeTarget = null;
      var mvdX = this._mvd[_MV_FWD_X0, 0];
      var mvdY = this._mvd[_MV_FWD_X0, 1];
      this._Inter(_P_16X16);
      this._SetIntraModeDefault();
      this._StoreMvs();

      var cbp = 0;
      for (var block = 0; block < 4; ++block) {
        var s = lumaSource + (block & 1) * 8 + (block >> 1) * 8 * sourceStride;
        if (this._CodeBlock(block, source, s, sourceStride, cur.Luma, this._cy + this._lumaScan[block], this._lStride, this._qp, false, CavsTables.Inter, 0))
          cbp |= 1 << block;
      }

      cbp |= this._CodeChroma(source, false);
      this._cbp = cbp;
      this._DecodeMbQpDelta();
      this._Filter(_P_16X16);
      this._colTypeBase[this._mbidx] = _P_16X16;

      w.WriteUnsignedGolomb(skipRun);             // mb_skip_run
      skipRun = 0;
      w.WriteUnsignedGolomb(0);                   // mb_type: P_16X16
      w.WriteSignedGolomb(mvdX);
      w.WriteSignedGolomb(mvdY);
      w.WriteUnsignedGolomb(_CbpCodes[cbp * 2 + 1]);
      this._WriteCodedBlocks(w, cbp, CavsTables.Inter, 0);
      return;
    }

    // P_SKIP: the prediction is already in place
    this._SetIntraModeDefault();
    this._StoreMvs();
    this._Filter(_P_SKIP);
    this._colTypeBase[this._mbidx] = _P_SKIP;
    ++skipRun;
  }

  private const int _SEARCH_RANGE = 7;

  private int _PredictionSad(byte[] source, int offset, int stride) {
    var luma = this._cur!.Luma;
    var sad = 0;
    for (var y = 0; y < 16; ++y)
      for (var x = 0; x < 16; ++x)
        sad += Math.Abs(source[offset + y * stride + x] - luma[this._cy + y * this._lStride + x]);
    return sad;
  }

  /// <summary>The luma SAD of a whole-sample vector, reading the reference with clamped coordinates as motion compensation does.</summary>
  private int _IntegerSad(byte[] source, int offset, int stride, CavsFrame reference, int mx, int my, int limit) {
    var width = this._mbWidth * 16;
    var height = this._mbHeight * 16;
    var x0 = this._mbx * 16 + mx;
    var y0 = this._mby * 16 + my;
    var sad = 0;
    for (var y = 0; y < 16; ++y) {
      var row = Math.Clamp(y0 + y, 0, height - 1) * reference.LumaStride;
      for (var x = 0; x < 16; ++x)
        sad += Math.Abs(source[offset + y * stride + x] - reference.Luma[row + Math.Clamp(x0 + x, 0, width - 1)]);
      if (sad >= limit)
        return sad;
    }

    return sad;
  }

  /// <summary>The luma's sum of absolute deviation from its mean, a stand-in for what intra coding costs.</summary>
  private int _IntraEstimate(byte[] source, int offset, int stride) {
    var sum = 0;
    for (var y = 0; y < 16; ++y)
      for (var x = 0; x < 16; ++x)
        sum += source[offset + y * stride + x];

    var mean = (sum + 128) >> 8;
    var deviation = 0;
    for (var y = 0; y < 16; ++y)
      for (var x = 0; x < 16; ++x)
        deviation += Math.Abs(source[offset + y * stride + x] - mean);
    return deviation;
  }

  /// <summary>Whether every block of the prediction now in the frame would quantise to nothing.</summary>
  private bool _ResidualQuantisesToZero(byte[] source) {
    var cur = this._cur!;
    var sourceStride = this._mbWidth * 16;
    var lumaSource = this._SourceLumaOffset();
    for (var block = 0; block < 4; ++block) {
      var s = lumaSource + (block & 1) * 8 + (block >> 1) * 8 * sourceStride;
      if (this._Quantise(source, s, sourceStride, cur.Luma, this._cy + this._lumaScan[block], this._lStride, this._qp, false, null) > 0)
        return false;
    }

    var chromaStride = this._mbWidth * 8;
    for (var plane = 0; plane < 2; ++plane) {
      var qp = this._ChromaQp(this._qp, plane);
      if (this._Quantise(source, this._SourceChromaOffset(plane), chromaStride, plane == 0 ? cur.Cb : cur.Cr, plane == 0 ? this._cu : this._cv, this._cStride, qp, false, null) > 0)
        return false;
    }

    return true;
  }

  private int _CodeChroma(byte[] source, bool intra) {
    var cur = this._cur!;
    var chromaStride = this._mbWidth * 8;
    var cbp = 0;
    for (var plane = 0; plane < 2; ++plane) {
      var qp = this._ChromaQp(this._qp, plane);
      if (this._CodeBlock(4 + plane, source, this._SourceChromaOffset(plane), chromaStride,
            plane == 0 ? cur.Cb : cur.Cr, plane == 0 ? this._cu : this._cv, this._cStride, qp, intra, CavsTables.Chroma, 0))
        cbp |= 1 << (4 + plane);
    }

    return cbp;
  }

  // ------------------------------------------------------------------------------------------
  // Residual blocks
  // ------------------------------------------------------------------------------------------

  /// <summary>
  /// Transforms, quantises and reconstructs one 8x8 block against the prediction in the frame, keeping
  /// its level/run pairs as block <paramref name="index"/> for writing; <c>false</c> when nothing is coded.
  /// </summary>
  private bool _CodeBlock(int index, byte[] source, int sourceOffset, int sourceStride, byte[] plane, int offset, int stride,
    int qp, bool intra, CavsVlcTable[] tables, int escapeOrder) {
    var count = this._Quantise(source, sourceOffset, sourceStride, plane, offset, stride, qp, intra, null);
    this._codedCounts[index] = count;
    if (count == 0)
      return false;

    this._Quantise(source, sourceOffset, sourceStride, plane, offset, stride, qp, intra, this._levelBuffer);
    this._CodePairs(null, tables, escapeOrder, count);
    Array.Copy(this._levelBuffer, this._codedLevels[index], count);
    Array.Copy(this._runBuffer, this._codedRuns[index], count);
    this._FinishResidualBlock(qp, plane, offset, stride, count);
    return true;
  }

  /// <summary>
  /// Forward transform and dead-zone quantiser of source minus prediction; with
  /// <paramref name="levels"/> given, fills the level and run buffers in the decoder's order (the
  /// highest scan position first). Returns the number of nonzero levels.
  /// </summary>
  private int _Quantise(byte[] source, int sourceOffset, int sourceStride, byte[] plane, int offset, int stride, int qp, bool intra, short[]? levels) {
    var residual = this._residual;
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x)
        residual[y * 8 + x] = source[sourceOffset + y * sourceStride + x] - plane[offset + y * stride + x];

    // C = T R T^T scaled by 1024 / (n_k^2 n_l^2), which the decoder's (T^T C T) >> 10 inverts
    var temp = this._transformScratch;
    for (var k = 0; k < 8; ++k)
      for (var x = 0; x < 8; ++x) {
        var sum = 0;
        for (var y = 0; y < 8; ++y)
          sum += _TransformBasis[k * 8 + y] * residual[y * 8 + x];
        temp[k * 8 + x] = sum;
      }

    Span<int> quantised = stackalloc int[64];
    var step = CavsTables.DequantMultiplier[qp] / (double)(1 << CavsTables.DequantShift[qp]);
    var deadZone = intra ? 1.0 / 3 : 1.0 / 6;
    for (var k = 0; k < 8; ++k)
      for (var l = 0; l < 8; ++l) {
        double sum = 0;
        for (var x = 0; x < 8; ++x)
          sum += temp[k * 8 + x] * _TransformBasis[l * 8 + x];
        var coefficient = sum * 1024.0 / (_BasisNormSquared[k] * _BasisNormSquared[l]);
        var magnitude = (int)(Math.Abs(coefficient) / step + deadZone);
        magnitude = Math.Min(magnitude, 2047);
        quantised[k * 8 + l] = coefficient < 0 ? -magnitude : magnitude;
      }

    var scan = this._scanTable;
    var count = 0;
    for (var i = 0; i < 64; ++i)
      if (quantised[scan[i]] != 0)
        ++count;
    if (levels == null || count == 0)
      return count;

    // decode order: highest frequency first, run = distance to the previous (lower) position
    var index = count;
    var previous = -1;
    for (var i = 0; i < 64; ++i) {
      var level = quantised[scan[i]];
      if (level == 0)
        continue;

      --index;
      levels[index] = (short)level;
      this._runBuffer[index] = (byte)(i - previous);
      previous = i;
    }

    return count;
  }

  /// <summary>
  /// Writes the level/run pairs in the buffers as decode_residual_block reads them, or, without a
  /// writer, raises any level the tables cannot express to the smallest one they can.
  /// </summary>
  private void _CodePairs(CavsBitWriter? w, CavsVlcTable[] tables, int escapeOrder, int count) {
    var table = 0;
    for (var i = 0; i < count; ++i) {
      var r = tables[table];
      int level = this._levelBuffer[i];
      int run = this._runBuffer[i];
      var code = _FindCode(r, level, run);
      if (code >= 0) {
        w?.WriteGolomb(code, r.GolombOrder);
        table += r.Increment(code);
        continue;
      }

      var magnitude = Math.Abs(level);
      var add = run > r.MaxRun ? 1 : r.LevelAdd[run];
      if (magnitude < add) {
        // only the planning pass gets here; the pair is then taken again as the writing pass sees it
        this._levelBuffer[i] = (short)(level < 0 ? -add : add);
        --i;
        continue;
      }

      if (w != null) {
        // an odd code number means a negative level, and EscapeCode itself is odd
        w.WriteGolomb(CavsTables.EscapeCode + 2 * (run - 1) + (level < 0 ? 0 : 1), r.GolombOrder);
        w.WriteGolomb(magnitude - add, escapeOrder);
      }

      while (magnitude > tables[table].IncLimit)
        ++table;
    }

    if (w != null) {
      var r = tables[table];
      w.WriteGolomb(_FindCode(r, 0, 0), r.GolombOrder);
    }
  }

  private static int _FindCode(CavsVlcTable table, int level, int run) {
    var codes = Math.Min(table.RunLevel.Length / 3, CavsTables.EscapeCode);
    for (var code = 0; code < codes; ++code)
      if (table.Level(code) == level && (level == 0 || table.Run(code) == run))
        return code;

    return -1;
  }

  private void _WriteCodedBlocks(CavsBitWriter w, int cbp, CavsVlcTable[] lumaTables, int lumaEscapeOrder) {
    for (var block = 0; block < 6; ++block) {
      if ((cbp & (1 << block)) == 0)
        continue;

      var count = this._codedCounts[block];
      Array.Copy(this._codedLevels[block], this._levelBuffer, count);
      Array.Copy(this._codedRuns[block], this._runBuffer, count);
      if (block < 4)
        this._CodePairs(w, lumaTables, lumaEscapeOrder, count);
      else
        this._CodePairs(w, CavsTables.Chroma, 0, count);
    }
  }
}
