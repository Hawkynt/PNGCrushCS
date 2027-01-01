using System;

namespace FileFormat.Avif.Codec;

/// <summary>Residual traversal and reconstruction: AV1 5.11.34 residual(), 5.11.35 transform_block()
/// and 7.12.3 reconstruct().</summary>
internal sealed partial class Av1TileDecoder {

  private const int _BLOCK_STRIDE = 32;
  private const int _MAX_VARTX_DEPTH = 2;

  private readonly int[] _coefficients = new int[64 * 64];
  private readonly int[] _cflLuma = new int[32 * 32];

  /// <summary>InterTxSizes and TxTypes of the current block, in 4x4 units from its corner.</summary>
  private readonly byte[] _interTxSizes = new byte[_BLOCK_STRIDE * _BLOCK_STRIDE];
  private readonly byte[] _txTypes = new byte[_BLOCK_STRIDE * _BLOCK_STRIDE];

  private int _maxLumaWidth;
  private int _maxLumaHeight;

  #region transform sizes

  /// <summary>AV1 5.11.16 read_block_tx_size().</summary>
  private void _ReadBlockTxSize() {
    var isSelected = this._fh.TxMode == Av1TxMode.Select && this._miSize > Av1BlockSize.Block4x4 && !this._lossless;
    if (isSelected && this._isInter && !this._skip) {
      var maximum = (Av1TxSize)Av1StructureTables.MaxTxSizeRect[(int)this._miSize];
      var width = Av1StructureTables.TxWidthUnit[(int)maximum];
      var height = Av1StructureTables.TxHeightUnit[(int)maximum];
      for (var row = 0; row < this._bh4; row += height)
        for (var col = 0; col < this._bw4; col += width)
          this._ReadVariableTxSize(row, col, maximum, 0);
      return;
    }

    if (this._lossless)
      this._txSize = Av1TxSize.Tx4x4;
    else if (isSelected && (!this._skip || !this._isInter)) {
      var category = Av1Structure.TxSizeCategory(this._miSize);
      var symbols = Av1Structure.MaxTxDepth(this._miSize) + 1;
      var depth = this._reader.ReadSymbol(
        this._cdf.TxSize, (category * 3 + this._GetTxSizeContext()) * Av1CdfContext.TxSizeStride, symbols);
      this._txSize = Av1Structure.DepthToTxSize(depth, this._miSize);
    } else
      this._txSize = (Av1TxSize)Av1StructureTables.MaxTxSizeRect[(int)this._miSize];

    var isSkippedInter = this._skip && this._isInter;
    var above = isSkippedInter ? this._bw4 * _MI_SIZE : Av1StructureTables.TxWidth[(int)this._txSize];
    var left = isSkippedInter ? this._bh4 * _MI_SIZE : Av1StructureTables.TxHeight[(int)this._txSize];
    this._aboveTxfmContext.AsSpan(this._miCol, this._bw4).Fill((byte)above);
    this._leftTxfmContext.AsSpan(this._miRow & this._sbMask, this._bh4).Fill((byte)left);
    if (this._isInter)
      for (var row = 0; row < this._bh4; ++row)
        this._interTxSizes.AsSpan(row * _BLOCK_STRIDE, this._bw4).Fill((byte)this._txSize);
  }

  private int _GetTxSizeContext() {
    var maximum = Av1StructureTables.MaxTxSizeRect[(int)this._miSize];
    var above = !this._availU ? 0
      : this._above.IsInter ? Av1StructureTables.BlockWidth[this._above.Size]
      : this._aboveTxfmContext[this._miCol];
    var left = !this._availL ? 0
      : this._left.IsInter ? Av1StructureTables.BlockHeight[this._left.Size]
      : this._leftTxfmContext[this._miRow & this._sbMask];
    return (above >= Av1StructureTables.TxWidth[maximum] ? 1 : 0) + (left >= Av1StructureTables.TxHeight[maximum] ? 1 : 0);
  }

  /// <summary>AV1 5.11.17 read_var_tx_size(); the position is relative to the block.</summary>
  private void _ReadVariableTxSize(int row, int col, Av1TxSize txSize, int depth) {
    if (this._miRow + row >= this._miRows || this._miCol + col >= this._miCols)
      return;

    var width = Av1StructureTables.TxWidthUnit[(int)txSize];
    var height = Av1StructureTables.TxHeightUnit[(int)txSize];
    if (txSize != Av1TxSize.Tx4x4 && depth < _MAX_VARTX_DEPTH
        && this._reader.ReadFlag(this._cdf.TxfmSplit, this._GetTxSplitContext(row, col, txSize) * 3)) {
      var split = (Av1TxSize)Av1StructureTables.SubTxSize[(int)txSize];
      for (var i = 0; i < height; i += Av1StructureTables.TxHeightUnit[(int)split])
        for (var j = 0; j < width; j += Av1StructureTables.TxWidthUnit[(int)split])
          this._ReadVariableTxSize(row + i, col + j, split, depth + 1);
      return;
    }

    this._txSize = txSize;
    for (var i = 0; i < height; ++i)
      this._interTxSizes.AsSpan((row + i) * _BLOCK_STRIDE + col, width).Fill((byte)txSize);
    this._aboveTxfmContext.AsSpan(this._miCol + col, width).Fill((byte)(width * _MI_SIZE));
    this._leftTxfmContext.AsSpan((this._miRow & this._sbMask) + row, height).Fill((byte)(height * _MI_SIZE));
  }

  private int _GetTxSplitContext(int row, int col, Av1TxSize txSize) {
    var aboveWidth = row == 0 && !this._availU ? 64 : this._aboveTxfmContext[this._miCol + col];
    var leftHeight = col == 0 && !this._availL ? 64 : this._leftTxfmContext[(this._miRow & this._sbMask) + row];
    var above = aboveWidth < Av1StructureTables.TxWidth[(int)txSize] ? 1 : 0;
    var left = leftHeight < Av1StructureTables.TxHeight[(int)txSize] ? 1 : 0;

    // The square size of the longer side of the block, 8x8 up to 64x64.
    var maximum = Math.Min((int)Av1TxSize.Tx64x64, (int)Math.Max(
      Av1StructureTables.MiSizeWideLog2[(int)this._miSize], Av1StructureTables.MiSizeHighLog2[(int)this._miSize]));
    return (Av1StructureTables.TxSizeSquareUp[(int)txSize] != maximum ? 3 : 0)
      + ((int)Av1TxSize.Tx64x64 - maximum) * 6 + above + left;
  }

  #endregion

  private void _DecodeResidual() {
    var widthChunks = Math.Max(1, this._bw4 >> 4);
    var heightChunks = Math.Max(1, this._bh4 >> 4);
    var chunkSize = widthChunks > 1 || heightChunks > 1 ? Av1BlockSize.Block64x64 : this._miSize;
    var planeCount = this._hasChroma ? 3 : 1;
    if (!this._skip)
      this._PrepareDequantizers();

    for (var chunkY = 0; chunkY < heightChunks; ++chunkY)
      for (var chunkX = 0; chunkX < widthChunks; ++chunkX)
        for (var plane = 0; plane < planeCount; ++plane) {
          var subX = this._frame.SubX[plane];
          var subY = this._frame.SubY[plane];
          var planeSize = Av1Structure.PlaneResidualSize(chunkSize, subX, subY);
          var num4x4W = Av1StructureTables.MiSizeWide[(int)planeSize];
          var num4x4H = Av1StructureTables.MiSizeHigh[(int)planeSize];
          if (plane == 0 && this._isInter && !this._lossless) {
            this._TransformTree(
              (this._miCol + (chunkX << 4)) * _MI_SIZE, (this._miRow + (chunkY << 4)) * _MI_SIZE,
              num4x4W * _MI_SIZE, num4x4H * _MI_SIZE);
            continue;
          }

          var txSize = this._lossless ? Av1TxSize.Tx4x4 : this._GetTxSize(plane);
          var stepX = Av1StructureTables.TxWidthUnit[(int)txSize];
          var stepY = Av1StructureTables.TxHeightUnit[(int)txSize];
          var baseX = (this._miCol >> subX) * _MI_SIZE;
          var baseY = (this._miRow >> subY) * _MI_SIZE;
          for (var y = 0; y < num4x4H; y += stepY)
            for (var x = 0; x < num4x4W; x += stepX)
              this._TransformBlock(
                plane, baseX, baseY, txSize,
                x + ((chunkX << 4) >> subX),
                y + ((chunkY << 4) >> subY));
        }
  }

  /// <summary>AV1 5.11.36 transform_tree(): walks the transform sizes an inter block was split into.</summary>
  private void _TransformTree(int startX, int startY, int width, int height) {
    if (startX >= this._miCols * _MI_SIZE || startY >= this._miRows * _MI_SIZE)
      return;

    var row = (startY >> _MI_SIZE_LOG2) - this._miRow;
    var col = (startX >> _MI_SIZE_LOG2) - this._miCol;
    var txSize = this._interTxSizes[row * _BLOCK_STRIDE + col];
    if (width <= Av1StructureTables.TxWidth[txSize] && height <= Av1StructureTables.TxHeight[txSize]) {
      this._TransformBlock(0, startX, startY, _FindTxSize(width, height), 0, 0);
      return;
    }

    var stepX = width >= height ? width / 2 : width;
    var stepY = height >= width ? height / 2 : height;
    for (var y = 0; y < height; y += stepY)
      for (var x = 0; x < width; x += stepX)
        this._TransformTree(startX + x, startY + y, stepX, stepY);
  }

  private static Av1TxSize _FindTxSize(int width, int height) {
    for (var i = 0; i < Av1Constants.TxSizesAll; ++i)
      if (Av1StructureTables.TxWidth[i] == width && Av1StructureTables.TxHeight[i] == height)
        return (Av1TxSize)i;
    throw new NotSupportedException($"AV1: no transform of {width}x{height} exists.");
  }

  /// <summary>AV1 5.11.15 get_tx_size(): chroma follows the luma choice but never exceeds 32x32.</summary>
  private Av1TxSize _GetTxSize(int plane) {
    if (plane == 0)
      return this._txSize;

    var planeSize = Av1Structure.PlaneResidualSize(this._miSize, this._frame.SubX[plane], this._frame.SubY[plane]);
    var uvTx = (Av1TxSize)Av1StructureTables.MaxTxSizeRect[(int)planeSize];
    if (Av1StructureTables.TxWidth[(int)uvTx] != 64 && Av1StructureTables.TxHeight[(int)uvTx] != 64)
      return uvTx;

    if (Av1StructureTables.TxWidth[(int)uvTx] == 16)
      return Av1TxSize.Tx16x32;
    if (Av1StructureTables.TxHeight[(int)uvTx] == 16)
      return Av1TxSize.Tx32x16;
    return Av1TxSize.Tx32x32;
  }

  private void _TransformBlock(int plane, int baseX, int baseY, Av1TxSize txSize, int x, int y) {
    var startX = baseX + _MI_SIZE * x;
    var startY = baseY + _MI_SIZE * y;
    var subX = this._frame.SubX[plane];
    var subY = this._frame.SubY[plane];
    var row = (startY << subY) >> _MI_SIZE_LOG2;
    var col = (startX << subX) >> _MI_SIZE_LOG2;
    var subBlockMiRow = row & this._sbMask;
    var subBlockMiCol = col & this._sbMask;
    var stepX = Av1StructureTables.TxWidth[(int)txSize] >> _MI_SIZE_LOG2;
    var stepY = Av1StructureTables.TxHeight[(int)txSize] >> _MI_SIZE_LOG2;
    var maxX = (this._miCols * _MI_SIZE) >> subX;
    var maxY = (this._miRows * _MI_SIZE) >> subY;

    if (startX >= maxX || startY >= maxY)
      return;

    var txWidth = Av1StructureTables.TxWidth[(int)txSize];
    var txHeight = Av1StructureTables.TxHeight[(int)txSize];
    var flags = this._blockDecoded[plane];
    if (!this._isInter) {
      if ((plane == 0 ? this._block.PaletteSizeY : this._block.PaletteSizeUv) > 0)
        this._PredictPalette(plane, startX, startY, x, y, txWidth, txHeight);
      else {
        var isCfl = plane > 0 && this._uvMode == Av1PredictionMode.UvCflPred;
        this._PredictIntra(
          plane, startX, startY, txSize, x > 0, y > 0,
          plane == 0 ? this._yMode : isCfl ? Av1PredictionMode.DcPred : this._uvMode,
          plane == 0 ? this._angleDeltaY : this._angleDeltaUv,
          plane == 0 && this._useFilterIntra);
        if (isCfl)
          this._PredictChromaFromLuma(plane, startX, startY, txWidth, txHeight);
      }

      if (plane == 0) {
        this._maxLumaWidth = startX + txWidth;
        this._maxLumaHeight = startY + txHeight;
      }
    }

    if (!this._skip) {
      var eob = this._ReadCoefficients(plane, startX, startY, txSize, out var txType);
      if (eob > 0)
        this._Reconstruct(plane, startX, startY, txSize, txType);
    }

    for (var i = 0; i < stepY; ++i)
      for (var j = 0; j < stepX; ++j) {
        var loopRow = (row >> subY) + i;
        var loopCol = (col >> subX) + j;
        if (loopRow < this._miRows && loopCol < this._miCols)
          this._state.TxSizes[plane][loopRow * this._miCols + loopCol] = (byte)txSize;
        flags[this._BlockDecodedIndex((subBlockMiRow >> subY) + i, (subBlockMiCol >> subX) + j)] = true;
      }
  }

  /// <summary>AV1 7.11.2 for one transform block, or for the intra half of an inter-intra block.
  /// <paramref name="hasLeftInBlock"/> and <paramref name="hasAboveInBlock"/> tell that the neighbouring
  /// samples belong to the same block.</summary>
  private void _PredictIntra(
    int plane, int startX, int startY, Av1TxSize txSize, bool hasLeftInBlock, bool hasAboveInBlock,
    Av1PredictionMode mode, int angleDelta, bool useFilterIntra
  ) {
    var subX = this._frame.SubX[plane];
    var subY = this._frame.SubY[plane];
    var width = Av1StructureTables.TxWidth[(int)txSize];
    var height = Av1StructureTables.TxHeight[(int)txSize];
    var haveLeft = hasLeftInBlock || (plane == 0 ? this._availL : this._availLChroma);
    var haveAbove = hasAboveInBlock || (plane == 0 ? this._availU : this._availUChroma);

    var flags = this._blockDecoded[plane];
    var row = (startY >> _MI_SIZE_LOG2) & (this._sbMask >> subY);
    var col = (startX >> _MI_SIZE_LOG2) & (this._sbMask >> subX);
    var haveAboveRight = flags[this._BlockDecodedIndex(row - 1, col + (width >> _MI_SIZE_LOG2))];
    var haveBelowLeft = flags[this._BlockDecodedIndex(row + (height >> _MI_SIZE_LOG2), col - 1)];

    // The neighbour counts end at the last decoded column and row; the predictor repeats the last
    // sample beyond them.
    var xRight = ((this._miCols * _MI_SIZE) >> subX) - startX - width;
    var yBelow = ((this._miRows * _MI_SIZE) >> subY) - startY - height;
    Av1IntraPrediction.Predict(
      this._frame.Planes[plane], this._frame.Strides[plane], startX, startY, txSize, mode, angleDelta,
      haveAbove ? Math.Min(width, xRight + width) : 0,
      haveAboveRight ? Math.Clamp(xRight, 0, width) : 0,
      haveLeft ? Math.Min(height, yBelow + height) : 0,
      haveBelowLeft ? Math.Clamp(yBelow, 0, height) : 0,
      useFilterIntra, this._filterIntraMode,
      this._seq.EnableIntraEdgeFilter, this._bitDepth,
      Av1Structure.IsDirectionalMode(mode) ? this._GetIntraEdgeFilterType(plane) : 0);
  }

  /// <summary>AV1 7.11.2.3 get_filter_type(): a directional block next to a smooth one filters its
  /// reference edge harder.</summary>
  private int _GetIntraEdgeFilterType(int plane) {
    if (plane == 0)
      return (this._availU && _IsSmoothMode((Av1PredictionMode)this._above.YMode))
        || (this._availL && _IsSmoothMode((Av1PredictionMode)this._left.YMode)) ? 1 : 0;

    // Chroma asks the block that carries the chroma of the neighbouring area.
    var isSmooth = this._availUChroma && this._IsSmoothChroma(
      this._miRow - 1 - (this._miRow & this._subY),
      this._miCol + (this._subX != 0 && (this._miCol & 1) == 0 ? 1 : 0));
    return isSmooth || (this._availLChroma && this._IsSmoothChroma(
      this._miRow + (this._subY != 0 && (this._miRow & 1) == 0 ? 1 : 0),
      this._miCol - 1 - (this._miCol & this._subX))) ? 1 : 0;
  }

  private bool _IsSmoothChroma(int miRow, int miCol) {
    ref readonly var block = ref this._state.BlockAt(miRow, miCol);
    return block.RefFrame0 <= Av1Constants.IntraFrame && _IsSmoothMode((Av1PredictionMode)block.UvMode);
  }

  private static bool _IsSmoothMode(Av1PredictionMode mode) =>
    mode is Av1PredictionMode.SmoothPred or Av1PredictionMode.SmoothVPred or Av1PredictionMode.SmoothHPred;

  /// <summary>
  /// AV1 7.11.5: adds the scaled luma AC signal to the DC prediction already in place. The luma the
  /// chroma block draws on is bounded by the last luma transform block that was inside the frame,
  /// which is what <see cref="_maxLumaWidth"/> and <see cref="_maxLumaHeight"/> record.
  /// </summary>
  private void _PredictChromaFromLuma(int plane, int startX, int startY, int width, int height) {
    var subX = this._frame.SubX[plane];
    var subY = this._frame.SubY[plane];
    var lumaX = startX << subX;
    var lumaY = startY << subY;

    Av1IntraPrediction.BuildCflAcBuffer(
      this._frame.Planes[0], this._frame.Strides[0], lumaX, lumaY, width, height, subX, subY,
      this._maxLumaWidth - lumaX, this._maxLumaHeight - lumaY, this._cflLuma);

    Av1IntraPrediction.PredictCfl(
      this._frame.Planes[plane], this._frame.Strides[plane], startX, startY, width, height,
      this._cflLuma, plane == 1 ? this._cflAlphaU : this._cflAlphaV, this._bitDepth);
  }

  private void _Reconstruct(int plane, int startX, int startY, Av1TxSize txSize, Av1TxType txType) {
    var txWidth = Av1StructureTables.TxWidth[(int)txSize];
    var txHeight = Av1StructureTables.TxHeight[(int)txSize];
    var residual = this._coefficients.AsSpan(0, txWidth * txHeight);

    if (this._lossless)
      Av1InverseTransform.InverseWalshHadamard4x4(residual);
    else
      Av1InverseTransform.Inverse(residual, txSize, txType, this._bitDepth);

    var samples = this._frame.Planes[plane];
    var stride = this._frame.Strides[plane];
    var maximum = (1 << this._bitDepth) - 1;

    // AV1 7.12.3 step 3 writes the whole transform block, including the part past the last visible
    // column or row. Those samples are never output, but the next block's intra prediction and any
    // chroma-from-luma reference read them, so clipping the write here changes the picture.
    for (var i = 0; i < txHeight; ++i) {
      var rowBase = (startY + i) * stride + startX;
      for (var j = 0; j < txWidth; ++j)
        samples[rowBase + j] = (short)Math.Clamp(samples[rowBase + j] + residual[i * txWidth + j], 0, maximum);
    }
  }
}
