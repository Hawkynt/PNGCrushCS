using System;

namespace FileFormat.Avif.Codec;

/// <summary>Prediction of motion compensated blocks, AV1 5.11.33 compute_prediction() and 7.11.3.</summary>
internal sealed partial class Av1TileDecoder {

  private const int _MAX_FRAME_DISTANCE = 31;

  private static readonly byte[] _DISTANCE_WEIGHTS = [2, 3, 2, 5, 2, 7, 1, _MAX_FRAME_DISTANCE];
  private static readonly byte[] _DISTANCE_LOOKUP = [9, 7, 11, 5, 12, 4, 13, 3];

  private static readonly Av1PredictionMode[] _INTER_INTRA_MODES = [
    Av1PredictionMode.DcPred, Av1PredictionMode.VPred, Av1PredictionMode.HPred, Av1PredictionMode.SmoothPred,
  ];

  private readonly Av1InterPrediction _interPrediction = new();
  private readonly int[] _prediction0 = new int[Av1InterPrediction.BufferSize];
  private readonly int[] _prediction1 = new int[Av1InterPrediction.BufferSize];

  /// <summary>Mask, for the luma samples of the block with a stride of its width.</summary>
  private readonly byte[] _mask = new byte[128 * 128];

  /// <summary>The global motion of each reference as shears, set up when first used.</summary>
  private readonly Av1WarpedMotion?[] _globalWarps = new Av1WarpedMotion?[Av1Constants.NumRefFrames];

  private Av1WarpedMotion _localWarp;
  private bool _isLocalWarpValid;

  private void _PredictInterBlock() {
    this._isLocalWarpValid = this._motionMode == Av1MotionMode.LocalWarp && Av1WarpedMotion.TryEstimate(
      this._warpSamples.AsSpan(0, this._numSamples * 4),
      this._miRow * 4 + this._bh4 * 2 - 1, this._miCol * 4 + this._bw4 * 2 - 1,
      this._block.Mv0, out this._localWarp);

    for (var plane = 0; plane < (this._hasChroma ? 3 : 1); ++plane) {
      var subX = this._frame.SubX[plane];
      var subY = this._frame.SubY[plane];
      var x = (this._miCol >> subX) * _MI_SIZE;
      var y = (this._miRow >> subY) * _MI_SIZE;
      var planeSize = Av1Structure.PlaneResidualSize(this._miSize, subX, subY);
      int width = Av1StructureTables.BlockWidth[(int)planeSize];
      int height = Av1StructureTables.BlockHeight[(int)planeSize];
      if (this._interIntra)
        this._PredictIntra(
          plane, x, y, (Av1TxSize)Av1StructureTables.MaxTxSizeRect[(int)planeSize], false, false,
          _INTER_INTRA_MODES[this._interIntraMode], 0, false);

      if (plane == 0 || !this._PredictSmallChroma(plane, x, y, width, height))
        this._PredictInter(plane, x, y, width, height);
    }
  }

  /// <summary>
  /// Chroma of blocks narrower or lower than eight luma samples covers the area of several blocks. When
  /// all of them are motion compensated, each part is predicted with the vector of its own block.
  /// </summary>
  private bool _PredictSmallChroma(int plane, int x, int y, int width, int height) {
    var isNarrow = this._bw4 == 1 && this._subX != 0;
    var isLow = this._bh4 == 1 && this._subY != 0;
    if (!isNarrow && !isLow)
      return false;

    var firstRow = this._miRow - (isLow ? 1 : 0);
    var firstCol = this._miCol - (isNarrow ? 1 : 0);
    for (var row = firstRow; row <= this._miRow; ++row)
      for (var col = firstCol; col <= this._miCol; ++col)
        if (this._state.BlockAt(row, col).RefFrame0 <= Av1Constants.IntraFrame)
          return false;

    var partWidth = isNarrow ? width >> 1 : width;
    var partHeight = isLow ? height >> 1 : height;
    var (round0, round1, _) = this._GetRounding(false);
    for (var row = firstRow; row <= this._miRow; ++row)
      for (var col = firstCol; col <= this._miCol; ++col) {
        var block = this._state.BlockAt(row, col);
        var partX = x + (col - firstCol) * partWidth;
        var partY = y + (row - firstRow) * partHeight;
        this._PredictFrom(plane, block.RefFrame0, block.Mv0, block.InterpFilter1, block.InterpFilter0,
          partX, partY, partWidth, partHeight, round0, round1, this._prediction0);
        this._Store(plane, partX, partY, partWidth, partHeight, this._prediction0);
      }

    return true;
  }

  /// <summary>AV1 7.11.3.2.</summary>
  private (int Round0, int Round1, int Post) _GetRounding(bool isCompound) => (this._bitDepth == 12, isCompound) switch {
    (false, false) => (3, 11, 0),
    (false, true) => (3, 7, 4),
    (true, false) => (5, 9, 0),
    (true, true) => (5, 7, 2),
  };

  private void _PredictInter(int plane, int x, int y, int width, int height) {
    var isCompound = this._IsCompound;
    var (round0, round1, post) = this._GetRounding(isCompound);
    this._PredictList(plane, this._refFrame0, this._block.Mv0, x, y, width, height, round0, round1, this._prediction0);
    if (!isCompound) {
      if (this._interIntra)
        this._BlendInterIntra(plane, x, y, width, height);
      else
        this._Store(plane, x, y, width, height, this._prediction0);
      if (this._motionMode == Av1MotionMode.Obmc)
        this._PredictOverlapped(plane, width, height);
      return;
    }

    this._PredictList(plane, this._refFrame1, this._block.Mv1, x, y, width, height, round0, round1, this._prediction1);
    switch (this._compoundType) {
      case Av1CompoundType.Average:
        this._StoreWeighted(plane, x, y, width, height, 1, 1, 1 + post);
        return;
      case Av1CompoundType.Distance:
        var (forward, backward) = this._GetDistanceWeights();
        this._StoreWeighted(plane, x, y, width, height, forward, backward, 4 + post);
        return;
      case Av1CompoundType.Wedge when plane == 0:
        Av1WedgeMasks.Get(this._miSize, this._wedgeSign, this._wedgeIndex).CopyTo(this._mask);
        break;
      case Av1CompoundType.DifferenceWeighted when plane == 0:
        this._BuildDifferenceMask(width, height, this._bitDepth - 8 + post);
        break;
    }

    this._BlendMasked(plane, x, y, width, height, 6 + post);
  }

  /// <summary>One prediction of a block, warped where the block asks for it and its size allows it.</summary>
  private void _PredictList(
    int plane, int reference, Av1MotionVector mv, int x, int y, int width, int height, int round0, int round1, int[] target
  ) {
    if (width >= 8 && height >= 8 && !this._fh.ForceIntegerMv && this._TryGetWarp(reference, out var warp)) {
      warp.Predict(this._GetReferencePlane(reference, plane), x, y, width, height,
        this._frame.SubX[plane], this._frame.SubY[plane], round0, round1, target);
      return;
    }

    this._PredictFrom(plane, reference, mv, this._block.InterpFilter1, this._block.InterpFilter0,
      x, y, width, height, round0, round1, target);
  }

  private bool _TryGetWarp(int reference, out Av1WarpedMotion warp) {
    warp = this._localWarp;
    if (this._motionMode == Av1MotionMode.LocalWarp && this._isLocalWarpValid)
      return true;
    if (this._yMode is not (Av1PredictionMode.GlobalMv or Av1PredictionMode.GlobalGlobalMv)
        || this._fh.GmType[reference] <= Av1WarpType.Translation
        || this._state.References[reference]!.IsScaled)
      return false;

    warp = this._globalWarps[reference] ??= new(this._fh.GmParams.AsSpan(reference * 6, 6));
    return warp.IsValid;
  }

  private Av1ReferencePlane _GetReferencePlane(int reference, int plane) {
    if (reference != Av1Constants.IntraFrame) {
      var picture = this._state.References[reference]!.Picture;
      return new(picture.Planes[plane], picture.Strides[plane], picture.Widths[plane] - 1, picture.Heights[plane] - 1);
    }

    // Intra block copy may read all that is decoded, also behind the visible edge.
    return new(this._frame.Planes[plane], this._frame.Strides[plane],
      ((this._miCols * _MI_SIZE + this._frame.SubX[plane]) >> this._frame.SubX[plane]) - 1,
      ((this._miRows * _MI_SIZE + this._frame.SubY[plane]) >> this._frame.SubY[plane]) - 1);
  }

  /// <summary>AV1 7.11.3.3 and 7.11.3.4: finds the place a vector points to and filters it.</summary>
  private void _PredictFrom(
    int plane, int reference, Av1MotionVector mv, int filterX, int filterY,
    int x, int y, int width, int height, int round0, int round1, int[] target
  ) {
    const int SCALE_BITS = 14;
    var x16 = (x << 4) + ((2 * mv.Col) >> this._frame.SubX[plane]);
    var y16 = (y << 4) + ((2 * mv.Row) >> this._frame.SubY[plane]);
    var source = this._GetReferencePlane(reference, plane);
    if (reference == Av1Constants.IntraFrame || this._state.References[reference] is not { IsScaled: true } scaled) {
      this._interPrediction.Predict(source, x16, y16, width, height, filterX, filterY, round0, round1, target);
      return;
    }

    var startX = Av1WarpedMotion.RoundSigned((x16 + 8L) * scaled.XScale - (8L << SCALE_BITS), 8) + 32;
    var startY = Av1WarpedMotion.RoundSigned((y16 + 8L) * scaled.YScale - (8L << SCALE_BITS), 8) + 32;
    this._interPrediction.PredictScaled(source, (int)startX, (int)startY,
      (scaled.XScale + 8) >> 4, (scaled.YScale + 8) >> 4,
      width, height, filterX, filterY, round0, round1, target);
  }

  #region combining

  private Span<short> _GetTargetRow(int plane, int x, int y, int width) =>
    this._frame.Planes[plane].AsSpan(y * this._frame.Strides[plane] + x, width);

  private void _Store(int plane, int x, int y, int width, int height, int[] prediction) {
    var maximum = (1 << this._bitDepth) - 1;
    for (var i = 0; i < height; ++i) {
      var target = this._GetTargetRow(plane, x, y + i, width);
      var source = prediction.AsSpan(i * Av1InterPrediction.Stride, width);
      for (var j = 0; j < target.Length; ++j)
        target[j] = (short)Math.Clamp(source[j], 0, maximum);
    }
  }

  private void _StoreWeighted(int plane, int x, int y, int width, int height, int weight0, int weight1, int shift) {
    var maximum = (1 << this._bitDepth) - 1;
    var rounding = 1 << (shift - 1);
    for (var i = 0; i < height; ++i) {
      var target = this._GetTargetRow(plane, x, y + i, width);
      var first = this._prediction0.AsSpan(i * Av1InterPrediction.Stride, width);
      var second = this._prediction1.AsSpan(i * Av1InterPrediction.Stride, width);
      for (var j = 0; j < target.Length; ++j)
        target[j] = (short)Math.Clamp((first[j] * weight0 + second[j] * weight1 + rounding) >> shift, 0, maximum);
    }
  }

  /// <summary>AV1 7.11.3.15.</summary>
  private (int Forward, int Backward) _GetDistanceWeights() {
    var d1 = this._DistanceTo(this._refFrame0);
    var d0 = this._DistanceTo(this._refFrame1);
    var order = d0 <= d1 ? 1 : 0;
    var i = 0;
    if (d0 == 0 || d1 == 0)
      i = 3;
    else
      for (; i < 3; ++i) {
        var c0 = _DISTANCE_WEIGHTS[i * 2 + order];
        var c1 = _DISTANCE_WEIGHTS[i * 2 + 1 - order];
        if (order != 0 ? d0 * c0 > d1 * c1 : d0 * c0 < d1 * c1)
          break;
      }

    return (_DISTANCE_LOOKUP[i * 2 + order], _DISTANCE_LOOKUP[i * 2 + 1 - order]);
  }

  private int _DistanceTo(int reference) => Math.Min(_MAX_FRAME_DISTANCE,
    Math.Abs(this._seq.RelativeDistance(this._fh.OrderHints[reference], this._fh.OrderHint)));

  /// <summary>AV1 7.11.3.12: more weight for the first prediction where the two differ.</summary>
  private void _BuildDifferenceMask(int width, int height, int shift) {
    var rounding = shift > 0 ? 1 << (shift - 1) : 0;
    for (var i = 0; i < height; ++i) {
      var first = this._prediction0.AsSpan(i * Av1InterPrediction.Stride, width);
      var second = this._prediction1.AsSpan(i * Av1InterPrediction.Stride, width);
      var target = this._mask.AsSpan(i * width, width);
      for (var j = 0; j < target.Length; ++j) {
        var weight = Math.Min(64, 38 + ((Math.Abs(first[j] - second[j]) + rounding) >> shift) / 16);
        target[j] = (byte)(this._maskType ? 64 - weight : weight);
      }
    }
  }

  /// <summary>The luma mask at a sample of a plane, averaged where the plane is subsampled.</summary>
  private int _GetMask(int plane, int x, int y) {
    var width = this._bw4 * _MI_SIZE;
    var mask = this._mask;
    if (this._frame.SubX[plane] == 0)
      return mask[y * width + x];
    if (this._frame.SubY[plane] == 0)
      return (mask[y * width + 2 * x] + mask[y * width + 2 * x + 1] + 1) >> 1;

    var index = 2 * y * width + 2 * x;
    return (mask[index] + mask[index + 1] + mask[index + width] + mask[index + width + 1] + 2) >> 2;
  }

  /// <summary>AV1 7.11.3.14 for two inter predictions.</summary>
  private void _BlendMasked(int plane, int x, int y, int width, int height, int shift) {
    var maximum = (1 << this._bitDepth) - 1;
    var rounding = 1 << (shift - 1);
    for (var i = 0; i < height; ++i) {
      var target = this._GetTargetRow(plane, x, y + i, width);
      var first = this._prediction0.AsSpan(i * Av1InterPrediction.Stride, width);
      var second = this._prediction1.AsSpan(i * Av1InterPrediction.Stride, width);
      for (var j = 0; j < target.Length; ++j) {
        var weight = this._GetMask(plane, j, i);
        target[j] = (short)Math.Clamp((weight * first[j] + (64 - weight) * second[j] + rounding) >> shift, 0, maximum);
      }
    }
  }

  /// <summary>AV1 7.11.3.13 and 7.11.3.14: mixes the inter prediction into the intra prediction that is
  /// in the frame already.</summary>
  private void _BlendInterIntra(int plane, int x, int y, int width, int height) {
    if (this._wedgeInterIntra && plane == 0)
      Av1WedgeMasks.Get(this._miSize, this._wedgeSign, this._wedgeIndex).CopyTo(this._mask);

    var maximum = (1 << this._bitDepth) - 1;
    var scale = 128 / Math.Max(width, height);
    var weights = Av1InterTables.InterIntraWeights;
    for (var i = 0; i < height; ++i) {
      var target = this._GetTargetRow(plane, x, y + i, width);
      var inter = this._prediction0.AsSpan(i * Av1InterPrediction.Stride, width);
      for (var j = 0; j < target.Length; ++j) {
        var weight = this._wedgeInterIntra ? this._GetMask(plane, j, i) : this._interIntraMode switch {
          1 => weights[i * scale],
          2 => weights[j * scale],
          3 => weights[Math.Min(i, j) * scale],
          _ => 32,
        };
        target[j] = (short)((weight * target[j] + (64 - weight) * Math.Clamp(inter[j], 0, maximum) + 32) >> 6);
      }
    }
  }

  #endregion

  #region overlapped motion compensation

  /// <summary>AV1 7.11.3.9: fades in what the vectors of the blocks above and to the left predict.</summary>
  private void _PredictOverlapped(int plane, int width, int height) {
    var subX = this._frame.SubX[plane];
    var subY = this._frame.SubY[plane];
    if (this._availU && Av1Structure.PlaneResidualSize(this._miSize, subX, subY) >= Av1BlockSize.Block8x8) {
      var limit = Math.Min(4, (int)Av1StructureTables.MiSizeWideLog2[(int)this._miSize]);
      var end = Math.Min(this._miCols, this._miCol + this._bw4);
      for (int col = this._miCol, count = 0, step; count < limit && col < end; col += step) {
        var candidate = this._state.BlockAt(this._miRow - 1, col | 1);
        step = Math.Clamp((int)Av1StructureTables.MiSizeWide[candidate.Size], 2, 16);
        if (candidate.RefFrame0 <= Av1Constants.IntraFrame)
          continue;

        ++count;
        this._Overlap(plane, candidate, (col * _MI_SIZE) >> subX, (this._miRow * _MI_SIZE) >> subY,
          Math.Min(width, (step * _MI_SIZE) >> subX), Math.Min(height >> 1, 32 >> subY), true);
      }
    }

    if (!this._availL)
      return;

    var rowLimit = Math.Min(4, (int)Av1StructureTables.MiSizeHighLog2[(int)this._miSize]);
    var rowEnd = Math.Min(this._miRows, this._miRow + this._bh4);
    for (int row = this._miRow, count = 0, step; count < rowLimit && row < rowEnd; row += step) {
      var candidate = this._state.BlockAt(row | 1, this._miCol - 1);
      step = Math.Clamp((int)Av1StructureTables.MiSizeHigh[candidate.Size], 2, 16);
      if (candidate.RefFrame0 <= Av1Constants.IntraFrame)
        continue;

      ++count;
      this._Overlap(plane, candidate, (this._miCol * _MI_SIZE) >> subX, (row * _MI_SIZE) >> subY,
        Math.Min(width >> 1, 32 >> subX), Math.Min(height, (step * _MI_SIZE) >> subY), false);
    }
  }

  private void _Overlap(
    int plane, in Av1BlockInfo candidate, int x, int y, int width, int height, bool isAbove
  ) {
    var (round0, round1, _) = this._GetRounding(false);
    this._PredictFrom(plane, candidate.RefFrame0, candidate.Mv0, candidate.InterpFilter1, candidate.InterpFilter0,
      x, y, width, height, round0, round1, this._prediction1);

    var mask = (isAbove ? height : width) switch {
      2 => Av1InterTables.ObmcMask2,
      4 => Av1InterTables.ObmcMask4,
      8 => Av1InterTables.ObmcMask8,
      16 => Av1InterTables.ObmcMask16,
      _ => Av1InterTables.ObmcMask32,
    };
    var maximum = (1 << this._bitDepth) - 1;
    for (var i = 0; i < height; ++i) {
      var target = this._GetTargetRow(plane, x, y + i, width);
      var source = this._prediction1.AsSpan(i * Av1InterPrediction.Stride, width);
      for (var j = 0; j < target.Length; ++j) {
        int weight = mask[isAbove ? i : j];
        target[j] = (short)((weight * target[j] + (64 - weight) * Math.Clamp(source[j], 0, maximum) + 32) >> 6);
      }
    }
  }

  #endregion
}
