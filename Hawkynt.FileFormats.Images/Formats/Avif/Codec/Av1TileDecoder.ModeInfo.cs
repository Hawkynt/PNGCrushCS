using System;
using System.IO;

namespace FileFormat.Avif.Codec;

/// <summary>Block-level syntax: AV1 5.11.5 decode_block() and the mode information in it.</summary>
internal sealed partial class Av1TileDecoder {

  /// <summary>AV1 9.3 Compound_Mode_Ctx_Map.</summary>
  private static readonly byte[] _COMPOUND_MODE_CONTEXT = [
    0, 1, 1, 1, 1,
    1, 2, 3, 4, 4,
    4, 4, 5, 6, 7,
  ];

  private int _miRow;
  private int _miCol;
  private Av1BlockSize _miSize;
  private int _bw4;
  private int _bh4;
  private bool _hasChroma;
  private bool _availU;
  private bool _availL;
  private bool _availUChroma;
  private bool _availLChroma;

  /// <summary>What is kept of the current block; entered into the frame before its prediction.</summary>
  private Av1BlockInfo _block;

  // The blocks above and to the left, copied because entering a block may move the originals.
  private Av1BlockInfo _above;
  private Av1BlockInfo _left;

  private Av1PredictionMode _yMode;
  private Av1PredictionMode _uvMode;
  private bool _isInter;
  private bool _useIntraBc;
  private bool _skip;
  private bool _skipMode;
  private bool _lossless;
  private int _segmentId;
  private int _angleDeltaY;
  private int _angleDeltaUv;
  private bool _useFilterIntra;
  private Av1FilterIntraMode _filterIntraMode;
  private int _cflAlphaU;
  private int _cflAlphaV;
  private Av1TxSize _txSize;

  private int _refFrame0;
  private int _refFrame1;
  private Av1MotionMode _motionMode;
  private bool _interIntra;
  private int _interIntraMode;
  private bool _wedgeInterIntra;
  private int _wedgeIndex;
  private int _wedgeSign;
  private bool _maskType;
  private int _compGroupIdx;
  private int _compoundIdx;
  private Av1CompoundType _compoundType;

  private bool _IsCompound => this._refFrame1 > Av1Constants.IntraFrame;

  private bool _AboveIntra => !this._availU || this._above.RefFrame0 <= Av1Constants.IntraFrame;
  private bool _LeftIntra => !this._availL || this._left.RefFrame0 <= Av1Constants.IntraFrame;
  private bool _AboveSingle => !this._availU || this._above.RefFrame1 <= Av1Constants.IntraFrame;
  private bool _LeftSingle => !this._availL || this._left.RefFrame1 <= Av1Constants.IntraFrame;

  private void _DecodeBlock(int miRow, int miCol, Av1BlockSize blockSize) {
    this._miRow = miRow;
    this._miCol = miCol;
    this._miSize = blockSize;

    var bw4 = this._bw4 = Av1StructureTables.MiSizeWide[(int)blockSize];
    var bh4 = this._bh4 = Av1StructureTables.MiSizeHigh[(int)blockSize];

    this._hasChroma = this._numPlanes > 1
      && !(bh4 == 1 && this._subY != 0 && (miRow & 1) == 0)
      && !(bw4 == 1 && this._subX != 0 && (miCol & 1) == 0);

    this._availU = miRow > this._tileMiRowStart;
    this._availL = miCol > this._tileMiColStart;
    this._availUChroma = this._hasChroma
      && (this._subY != 0 && bh4 == 1 ? miRow - 2 >= this._tileMiRowStart : this._availU);
    this._availLChroma = this._hasChroma
      && (this._subX != 0 && bw4 == 1 ? miCol - 2 >= this._tileMiColStart : this._availL);

    this._above = this._availU ? this._state.BlockAt(miRow - 1, miCol) : default;
    this._left = this._availL ? this._state.BlockAt(miRow, miCol - 1) : default;

    this._block = new() {
      MiRow = (ushort)miRow, MiCol = (ushort)miCol, Size = (byte)blockSize,
      RefFrame1 = Av1Constants.NoneFrame, CompoundIdx = 1,
    };
    this._useIntraBc = false;
    this._skip = false;
    this._skipMode = false;
    this._motionMode = Av1MotionMode.Simple;
    this._interIntra = false;
    this._compoundType = Av1CompoundType.Average;
    this._refFrame0 = Av1Constants.IntraFrame;
    this._refFrame1 = Av1Constants.NoneFrame;
    this._uvMode = Av1PredictionMode.DcPred;
    this._angleDeltaY = 0;
    this._angleDeltaUv = 0;
    this._useFilterIntra = false;

    if (this._fh.IsIntraFrame)
      this._ReadIntraFrameModeInfo();
    else
      this._ReadInterFrameModeInfo();

    this._ReadPaletteTokens();
    this._ReadBlockTxSize();
    if (this._skip)
      this._ResetBlockContext();

    this._block.YMode = (byte)this._yMode;
    this._block.UvMode = (byte)this._uvMode;
    this._block.RefFrame0 = (sbyte)this._refFrame0;
    this._block.RefFrame1 = (sbyte)this._refFrame1;
    this._block.IsInter = this._isInter;
    this._block.Skip = this._skip;
    this._block.SkipMode = this._skipMode;
    this._block.SegmentId = (byte)this._segmentId;
    this._block.DeltaLf0 = (sbyte)this._deltaLf[0];
    this._block.DeltaLf1 = (sbyte)this._deltaLf[1];
    this._block.DeltaLf2 = (sbyte)this._deltaLf[2];
    this._block.DeltaLf3 = (sbyte)this._deltaLf[3];
    this._state.Add(this._block);

    if (this._isInter)
      this._PredictInterBlock();
    this._DecodeResidual();
  }

  /// <summary>AV1 5.11.5 reset_block_context(): a skipped block leaves no coefficients behind.</summary>
  private void _ResetBlockContext() {
    for (var plane = 0; plane < (this._hasChroma ? 3 : 1); ++plane) {
      var subX = this._frame.SubX[plane];
      var subY = this._frame.SubY[plane];
      var width = Math.Max(1, this._bw4 >> subX);
      var height = Math.Max(1, this._bh4 >> subY);
      this._aboveEntropyContext[plane].AsSpan(this._miCol >> subX, width).Clear();
      this._leftEntropyContext[plane].AsSpan((this._miRow & this._sbMask) >> subY, height).Clear();
    }
  }

  private void _ReadIntraFrameModeInfo() {
    if (this._fh.SegIdPreSkip)
      this._ReadIntraSegmentId();
    this._skip = this._ReadSkip();
    if (!this._fh.SegIdPreSkip)
      this._ReadIntraSegmentId();

    this._ReadCdef();
    this._ReadDeltaQIndex();
    this._ReadDeltaLoopFilter();
    this._readDeltas = false;

    this._isInter = this._useIntraBc = this._fh.AllowIntraBc && this._reader.ReadFlag(this._cdf.IntraBc, 0);
    if (this._useIntraBc) {
      this._yMode = Av1PredictionMode.DcPred;
      this._block.InterpFilter0 = (byte)Av1InterpolationFilter.Bilinear;
      this._block.InterpFilter1 = (byte)Av1InterpolationFilter.Bilinear;
      this._FindMvStack();
      this._AssignIntraBcMv();
      return;
    }

    var above = Av1StructureTables.IntraModeContext[this._availU ? this._above.YMode : 0];
    var left = Av1StructureTables.IntraModeContext[this._availL ? this._left.YMode : 0];
    this._yMode = (Av1PredictionMode)this._reader.ReadSymbol(
      this._cdf.KeyFrameYMode, (above * 5 + left) * Av1CdfContext.KeyFrameYModeStride, Av1Constants.IntraModes);
    this._ReadIntraModeDetails();
  }

  /// <summary>What follows the luma mode of an intra block in every kind of frame.</summary>
  private void _ReadIntraModeDetails() {
    this._angleDeltaY = this._ReadAngleDelta(this._yMode);
    if (this._hasChroma) {
      this._uvMode = this._ReadUvMode();
      if (this._uvMode == Av1PredictionMode.UvCflPred)
        this._ReadCflAlphas();
      this._angleDeltaUv = this._ReadAngleDelta(this._uvMode);
    }

    if (this._fh.AllowScreenContentTools
        && this._miSize >= Av1BlockSize.Block8x8
        && this._bw4 <= 16 && this._bh4 <= 16)
      this._ReadPaletteModeInfo();
    this._ReadFilterIntraModeInfo();
  }

  private void _ReadInterFrameModeInfo() {
    this._ReadInterSegmentId(true);
    this._skipMode = this._ReadSkipMode();
    this._skip = this._skipMode || this._ReadSkip();
    if (!this._fh.SegIdPreSkip)
      this._ReadInterSegmentId(false);
    this._lossless = this._fh.LosslessArray[this._segmentId];

    this._ReadCdef();
    this._ReadDeltaQIndex();
    this._ReadDeltaLoopFilter();
    this._readDeltas = false;

    this._isInter = this._ReadIsInter();
    if (this._isInter) {
      this._ReadInterBlockModeInfo();
      return;
    }

    this._yMode = (Av1PredictionMode)this._reader.ReadSymbol(
      this._cdf.YMode, Av1StructureTables.SizeGroup[(int)this._miSize] * 14, Av1Constants.IntraModes);
    this._ReadIntraModeDetails();
  }

  #region segments, skipping and deltas

  private bool _HasSegmentFeature(int feature) => this._fh.HasSegmentFeature(this._segmentId, feature);

  private void _ReadIntraSegmentId() {
    this._segmentId = 0;
    if (this._fh.SegmentationEnabled)
      this._ReadSegmentId();
    this._lossless = this._fh.LosslessArray[this._segmentId];
  }

  /// <summary>AV1 5.11.19 inter_segment_id(), called before and after the skip flag.</summary>
  private void _ReadInterSegmentId(bool beforeSkip) {
    this._segmentId = beforeSkip ? 0 : this._segmentId;
    if (!this._fh.SegmentationEnabled)
      return;

    var predicted = this._PredictSegmentId();
    if (!this._fh.SegmentationUpdateMap) {
      this._segmentId = predicted;
      return;
    }

    if (beforeSkip && !this._fh.SegIdPreSkip)
      return;

    if (!beforeSkip && this._skip) {
      this._SetSegmentPredicted(false);
      this._ReadSegmentId();
      return;
    }

    if (!this._fh.SegmentationTemporalUpdate) {
      this._ReadSegmentId();
      return;
    }

    var context = this._leftSegmentPredicted[this._miRow & this._sbMask] + this._aboveSegmentPredicted[this._miCol];
    var isPredicted = this._reader.ReadFlag(this._cdf.SegmentIdPredicted, context * 3);
    if (isPredicted)
      this._segmentId = predicted;
    else
      this._ReadSegmentId();
    this._SetSegmentPredicted(isPredicted);
  }

  private void _SetSegmentPredicted(bool value) {
    this._aboveSegmentPredicted.AsSpan(this._miCol, this._bw4).Fill(value ? (byte)1 : (byte)0);
    this._leftSegmentPredicted.AsSpan(this._miRow & this._sbMask, this._bh4).Fill(value ? (byte)1 : (byte)0);
  }

  /// <summary>AV1 5.11.21 get_segment_id(): the smallest previous segment the block covers.</summary>
  private int _PredictSegmentId() {
    if (this._state.PreviousSegmentIds is not { } previous)
      return 0;

    var width = Math.Min(this._miCols - this._miCol, this._bw4);
    var rowEnd = Math.Min(this._miRows, this._miRow + this._bh4);
    var result = Av1Constants.MaxSegments - 1;
    for (var row = this._miRow; row < rowEnd; ++row)
      foreach (var id in previous.AsSpan(row * this._miCols + this._miCol, width))
        result = Math.Min(result, id);
    return result;
  }

  /// <summary>AV1 5.11.9 read_segment_id().</summary>
  private void _ReadSegmentId() {
    var up = this._availU ? this._above.SegmentId : -1;
    var left = this._availL ? this._left.SegmentId : -1;
    var upLeft = this._availU && this._availL ? this._state.BlockAt(this._miRow - 1, this._miCol - 1).SegmentId : -1;
    var predicted = up == -1 ? Math.Max(left, 0) : left == -1 || upLeft == up ? up : left;
    if (this._skip) {
      this._segmentId = predicted;
      return;
    }

    var context = upLeft < 0 ? 0
      : upLeft == up && upLeft == left ? 2
      : upLeft == up || upLeft == left || up == left ? 1
      : 0;
    var coded = this._reader.ReadSymbol(this._cdf.SegmentId, context * 9, Av1Constants.MaxSegments);
    this._segmentId = Math.Clamp(
      _Deinterleave(coded, predicted, this._fh.LastActiveSegId + 1), 0, this._fh.LastActiveSegId);
  }

  /// <summary>AV1 5.11.9 neg_deinterleave().</summary>
  private static int _Deinterleave(int difference, int reference, int maximum) {
    if (reference == 0)
      return difference;
    if (reference >= maximum - 1)
      return maximum - difference - 1;

    var isLow = 2 * reference < maximum;
    if (difference <= 2 * (isLow ? reference : maximum - reference - 1))
      return (difference & 1) != 0 ? reference + ((difference + 1) >> 1) : reference - (difference >> 1);
    return isLow ? difference : maximum - (difference + 1);
  }

  private bool _ReadSkipMode() {
    if (!this._fh.SkipModePresent
        || this._bw4 < 2 || this._bh4 < 2
        || this._HasSegmentFeature(Av1Constants.SegmentSkip)
        || this._HasSegmentFeature(Av1Constants.SegmentRefFrame)
        || this._HasSegmentFeature(Av1Constants.SegmentGlobalMv))
      return false;

    var context = (this._above.SkipMode ? 1 : 0) + (this._left.SkipMode ? 1 : 0);
    return this._reader.ReadFlag(this._cdf.SkipMode, context * 3);
  }

  private bool _ReadSkip() {
    if (this._fh.SegIdPreSkip && this._HasSegmentFeature(Av1Constants.SegmentSkip))
      return true;

    var context = (this._above.Skip ? 1 : 0) + (this._left.Skip ? 1 : 0);
    return this._reader.ReadFlag(this._cdf.Skip, context * 3);
  }

  /// <summary>AV1 5.11.56: one index per 64x64 unit, coded at the first block there that is not skipped.</summary>
  private void _ReadCdef() {
    if (this._skip || this._fh.CodedLossless || !this._seq.EnableCdef || this._fh.AllowIntraBc)
      return;

    var indices = this._state.CdefIndices;
    var stride = this._state.CdefStride;
    var row = this._miRow >> 4;
    var col = this._miCol >> 4;
    if (indices[row * stride + col] >= 0)
      return;

    var value = (sbyte)this._reader.ReadLiteral(this._fh.CdefBits);
    for (var i = row; i <= (this._miRow + this._bh4 - 1) >> 4; ++i)
      for (var j = col; j <= (this._miCol + this._bw4 - 1) >> 4; ++j)
        if (i * stride + j < indices.Length)
          indices[i * stride + j] = value;
  }

  /// <summary>The magnitude and sign delta_q and delta_lf share.</summary>
  private int _ReadDelta(ushort[] cdf, int offset, int small) {
    var absolute = this._reader.ReadSymbol(cdf, offset, small + 1);
    if (absolute == small) {
      var extraBits = (int)this._reader.ReadLiteral(3) + 1;
      absolute = (int)this._reader.ReadLiteral(extraBits) + (1 << extraBits) + 1;
    }

    return absolute != 0 && this._reader.ReadLiteralBit() != 0 ? -absolute : absolute;
  }

  private void _ReadDeltaQIndex() {
    if (!this._readDeltas || (this._miSize == this._sbSize && this._skip))
      return;

    var delta = this._ReadDelta(this._cdf.DeltaQ, 0, _DELTA_Q_SMALL);
    if (delta != 0)
      this._currentQIndex = Math.Clamp(this._currentQIndex + (delta << this._fh.DeltaQRes), 1, 255);
  }

  private void _ReadDeltaLoopFilter() {
    if (!this._readDeltas || !this._fh.DeltaLfPresent || (this._miSize == this._sbSize && this._skip))
      return;

    var isMulti = this._fh.DeltaLfMulti;
    var count = !isMulti ? 1 : this._numPlanes > 1 ? _FRAME_LF_COUNT : _FRAME_LF_COUNT - 2;
    for (var i = 0; i < count; ++i) {
      var delta = isMulti
        ? this._ReadDelta(this._cdf.DeltaLfMulti, i * 5, _DELTA_LF_SMALL)
        : this._ReadDelta(this._cdf.DeltaLf, 0, _DELTA_LF_SMALL);
      this._deltaLf[i] = Math.Clamp(
        this._deltaLf[i] + (delta << this._fh.DeltaLfRes), -_MAX_LOOP_FILTER, _MAX_LOOP_FILTER);
    }
  }

  #endregion

  #region intra modes

  private int _ReadAngleDelta(Av1PredictionMode mode) {
    if (this._miSize < Av1BlockSize.Block8x8 || !Av1Structure.IsDirectionalMode(mode))
      return 0;

    var offset = ((int)mode - (int)Av1PredictionMode.VPred) * Av1CdfContext.AngleDeltaStride;
    return this._reader.ReadSymbol(this._cdf.AngleDelta, offset, 2 * _MAX_ANGLE_DELTA + 1) - _MAX_ANGLE_DELTA;
  }

  private Av1PredictionMode _ReadUvMode() {
    var cflAllowed = this._lossless
      ? Av1Structure.PlaneResidualSize(this._miSize, this._subX, this._subY) == Av1BlockSize.Block4x4
      : this._bw4 <= 8 && this._bh4 <= 8;
    var symbols = cflAllowed ? Av1Constants.UvIntraModes : Av1Constants.IntraModes;
    var offset = ((cflAllowed ? 1 : 0) * Av1Constants.IntraModes + (int)this._yMode) * Av1CdfContext.UvModeStride;
    return (Av1PredictionMode)this._reader.ReadSymbol(this._cdf.UvMode, offset, symbols);
  }

  private void _ReadCflAlphas() {
    var jointSign = this._reader.ReadSymbol(this._cdf.CflSign, 0, 8);
    var signU = (jointSign + 1) / 3;
    var signV = (jointSign + 1) % 3;
    this._cflAlphaU = this._ReadCflAlpha(signU, jointSign - 2);
    this._cflAlphaV = this._ReadCflAlpha(signV, signV * 3 + signU - 3);
  }

  private int _ReadCflAlpha(int sign, int context) {
    if (sign == 0)
      return 0;

    var magnitude = 1 + this._reader.ReadSymbol(this._cdf.CflAlpha, context * Av1CdfContext.CflAlphaStride, 16);
    return sign == 1 ? -magnitude : magnitude;
  }

  private void _ReadFilterIntraModeInfo() {
    if (!this._seq.EnableFilterIntra
        || this._yMode != Av1PredictionMode.DcPred
        || this._block.PaletteSizeY != 0
        || this._bw4 > 8 || this._bh4 > 8)
      return;

    this._useFilterIntra = this._reader.ReadFlag(this._cdf.FilterIntra, (int)this._miSize * 3);
    if (this._useFilterIntra)
      this._filterIntraMode = (Av1FilterIntraMode)this._reader.ReadSymbol(this._cdf.FilterIntraMode, 0, 5);
  }

  #endregion

  #region inter modes

  private bool _ReadIsInter() {
    if (this._skipMode)
      return true;
    if (this._HasSegmentFeature(Av1Constants.SegmentRefFrame))
      return this._SegmentReference() != Av1Constants.IntraFrame;
    if (this._HasSegmentFeature(Av1Constants.SegmentGlobalMv))
      return true;

    var context = this._availU && this._availL
      ? this._LeftIntra && this._AboveIntra ? 3 : this._LeftIntra || this._AboveIntra ? 1 : 0
      : this._availU || this._availL
        ? (this._availU ? this._AboveIntra : this._LeftIntra) ? 2 : 0
        : 0;
    return this._reader.ReadFlag(this._cdf.IsInter, context * 3);
  }

  private int _SegmentReference() =>
    this._fh.SegmentFeatureData[this._segmentId * Av1Constants.SegmentFeatures + Av1Constants.SegmentRefFrame];

  private void _ReadInterBlockModeInfo() {
    this._ReadRefFrames();
    var isCompound = this._IsCompound;
    this._RequireReference(this._refFrame0);
    if (isCompound)
      this._RequireReference(this._refFrame1);

    this._FindMvStack();
    this._yMode = this._ReadInterMode(isCompound);
    this._ReadRefMvIndex();
    this._AssignMv(isCompound);
    this._ReadInterIntraMode(isCompound);
    this._motionMode = this._ReadMotionMode(isCompound);
    this._ReadCompoundType(isCompound);
    this._ReadInterpolationFilters();
  }

  private void _RequireReference(int reference) {
    if (this._state.References[reference] is not { } picture)
      throw new InvalidDataException($"AV1: reference frame {reference} is missing.");
    if (!picture.IsValid)
      throw new InvalidDataException($"AV1: reference frame {reference} is too large or too small to be scaled.");
  }

  private Av1PredictionMode _ReadInterMode(bool isCompound) {
    if (this._skipMode)
      return Av1PredictionMode.NearestNearestMv;
    if (this._HasSegmentFeature(Av1Constants.SegmentSkip) || this._HasSegmentFeature(Av1Constants.SegmentGlobalMv))
      return Av1PredictionMode.GlobalMv;

    if (isCompound) {
      var context = _COMPOUND_MODE_CONTEXT[(this._refMvContext >> 1) * 5 + Math.Min(this._newMvContext, 4)];
      return Av1PredictionMode.NearestNearestMv + this._reader.ReadSymbol(this._cdf.CompoundMode, context * 9, 8);
    }

    if (!this._reader.ReadFlag(this._cdf.NewMv, this._newMvContext * 3))
      return Av1PredictionMode.NewMv;
    if (!this._reader.ReadFlag(this._cdf.ZeroMv, this._zeroMvContext * 3))
      return Av1PredictionMode.GlobalMv;
    return this._reader.ReadFlag(this._cdf.RefMv, this._refMvContext * 3)
      ? Av1PredictionMode.NearMv
      : Av1PredictionMode.NearestMv;
  }

  private void _ReadRefMvIndex() {
    this._refMvIndex = 0;
    int first;
    switch (this._yMode) {
      case Av1PredictionMode.NewMv or Av1PredictionMode.NewNewMv:
        first = 0;
        break;
      case Av1PredictionMode.NearMv or Av1PredictionMode.NearNearMv
        or Av1PredictionMode.NearNewMv or Av1PredictionMode.NewNearMv:
        first = 1;
        break;
      default:
        return;
    }

    this._refMvIndex = first;
    for (var i = first; i < first + 2 && this._numMvFound > i + 1; ++i) {
      if (!this._reader.ReadFlag(this._cdf.DrlMode, this._DrlContext(i) * 3))
        break;
      this._refMvIndex = i + 1;
    }
  }

  private void _ReadInterIntraMode(bool isCompound) {
    if (this._skipMode || isCompound || !this._seq.EnableInterIntra
        || this._miSize is < Av1BlockSize.Block8x8 or > Av1BlockSize.Block32x32)
      return;

    var context = Av1StructureTables.SizeGroup[(int)this._miSize] - 1;
    this._interIntra = this._reader.ReadFlag(this._cdf.InterIntra, context * 3);
    if (!this._interIntra)
      return;

    this._interIntraMode = this._reader.ReadSymbol(this._cdf.InterIntraMode, context * 5, 4);
    this._refFrame1 = Av1Constants.IntraFrame;
    this._wedgeInterIntra = this._reader.ReadFlag(this._cdf.WedgeInterIntra, (int)this._miSize * 3);
    if (!this._wedgeInterIntra)
      return;

    this._wedgeIndex = this._reader.ReadSymbol(this._cdf.WedgeIndex, (int)this._miSize * 17, 16);
    this._wedgeSign = 0;
  }

  private Av1MotionMode _ReadMotionMode(bool isCompound) {
    if (this._skipMode || !this._fh.IsMotionModeSwitchable || this._bw4 < 2 || this._bh4 < 2)
      return Av1MotionMode.Simple;
    if (!this._fh.ForceIntegerMv
        && this._yMode is Av1PredictionMode.GlobalMv or Av1PredictionMode.GlobalGlobalMv
        && this._fh.GmType[this._refFrame0] > Av1WarpType.Translation)
      return Av1MotionMode.Simple;
    if (isCompound || this._interIntra || !this._HasOverlappableCandidates())
      return Av1MotionMode.Simple;

    this._FindWarpSamples();
    if (this._fh.ForceIntegerMv || this._numSamples == 0 || !this._fh.AllowWarpedMotion
        || this._state.References[this._refFrame0]!.IsScaled)
      return this._reader.ReadFlag(this._cdf.UseObmc, (int)this._miSize * 3) ? Av1MotionMode.Obmc : Av1MotionMode.Simple;
    return (Av1MotionMode)this._reader.ReadSymbol(this._cdf.MotionMode, (int)this._miSize * 4, 3);
  }

  private void _ReadCompoundType(bool isCompound) {
    this._compGroupIdx = 0;
    this._compoundIdx = 1;
    this._compoundType = this._interIntra
      ? this._wedgeInterIntra ? Av1CompoundType.Wedge : Av1CompoundType.Intra
      : Av1CompoundType.Average;
    if (!this._skipMode && isCompound) {
      if (this._seq.EnableMaskedCompound && this._reader.ReadFlag(this._cdf.CompGroupIdx, this._CompGroupContext() * 3)) {
        this._compGroupIdx = 1;
        this._compoundType = Av1InterTables.WedgeBits[(int)this._miSize] == 0
          || this._reader.ReadFlag(this._cdf.CompoundType, (int)this._miSize * 3)
          ? Av1CompoundType.DifferenceWeighted
          : Av1CompoundType.Wedge;
      } else if (this._seq.EnableJntComp && !this._reader.ReadFlag(this._cdf.CompoundIdx, this._CompoundIdxContext() * 3)) {
        this._compoundIdx = 0;
        this._compoundType = Av1CompoundType.Distance;
      }

      if (this._compoundType == Av1CompoundType.Wedge) {
        this._wedgeIndex = this._reader.ReadSymbol(this._cdf.WedgeIndex, (int)this._miSize * 17, 16);
        this._wedgeSign = this._reader.ReadLiteralBit();
      } else if (this._compoundType == Av1CompoundType.DifferenceWeighted)
        this._maskType = this._reader.ReadLiteralBit() != 0;
    }

    this._block.CompGroupIdx = (byte)this._compGroupIdx;
    this._block.CompoundIdx = (byte)this._compoundIdx;
  }

  private int _CompGroupContext() {
    var context = 0;
    if (this._availU)
      context += !this._AboveSingle ? this._above.CompGroupIdx
        : this._above.RefFrame0 == Av1Constants.AltRefFrame ? 3 : 0;
    if (this._availL)
      context += !this._LeftSingle ? this._left.CompGroupIdx
        : this._left.RefFrame0 == Av1Constants.AltRefFrame ? 3 : 0;
    return Math.Min(5, context);
  }

  private int _CompoundIdxContext() {
    var forward = Math.Abs(this._seq.RelativeDistance(this._fh.OrderHints[this._refFrame0], this._fh.OrderHint));
    var backward = Math.Abs(this._seq.RelativeDistance(this._fh.OrderHints[this._refFrame1], this._fh.OrderHint));
    var context = forward == backward ? 3 : 0;
    if (this._availU)
      context += !this._AboveSingle ? this._above.CompoundIdx
        : this._above.RefFrame0 == Av1Constants.AltRefFrame ? 1 : 0;
    if (this._availL)
      context += !this._LeftSingle ? this._left.CompoundIdx
        : this._left.RefFrame0 == Av1Constants.AltRefFrame ? 1 : 0;
    return context;
  }

  private void _ReadInterpolationFilters() {
    if (this._fh.InterpolationFilter != Av1InterpolationFilter.Switchable) {
      this._block.InterpFilter0 = this._block.InterpFilter1 = (byte)this._fh.InterpolationFilter;
      return;
    }

    if (!this._NeedsInterpolationFilter())
      return;

    this._block.InterpFilter0 = this._ReadInterpolationFilter(0);
    this._block.InterpFilter1 = this._seq.EnableDualFilter ? this._ReadInterpolationFilter(1) : this._block.InterpFilter0;
  }

  private bool _NeedsInterpolationFilter() {
    if (this._skipMode || this._motionMode == Av1MotionMode.LocalWarp)
      return false;
    if (this._bw4 < 2 || this._bh4 < 2)
      return true;

    return this._yMode switch {
      Av1PredictionMode.GlobalMv => this._fh.GmType[this._refFrame0] == Av1WarpType.Translation,
      Av1PredictionMode.GlobalGlobalMv => this._fh.GmType[this._refFrame0] == Av1WarpType.Translation
        || this._fh.GmType[this._refFrame1] == Av1WarpType.Translation,
      _ => true,
    };
  }

  private byte _ReadInterpolationFilter(int direction) {
    var left = 3;
    var above = 3;
    if (this._availL && (this._left.RefFrame0 == this._refFrame0 || this._left.RefFrame1 == this._refFrame0))
      left = direction == 0 ? this._left.InterpFilter0 : this._left.InterpFilter1;
    if (this._availU && (this._above.RefFrame0 == this._refFrame0 || this._above.RefFrame1 == this._refFrame0))
      above = direction == 0 ? this._above.InterpFilter0 : this._above.InterpFilter1;

    var context = (direction * 2 + (this._IsCompound ? 1 : 0)) * 4
      + (left == above ? left : left == 3 ? above : above == 3 ? left : 3);
    return (byte)this._reader.ReadSymbol(this._cdf.InterpFilter, context * 4, 3);
  }

  #endregion

  #region reference frames

  /// <summary>AV1 5.11.25 read_ref_frames().</summary>
  private void _ReadRefFrames() {
    if (this._skipMode) {
      this._refFrame0 = this._fh.SkipModeFrame[0];
      this._refFrame1 = this._fh.SkipModeFrame[1];
      return;
    }

    this._refFrame1 = Av1Constants.NoneFrame;
    if (this._HasSegmentFeature(Av1Constants.SegmentRefFrame)) {
      this._refFrame0 = this._SegmentReference();
      return;
    }

    if (this._HasSegmentFeature(Av1Constants.SegmentSkip) || this._HasSegmentFeature(Av1Constants.SegmentGlobalMv)) {
      this._refFrame0 = Av1Constants.LastFrame;
      return;
    }

    Span<int> counts = stackalloc int[Av1Constants.NumRefFrames];
    if (this._availU)
      _Count(counts, this._above);
    if (this._availL)
      _Count(counts, this._left);

    if (!this._fh.ReferenceSelect || this._bw4 < 2 || this._bh4 < 2
        || !this._reader.ReadFlag(this._cdf.CompMode, this._CompModeContext() * 3)) {
      this._refFrame0 = this._ReadSingleReference(counts);
      return;
    }

    (this._refFrame0, this._refFrame1) = this._reader.ReadFlag(this._cdf.CompRefType, this._CompRefTypeContext() * 3)
      ? this._ReadBidirectionalReferences(counts)
      : this._ReadUnidirectionalReferences(counts);
  }

  private static void _Count(Span<int> counts, in Av1BlockInfo block) {
    if (block.RefFrame0 > Av1Constants.IntraFrame)
      ++counts[block.RefFrame0];
    if (block.RefFrame1 > Av1Constants.IntraFrame)
      ++counts[block.RefFrame1];
  }

  private bool _ReadReferenceBit(ushort[] cdf, int perContext, int index, int first, int second) {
    var context = first < second ? 0 : first == second ? 1 : 2;
    return this._reader.ReadFlag(cdf, (context * perContext + index) * 3);
  }

  private int _ReadSingleReference(ReadOnlySpan<int> n) {
    var cdf = this._cdf.SingleRef;
    if (this._ReadReferenceBit(cdf, 6, 0, n[1] + n[2] + n[3] + n[4], n[5] + n[6] + n[7])) {
      if (this._ReadReferenceBit(cdf, 6, 1, n[5] + n[6], n[7]))
        return Av1Constants.AltRefFrame;
      return this._ReadReferenceBit(cdf, 6, 5, n[5], n[6]) ? Av1Constants.AltRef2Frame : Av1Constants.BwdRefFrame;
    }

    if (this._ReadReferenceBit(cdf, 6, 2, n[1] + n[2], n[3] + n[4]))
      return this._ReadReferenceBit(cdf, 6, 4, n[3], n[4]) ? Av1Constants.GoldenFrame : Av1Constants.Last3Frame;
    return this._ReadReferenceBit(cdf, 6, 3, n[1], n[2]) ? Av1Constants.Last2Frame : Av1Constants.LastFrame;
  }

  private (int First, int Second) _ReadUnidirectionalReferences(ReadOnlySpan<int> n) {
    var cdf = this._cdf.UniCompRef;
    if (this._ReadReferenceBit(cdf, 3, 0, n[1] + n[2] + n[3] + n[4], n[5] + n[6] + n[7]))
      return (Av1Constants.BwdRefFrame, Av1Constants.AltRefFrame);
    if (!this._ReadReferenceBit(cdf, 3, 1, n[2], n[3] + n[4]))
      return (Av1Constants.LastFrame, Av1Constants.Last2Frame);
    return (Av1Constants.LastFrame,
      this._ReadReferenceBit(cdf, 3, 2, n[3], n[4]) ? Av1Constants.GoldenFrame : Av1Constants.Last3Frame);
  }

  private (int First, int Second) _ReadBidirectionalReferences(ReadOnlySpan<int> n) {
    var cdf = this._cdf.CompRef;
    int first;
    if (this._ReadReferenceBit(cdf, 3, 0, n[1] + n[2], n[3] + n[4]))
      first = this._ReadReferenceBit(cdf, 3, 2, n[3], n[4]) ? Av1Constants.GoldenFrame : Av1Constants.Last3Frame;
    else
      first = this._ReadReferenceBit(cdf, 3, 1, n[1], n[2]) ? Av1Constants.Last2Frame : Av1Constants.LastFrame;

    cdf = this._cdf.CompBwdRef;
    if (this._ReadReferenceBit(cdf, 2, 0, n[5] + n[6], n[7]))
      return (first, Av1Constants.AltRefFrame);
    return (first, this._ReadReferenceBit(cdf, 2, 1, n[5], n[6]) ? Av1Constants.AltRef2Frame : Av1Constants.BwdRefFrame);
  }

  private int _CompModeContext() {
    var aboveBackward = this._above.RefFrame0 >= Av1Constants.BwdRefFrame;
    var leftBackward = this._left.RefFrame0 >= Av1Constants.BwdRefFrame;
    if (this._availU && this._availL)
      return (this._AboveSingle, this._LeftSingle) switch {
        (true, true) => aboveBackward != leftBackward ? 1 : 0,
        (true, false) => aboveBackward || this._AboveIntra ? 3 : 2,
        (false, true) => leftBackward || this._LeftIntra ? 3 : 2,
        _ => 4,
      };
    if (this._availU)
      return !this._AboveSingle ? 3 : aboveBackward ? 1 : 0;
    if (this._availL)
      return !this._LeftSingle ? 3 : leftBackward ? 1 : 0;
    return 1;
  }

  private int _CompRefTypeContext() {
    static bool IsSameDirection(int first, int second) =>
      first >= Av1Constants.BwdRefFrame == second >= Av1Constants.BwdRefFrame;

    var aboveCompound = !this._AboveIntra && !this._AboveSingle;
    var leftCompound = !this._LeftIntra && !this._LeftSingle;
    var aboveUni = aboveCompound && IsSameDirection(this._above.RefFrame0, this._above.RefFrame1);
    var leftUni = leftCompound && IsSameDirection(this._left.RefFrame0, this._left.RefFrame1);

    if (!this._AboveIntra && !this._LeftIntra) {
      var isSame = IsSameDirection(this._above.RefFrame0, this._left.RefFrame0) ? 1 : 0;
      return (aboveCompound, leftCompound) switch {
        (false, false) => 1 + 2 * isSame,
        (false, true) => leftUni ? 3 + isSame : 1,
        (true, false) => aboveUni ? 3 + isSame : 1,
        _ when !aboveUni && !leftUni => 0,
        _ when !aboveUni || !leftUni => 2,
        _ => this._above.RefFrame0 == Av1Constants.BwdRefFrame == (this._left.RefFrame0 == Av1Constants.BwdRefFrame) ? 4 : 3,
      };
    }

    if (this._availU && this._availL)
      return aboveCompound ? aboveUni ? 3 : 1 : leftCompound ? leftUni ? 3 : 1 : 2;
    return aboveCompound ? aboveUni ? 4 : 0 : leftCompound ? leftUni ? 4 : 0 : 2;
  }

  #endregion
}
