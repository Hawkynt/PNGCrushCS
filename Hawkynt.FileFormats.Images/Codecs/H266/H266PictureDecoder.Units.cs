using System;
using System.IO;
using Ctx = FileFormat.Codecs.H266.H266Contexts;

namespace FileFormat.Codecs.H266;

internal sealed partial class H266PictureDecoder {

  // What the parsed coefficients say about the syntax elements after them.
  private bool _isSecondaryDcOnly, _isSecondaryPossible, _isMultipleDcOnly, _isMultiplePossible;
  private bool _inferLumaCoded, _wasLumaCoded;
  private int _subblockTransformQuarters;

  /// <summary>Reads and reconstructs a coding unit (clause 7.3.11.5).</summary>
  private void _ReadCodingUnit(in TreeNode node) {
    var cu = this._cu;
    var cabac = this._cabac;
    var sps = this._sps;
    cu.Reset(node.X, node.Y, node.Width, node.Height, node.Tree);
    this._coefficientCount = 0;
    this._wasLumaCoded = false;
    var tree = cu.HasLuma ? 0 : 1;
    this._FillBlocks(this._cbWidth[tree], (byte)cu.Width);
    this._FillBlocks(this._cbHeight[tree], (byte)cu.Height);
    this._FillBlocks(this._quadDepth[tree], (byte)node.QuadDepth);
    this._FindAvailability(cu.X, cu.Y, cu.Width, cu.Height);
    var modeType = this._slice.IsIntra && (cu.Width > 64 || cu.Height > 64) ? H266ModeType.Intra : node.ModeType;
    this._ReadMode(modeType);
    if (cu.Mode == H266CodingMode.Intra && sps.HasAct && cu.Tree == H266Tree.Single)
      cu.IsColourTransformed = cabac.Flag(Ctx.CuActEnabledFlag);

    var isIntra = cu.Mode is H266CodingMode.Intra or H266CodingMode.Palette;
    if (isIntra)
      this._ReadIntra();
    else if (cu.HasLuma)
      this._ReadInter();

    cu.IsCoded = isIntra || cu.IsMerged ? !cu.IsSkipped && cu.Mode != H266CodingMode.Palette : cabac.Flag(Ctx.CuCodedFlag);
    if (cu.IsCoded) {
      this._ReadSubblockTransform();
      if (sps.HasAct && !isIntra && cu.Tree == H266Tree.Single)
        cu.IsColourTransformed = cabac.Flag(Ctx.CuActEnabledFlag);

      this._isSecondaryDcOnly = this._isSecondaryPossible = this._isMultipleDcOnly = this._isMultiplePossible = true;
      this._ReadTransformTree(cu.X, cu.Y, cu.Width, cu.Height);
      cu.SecondaryTransform = this._ReadSecondaryTransform();
      cu.MultipleTransform = this._ReadMultipleTransform();
      if (this._chromaCount > 1)
        this._FindChromaQp();
    } else if (cu.Mode != H266CodingMode.Palette) {
      if (cu.HasLuma)
        this._ReadLumaQp(cu.X, cu.Y, false);

      if (this._chromaCount > 1 && cu.Tree != H266Tree.Luma)
        this._FindChromaQp();

      this._SkipTransformTree(cu.X, cu.Y, cu.Width, cu.Height);
    }

    this._StoreBlock();
    this._FindEdges();
    this._Reconstruct();
  }

  private void _StoreBlock() {
    var cu = this._cu;
    if (cu.HasLuma) {
      var flags = (H266BlockFlags)(cu.Info.Model << H266BlockFlagsExtensions.ModelShift);
      if (cu.IsSubblockMerged || cu.IsAffine)
        flags |= H266BlockFlags.Subblock;
      if (cu.IsSkipped)
        flags |= H266BlockFlags.Skip;
      if (cu.IsCombined)
        flags |= H266BlockFlags.Combined;
      if (cu.IsBdpcm[0])
        flags |= H266BlockFlags.LumaBdpcm;
      if (cu.IsBdpcm[1])
        flags |= H266BlockFlags.ChromaBdpcm;

      this._FillBlocks(this._cuFlags, flags);
      this._FillBlocks(this._lumaQp, (sbyte)cu.Qp[0]);
    } else if (cu.IsBdpcm[1]) {
      var at = this._CellOf(cu.X, cu.Y);
      for (var y = 0; y < cu.Height >> this._minCbLog2; ++y, at += this._cbStride)
      for (var x = 0; x < cu.Width >> this._minCbLog2; ++x)
        this._cuFlags[at + x] |= H266BlockFlags.ChromaBdpcm;
    }

    for (var i = 0; i < cu.UnitCount; ++i) {
      var unit = cu.Units[i];
      for (var j = 0; j < unit.BlockCount; ++j) {
        var block = unit.Blocks[j];
        if (block.Component > 0)
          this._FillCells(this._chromaQp[block.Component], block, (sbyte)cu.Qp[_IsJoint(unit) ? 3 : block.Component]);
      }
    }
  }

  private static bool _IsJoint(H266TransformUnit unit) => unit.IsJoint && unit.IsCoded[1] && unit.IsCoded[2];

  /// <summary>Fills the 4x4 cells a transform block touches.</summary>
  private void _FillCells<T>(T[] table, H266TransformBlock block, T value) {
    var width = Math.Max(1, block.Width << this._ShiftX(block.Component) >> 2);
    var height = ((block.Height << this._ShiftY(block.Component)) + 3) >> 2;
    var at = (block.Y >> 2) * this._motionStride + (block.X >> 2);
    for (; height > 0; --height, at += this._motionStride)
      table.AsSpan(at, width).Fill(value);
  }

  // ---- Prediction mode ----

  private void _ReadMode(H266ModeType modeType) {
    var cu = this._cu;
    var cabac = this._cabac;
    var sps = this._sps;
    var isChroma = !cu.HasLuma;
    var tree = isChroma ? 1 : 0;
    var isSmallest = cu is { Width: 4, Height: 4 };
    var isLarge = cu.Width == 128 || cu.Height == 128;
    var isIntraSlice = this._slice.IsIntra;
    if (!isIntraSlice || sps.HasIbc) {
      if (!isChroma && ((!isSmallest && modeType != H266ModeType.Intra) || (sps.HasIbc && !isLarge))) {
        var context = 0;
        if ((this._Left(this._cuFlags, cu.X, cu.Y, H266BlockFlags.None) & H266BlockFlags.Skip) != 0)
          ++context;
        if ((this._Above(this._cuFlags, cu.X, cu.Y, H266BlockFlags.None) & H266BlockFlags.Skip) != 0)
          ++context;

        cu.IsSkipped = cabac.Flag(Ctx.CuSkipFlag + context);
      }

      var isOnlyIntra = isSmallest || modeType == H266ModeType.Intra;
      var isIntra = isOnlyIntra || isIntraSlice
        || (modeType != H266ModeType.Inter && !cu.IsSkipped && cabac.Flag(Ctx.PredModeFlag + this._IntraNeighbours(tree, cu.X, cu.Y)));
      cu.Mode = isIntra ? H266CodingMode.Intra : H266CodingMode.Inter;
      var canCopy = !isLarge && modeType != H266ModeType.Inter && !isChroma && sps.HasIbc;
      if (canCopy) {
        var isAsked = isIntraSlice ? !cu.IsSkipped : !isIntra || (isOnlyIntra && !cu.IsSkipped);
        bool isCopied;
        if (isAsked) {
          var context = 0;
          if (this._Left(this._modes[tree], cu.X, cu.Y, H266CodingMode.Inter) == H266CodingMode.BlockCopy)
            ++context;
          if (this._Above(this._modes[tree], cu.X, cu.Y, H266CodingMode.Inter) == H266CodingMode.BlockCopy)
            ++context;

          isCopied = cabac.Flag(Ctx.PredModeIbcFlag + context);
        } else
          isCopied = cu.IsSkipped;

        if (isCopied)
          cu.Mode = H266CodingMode.BlockCopy;
      }
    }

    if (cu.Mode == H266CodingMode.Intra && sps.HasPalette && !isLarge && !cu.IsSkipped && modeType != H266ModeType.Inter
        && cu.Width * cu.Height > (isChroma ? 16 << this._shiftX << this._shiftY : 16)
        && (modeType != H266ModeType.Intra || !isChroma)
        && cabac.Flag(Ctx.PredModePltFlag))
      cu.Mode = H266CodingMode.Palette;

    this._FillBlocks(this._modes[tree], cu.Mode);
    if (cu.Tree == H266Tree.Single)
      this._FillBlocks(this._modes[1], cu.Mode);
  }

  // ---- Quantisers (clause 8.7.1) ----

  private int _PredictLumaQp() {
    var cu = this._cu;
    var cell = this._CellOf(cu.X, cu.Y);
    var x = this._groupX;
    var y = this._groupY;
    var column = cu.X >> this._ctbLog2;
    var row = cu.Y >> this._ctbLog2;
    if (this._hasAbove && ((x | y) & this._ctbMask) == 0 && this._pps.ColumnStarts[this._pps.ColumnOf[column]] == column)
      return this._lumaQp[cell - this._cbStride];

    var previous = this._isFirstQuantizationGroup ? this._slice.Qp : this._qp;
    var above = this._hasAbove && x >> this._ctbLog2 == column && (y - 1) >> this._ctbLog2 == row
      ? this._lumaQp[cell - this._cbStride]
      : previous;
    var left = this._hasLeft && (x - 1) >> this._ctbLog2 == column && y >> this._ctbLog2 == row
      ? this._lumaQp[cell - 1]
      : previous;
    return (left + above + 1) >> 1;
  }

  private void _ReadLumaQp(int x, int y, bool hasDelta) {
    if (!this._pps.HasCuQpDelta)
      this._qp = this._slice.Qp;
    else if (this._isFirstQuantizationGroup || (this._groupX == x && this._groupY == y)) {
      this._qp = this._PredictLumaQp();
      this._isFirstQuantizationGroup = false;
    }

    if (hasDelta) {
      var delta = this._ReadQpDelta();
      var offset = this._sps.QpBdOffset;
      if (delta > 31 + offset / 2 || delta < -(32 + offset / 2))
        throw new InvalidDataException(_BROKEN);

      this._hasQpDelta = true;
      this._qp = (this._qp + delta + 64 + 2 * offset) % (64 + offset) - offset;
    }

    this._cu.Qp[0] = this._qp;
  }

  private int _ReadQpDelta() {
    var cabac = this._cabac;
    if (!cabac.Flag(Ctx.CuQpDeltaAbs))
      return 0;

    var value = 1;
    while (value < 5 && cabac.Flag(Ctx.CuQpDeltaAbs + 1))
      ++value;

    if (value == 5)
      value += cabac.ExpGolomb(0, 126);

    return cabac.Bypass() != 0 ? -value : value;
  }

  private void _ReadChromaQpOffset(bool isPresent) {
    if (!isPresent || !this._slice.HasCuChromaQpOffset || this._hasChromaQpOffset)
      return;

    var cabac = this._cabac;
    this._hasChromaQpOffset = true;
    if (!cabac.Flag(Ctx.CuChromaQpOffsetFlag)) {
      Array.Clear(this._chromaQpOffsets);
      return;
    }

    var index = 0;
    while (index < this._pps.ChromaQpOffsetList.Length - 1 && cabac.Flag(Ctx.CuChromaQpOffsetIdx))
      ++index;

    this._pps.ChromaQpOffsetList[index].CopyTo(this._chromaQpOffsets, 0);
  }

  private void _FindChromaQp() {
    var cu = this._cu;
    var offset = this._sps.QpBdOffset;
    var luma = cu.HasLuma ? this._qp : this._lumaQp[this._CellOf(cu.X + (cu.Width >> 1), cu.Y + (cu.Height >> 1))];
    var index = H266Math.Clip(luma + offset, 0, 63 + offset);
    for (var i = 0; i < (this._sps.HasJointCbCr ? 3 : 2); ++i)
      cu.Qp[i + 1] = offset + H266Math.Clip(
        this._sps.ChromaQpTables[i][index] + this._pps.ChromaQpOffsets[i] + this._slice.ChromaQpOffsets[i] + this._chromaQpOffsets[i],
        -offset, 63);
  }

  // ---- Intra prediction modes ----

  private void _ReadIntra() {
    var cu = this._cu;
    if (cu.Mode == H266CodingMode.Palette) {
      this._ReadPalette();
      if (cu.HasLuma)
        this._FillMotion(new H266Motion { Prediction = H266Prediction.Palette });

      return;
    }

    if (cu.HasLuma) {
      this._ReadLumaMode();
      this._FillMotion(default);
    }

    if (cu.Tree != H266Tree.Luma && this._chromaCount > 1)
      this._ReadChromaMode();
  }

  private void _ReadLumaMode() {
    var cu = this._cu;
    var cabac = this._cabac;
    var sps = this._sps;
    var matrix = (byte)0;
    if (sps.HasBdpcm && Math.Max(cu.Width, cu.Height) <= 1 << sps.MaxTsLog2)
      cu.IsBdpcm[0] = cabac.Flag(Ctx.IntraBdpcmLumaFlag);

    if (cu.IsBdpcm[0])
      cu.LumaMode = cabac.Flag(Ctx.IntraBdpcmLumaDirFlag) ? H266IntraMode.Vertical : H266IntraMode.Horizontal;
    else {
      if (sps.HasMip) {
        var context = 3;
        if (cu.Width <= 2 * cu.Height && cu.Height <= 2 * cu.Width)
          context = (this._Left(this._matrixModes, cu.X, cu.Y, (byte)0) & 1) + (this._Above(this._matrixModes, cu.X, cu.Y, (byte)0) & 1);

        cu.IsMatrix = cabac.Flag(Ctx.IntraMipFlag + context);
      }

      if (cu.IsMatrix) {
        var isTransposed = cabac.Bypass();
        cu.LumaMode = cabac.TruncatedBinary(_MatrixSize(cu.Width, cu.Height) switch { 0 => 15, 1 => 7, _ => 5 });
        matrix = (byte)(cu.LumaMode << 2 | isTransposed << 1 | 1);
      } else {
        if (sps.HasMrl && (cu.Y & this._ctbMask) != 0)
          cu.ReferenceLine = !cabac.Flag(Ctx.IntraLumaRefIdx) ? 0 : !cabac.Flag(Ctx.IntraLumaRefIdx + 1) ? 1 : 2;

        var isSplit = sps.HasIsp && cu.ReferenceLine == 0 && Math.Max(cu.Width, cu.Height) <= 1 << sps.MaxTbLog2
          && cu.Width * cu.Height > 16 && !cu.IsColourTransformed && cabac.Flag(Ctx.IntraSubpartitionsModeFlag);
        if (((cu.X | cu.Y) & 63) == 0)
          this._isSubpartitioned[(cu.Y >> 6) * this._stride64 + (cu.X >> 6)] = isSplit;

        if (isSplit) {
          cu.SubpartitionSplit = cabac.Flag(Ctx.IntraSubpartitionsSplitFlag) ? 2 : 1;
          cu.SubpartitionCount = cu.Width * cu.Height == 32 ? 2 : 4;
        }

        cu.LumaMode = this._ReadDirection(isSplit);
      }
    }

    this._FillBlocks(this._matrixModes, matrix);
    this._FillBlocks(this._lumaModes, (byte)cu.LumaMode);
  }

  /// <summary>The luma mode out of the most probable ones or the rest (clause 8.4.2).</summary>
  private int _ReadDirection(bool isSubpartitioned) {
    var cu = this._cu;
    var cabac = this._cabac;
    var isProbable = cu.ReferenceLine != 0 || cabac.Flag(Ctx.IntraLumaMpmFlag);
    if (isProbable && cu.ReferenceLine == 0 && !cabac.Flag(Ctx.IntraLumaNotPlanarFlag + (isSubpartitioned ? 0 : 1)))
      return H266IntraMode.Planar;

    var index = isProbable ? cabac.Unary(0, 4) : cabac.TruncatedBinary(60);
    var left = _DirectionAt(cu.X - 1, cu.Y + cu.Height - 1, this._hasLeft);
    var above = _DirectionAt(cu.X + cu.Width - 1, cu.Y - 1, (cu.Y & this._ctbMask) != 0);
    var smaller = Math.Min(left, above);
    var larger = Math.Max(left, above);
    Span<int> modes = stackalloc int[5];
    modes[0] = larger;
    if (larger <= H266IntraMode.Dc) {
      modes[0] = H266IntraMode.Dc;
      modes[1] = H266IntraMode.Vertical;
      modes[2] = H266IntraMode.Horizontal;
      modes[3] = H266IntraMode.Vertical - 4;
      modes[4] = H266IntraMode.Vertical + 4;
    } else if (left == above || smaller <= H266IntraMode.Dc) {
      modes[1] = _Near(larger, 61);
      modes[2] = _Near(larger, -1);
      modes[3] = _Near(larger, 60);
      modes[4] = _Near(larger, 0);
    } else {
      modes[0] = left;
      modes[1] = above;
      (modes[2], modes[3], modes[4]) = (larger - smaller) switch {
        1 => (_Near(smaller, 61), _Near(larger, -1), _Near(smaller, 60)),
        >= 62 => (_Near(smaller, -1), _Near(larger, 61), _Near(smaller, 0)),
        2 => (_Near(smaller, -1), _Near(smaller, 61), _Near(larger, -1)),
        _ => (_Near(smaller, 61), _Near(smaller, -1), _Near(larger, 61)),
      };
    }

    if (isProbable)
      return modes[index];

    modes.Sort();
    ++index;
    foreach (var mode in modes)
      if (index >= mode)
        ++index;

    return index;

    static int _Near(int mode, int step) => 2 + (mode + step) % 64;

    int _DirectionAt(int x, int y, bool isAvailable) {
      if (!isAvailable)
        return H266IntraMode.Planar;

      var cell = this._CellOf(x, y);
      return this._modes[0][cell] == H266CodingMode.Intra && this._matrixModes[cell] == 0 ? this._lumaModes[cell] : H266IntraMode.Planar;
    }
  }

  private void _ReadChromaMode() {
    var cu = this._cu;
    var cabac = this._cabac;
    var sps = this._sps;
    var choice = 0;
    var crossComponent = -1;
    if (!cu.IsColourTransformed) {
      if (sps.HasBdpcm && Math.Max(cu.Width >> this._shiftX, cu.Height >> this._shiftY) <= 1 << sps.MaxTsLog2)
        cu.IsBdpcm[1] = cu.IsBdpcm[2] = cabac.Flag(Ctx.IntraBdpcmChromaFlag);

      if (cu.IsBdpcm[1]) {
        cu.ChromaMode = cabac.Flag(Ctx.IntraBdpcmChromaDirFlag) ? H266IntraMode.Vertical : H266IntraMode.Horizontal;
        return;
      }

      if (this._CanPredictFromLuma() && cabac.Flag(Ctx.CclmModeFlag))
        crossComponent = cabac.Flag(Ctx.CclmModeIdx) ? 1 + cabac.Bypass() : 0;
      else
        choice = cabac.Flag(Ctx.IntraChromaPredMode) ? cabac.Bypass(2) : 4;
    }

    cu.ChromaMode = this._FindChromaMode(crossComponent, choice);
  }

  /// <summary>Whether a chroma block may be predicted from luma: the luma of its 64x64 region must be there (clause 7.4.12.5).</summary>
  private bool _CanPredictFromLuma() {
    var sps = this._sps;
    if (!sps.HasCclm)
      return false;

    if (!this._HasDualTree || this._ctbLog2 < 6)
      return true;

    var x = this._cu.X & ~63;
    var y = this._cu.Y & ~63;
    var lower = this._cu.Y & ~31;
    var cell = this._CellOf(x, y);
    var quadDepth = this._ctbLog2 - 6;
    var depth = this._quadDepth[1][cell];
    var split = this._largeSplits[0][(y >> 5) * this._stride32 + (x >> 5)];
    var lowerSplit = this._largeSplits[1][(lower >> 5) * this._stride32 + (x >> 5)];
    var lowerCell = this._CellOf(x, lower);
    var isPossible = (this._cbWidth[1][cell] == 64 && this._cbHeight[1][cell] == 64)
      || depth > quadDepth
      || (depth == quadDepth && split == H266Split.BinaryHorizontal
          && ((this._cbWidth[1][lowerCell] == 64 && this._cbHeight[1][lowerCell] == 32) || lowerSplit == H266Split.BinaryVertical));
    if (!isPossible)
      return false;

    var width = this._cbWidth[0][cell];
    var height = this._cbHeight[0][cell];
    return !(width == 64 && height == 64 && this._isSubpartitioned[(y >> 6) * this._stride64 + (x >> 6)])
      && !((width < 64 || height < 64) && this._quadDepth[0][cell] == quadDepth);
  }

  /// <summary>The luma mode a chroma block takes over, that at its centre (clause 8.4.3).</summary>
  private int _CentreMode(int cell) => this._matrixModes[cell] != 0 ? H266IntraMode.Planar
    : this._modes[0][cell] is H266CodingMode.BlockCopy or H266CodingMode.Palette ? H266IntraMode.Dc
    : this._lumaModes[cell];

  private int _FindChromaMode(int crossComponent, int choice) {
    var cu = this._cu;
    var hasSameMatrix = cu is { Tree: H266Tree.Single, IsMatrix: true } && this._sps.ChromaFormat == 3;
    if (hasSameMatrix && (choice == 4 || cu.IsColourTransformed)) {
      cu.IsMatrixForChroma = true;
      return cu.LumaMode;
    }

    var luma = this._CentreMode(this._CellOf(cu.X + (cu.Width >> 1), cu.Y + (cu.Height >> 1)));
    if (cu.IsColourTransformed)
      return luma;

    int mode;
    if (crossComponent >= 0)
      return H266IntraMode.CrossComponent + crossComponent;

    if (choice == 4)
      mode = luma;
    else {
      mode = choice switch {
        0 => H266IntraMode.Planar,
        1 => H266IntraMode.Vertical,
        2 => H266IntraMode.Horizontal,
        _ => H266IntraMode.Dc,
      };
      if (mode == luma && !hasSameMatrix)
        mode = H266IntraMode.VerticalDiagonal;
    }

    return this._sps.ChromaFormat == 2 ? _MODES_422[mode] : mode;
  }

  /// <summary>Table 28: the directions for chroma samples twice as high as wide.</summary>
  private static ReadOnlySpan<byte> _MODES_422 => [
    0, 1, 61, 62, 63, 64, 65, 66, 2, 3, 5, 6, 8, 10, 12, 13,
    14, 16, 18, 20, 22, 23, 24, 26, 28, 30, 31, 33, 34, 35, 36, 37,
    38, 39, 40, 41, 41, 42, 43, 43, 44, 44, 45, 45, 46, 47, 48, 48,
    49, 49, 50, 51, 51, 52, 52, 53, 54, 55, 55, 56, 56, 57, 57, 58,
    59, 59, 60,
  ];

  // ---- Transform tree and units (clauses 7.3.11.9 and 7.3.11.10) ----

  private void _ReadSubblockTransform() {
    var cu = this._cu;
    var cabac = this._cabac;
    var largest = 1 << this._sps.MaxTbLog2;
    var canSplitWidth = cu.Width >= 8;
    var canSplitHeight = cu.Height >= 8;
    if (cu.Mode != H266CodingMode.Inter || !this._sps.HasSbt || cu.IsCombined || cu.Width > largest || cu.Height > largest
        || (!canSplitWidth && !canSplitHeight))
      return;

    cu.HasSubblockTransform = cabac.Flag(Ctx.CuSbtFlag + (cu.Width * cu.Height <= 256 ? 1 : 0));
    if (!cu.HasSubblockTransform)
      return;

    var isQuarter = (cu.Width >= 16 || cu.Height >= 16) && cabac.Flag(Ctx.CuSbtQuadFlag);
    if (isQuarter) {
      canSplitWidth = cu.Width >= 16;
      canSplitHeight = cu.Height >= 16;
    }

    cu.IsSubblockTransformHorizontal = canSplitHeight
      && (!canSplitWidth || cabac.Flag(Ctx.CuSbtHorizontalFlag + (cu.Width == cu.Height ? 0 : cu.Width < cu.Height ? 1 : 2)));
    cu.IsSubblockTransformLast = cabac.Flag(Ctx.CuSbtPosFlag);
    var quarters = isQuarter ? 1 : 2;
    this._subblockTransformQuarters = cu.IsSubblockTransformLast ? 4 - quarters : quarters;
  }

  private void _ReadTransformTree(int x, int y, int width, int height) {
    var cu = this._cu;
    this._inferLumaCoded = true;
    if (cu.HasSubblockTransform) {
      if (cu.IsSubblockTransformHorizontal) {
        var first = height * this._subblockTransformQuarters / 4;
        this._ReadTransformUnit(x, y, width, first, 0);
        this._ReadTransformUnit(x, y + first, width, height - first, 1);
      } else {
        var first = width * this._subblockTransformQuarters / 4;
        this._ReadTransformUnit(x, y, first, height, 0);
        this._ReadTransformUnit(x + first, y, width - first, height, 1);
      }

      return;
    }

    if (cu.SubpartitionSplit != 0) {
      for (var i = 0; i < cu.SubpartitionCount; ++i)
        if (cu.SubpartitionSplit == 1)
          this._ReadTransformUnit(x, y + i * (height / cu.SubpartitionCount), width, height / cu.SubpartitionCount, i);
        else
          this._ReadTransformUnit(x + i * (width / cu.SubpartitionCount), y, width / cu.SubpartitionCount, height, i);

      return;
    }

    var largest = 1 << this._sps.MaxTbLog2;
    if (width > largest && width > height) {
      this._ReadTransformTree(x, y, width >> 1, height);
      this._ReadTransformTree(x + (width >> 1), y, width >> 1, height);
    } else if (width > largest || height > largest) {
      this._ReadTransformTree(x, y, width, height >> 1);
      this._ReadTransformTree(x, y + (height >> 1), width, height >> 1);
    } else
      this._ReadTransformUnit(x, y, width, height, 0);
  }

  private void _SkipTransformTree(int x, int y, int width, int height) {
    var largest = 1 << this._sps.MaxTbLog2;
    if (width > largest && width > height) {
      this._SkipTransformTree(x, y, width >> 1, height);
      this._SkipTransformTree(x + (width >> 1), y, width >> 1, height);
      return;
    }

    if (width > largest || height > largest) {
      this._SkipTransformTree(x, y, width, height >> 1);
      this._SkipTransformTree(x, y + (height >> 1), width, height >> 1);
      return;
    }

    var unit = this._cu.AddUnit(x, y, width, height);
    this._AddBlocks(unit, x, y, width, height, this._cu.Tree != H266Tree.Luma);
  }

  private void _AddBlocks(H266TransformUnit unit, int chromaX, int chromaY, int chromaWidth, int chromaHeight, bool hasChroma) {
    if (this._cu.HasLuma)
      _Add(0, unit.X, unit.Y, unit.Width, unit.Height);

    if (hasChroma)
      for (var i = 1; i < this._chromaCount; ++i)
        _Add(i, chromaX, chromaY, chromaWidth >> this._shiftX, chromaHeight >> this._shiftY);

    for (var i = 0; i < unit.BlockCount; ++i)
      if (unit.Blocks[i].Component != 2)
        this._StoreTransformFlags(unit, unit.Blocks[i]);

    return;

    void _Add(int component, int x, int y, int width, int height) {
      var block = unit.Blocks[unit.BlockCount++];
      block.X = x;
      block.Y = y;
      block.Width = width;
      block.Height = height;
      block.Log2Width = H266Math.Log2(width);
      block.Log2Height = H266Math.Log2(height);
      block.Component = component;
      block.HasCoefficients = block.IsSkipped = false;
      block.LastX = block.LastY = 0;
    }
  }

  private void _StoreTransformFlags(H266TransformUnit unit, H266TransformBlock block) {
    var flags = H266TransformFlags.None;
    if (block.Width >= 8)
      flags |= H266TransformFlags.IsWide8;
    if (block.Height >= 8)
      flags |= H266TransformFlags.IsHigh8;
    if (block.Width >= 32)
      flags |= H266TransformFlags.IsWide32;
    if (block.Height >= 32)
      flags |= H266TransformFlags.IsHigh32;

    var isChroma = block.Component != 0;
    if (!isChroma) {
      if (unit.IsCoded[0])
        flags |= H266TransformFlags.HasLuma;
    } else {
      if (unit.IsCoded[1])
        flags |= H266TransformFlags.HasCb;
      if (unit.IsCoded[2] && !(unit.IsCoded[1] && unit.IsJoint))
        flags |= H266TransformFlags.HasCr;
      if (unit.IsJoint)
        flags |= H266TransformFlags.IsJoint;
    }

    var table = this._transformFlags[isChroma ? 1 : 0];
    var width = block.Width << this._ShiftX(block.Component);
    var height = block.Height << this._ShiftY(block.Component);
    if (((block.X | block.Y | width | height) & 3) == 0) {
      this._FillCells(table, block, flags);
      return;
    }

    // Narrow blocks share a cell; it is coded when one of them is.
    var kept = isChroma ? H266TransformFlags.HasCb | H266TransformFlags.HasCr | H266TransformFlags.IsJoint : H266TransformFlags.HasLuma;
    var isFirst = ((block.X | block.Y) & 3) == 0;
    var at = (block.Y >> 2) * this._motionStride + (block.X >> 2);
    for (var rows = (height + 3) >> 2; rows > 0; --rows, at += this._motionStride)
      foreach (ref var cell in table.AsSpan(at, Math.Max(1, width >> 2)))
        cell = isFirst ? flags : (cell & kept) | flags;
  }

  private void _ReadTransformUnit(int x, int y, int width, int height, int index) {
    var cu = this._cu;
    var cabac = this._cabac;
    var sps = this._sps;
    var unit = cu.AddUnit(x, y, width, height);
    var isLarge = cu.Width > 64 || cu.Height > 64;
    var isSubpartition = cu.SubpartitionSplit != 0;
    var isLast = isSubpartition && index == cu.SubpartitionCount - 1;
    var isEmpty = cu.HasSubblockTransform && (index == 0) == cu.IsSubblockTransformLast;
    var hasChroma = cu.Tree != H266Tree.Luma && this._chromaCount > 1 && (!isSubpartition || isLast);
    if (hasChroma && !isEmpty) {
      unit.IsCoded[1] = cabac.Flag(Ctx.TuCbCodedFlag + (cu.IsBdpcm[1] ? 1 : 0));
      unit.IsCoded[2] = cabac.Flag(Ctx.TuCrCodedFlag + (cu.IsBdpcm[1] ? 2 : unit.IsCoded[1] ? 1 : 0));
    }

    var isChromaCoded = unit.IsCoded[1] || unit.IsCoded[2];
    if (cu.HasLuma) {
      unit.IsCoded[0] = !isEmpty && this._ReadIsLumaCoded(index, isChromaCoded);
      var hasDelta = (isLarge || unit.IsCoded[0] || isChromaCoded) && this._pps.HasCuQpDelta && !this._hasQpDelta;
      this._ReadLumaQp(x, y, hasDelta);
    }

    if (cu.Tree != H266Tree.Luma)
      this._ReadChromaQpOffset(isLarge || isChromaCoded);

    if (sps.HasJointCbCr && hasChroma && (cu.Mode == H266CodingMode.Intra ? isChromaCoded : unit.IsCoded[1] && unit.IsCoded[2]))
      unit.IsJoint = cabac.Flag(Ctx.TuJointCbcrResidualFlag + (unit.IsCoded[1] ? 2 : 0) + (unit.IsCoded[2] ? 1 : 0) - 1);

    if (isLast && cu.Tree == H266Tree.Single)
      this._AddBlocks(unit, cu.X, cu.Y, cu.Width, cu.Height, hasChroma);
    else
      this._AddBlocks(unit, x, y, width, height, hasChroma);

    for (var i = 0; i < unit.BlockCount; ++i) {
      var block = unit.Blocks[i];
      var component = block.Component;
      block.HasCoefficients = unit.IsCoded[component] && !(component == 2 && unit.IsCoded[1] && unit.IsJoint);
      if (block.HasCoefficients || cu.IsColourTransformed || (component != 0 && unit.IsJoint)) {
        block.Offset = this._coefficientCount;
        this._coefficientCount += block.Width * block.Height;
        this._coefficients.AsSpan(block.Offset, block.Width * block.Height).Clear();
      }

      if (!block.HasCoefficients)
        continue;

      block.IsSkipped = cu.IsBdpcm[component]
        || (sps.HasTransformSkip && Math.Max(block.Log2Width, block.Log2Height) <= sps.MaxTsLog2 && !cu.HasSubblockTransform
            && (component != 0 || !isSubpartition) && cabac.Flag(Ctx.TransformSkipFlag + (component != 0 ? 1 : 0)));
      if (block.IsSkipped && !this._slice.IsTsResidualDisabled)
        this._ReadSkippedResidual(block);
      else
        this._ReadResidual(block);
    }
  }

  private bool _ReadIsLumaCoded(int index, bool isChromaCoded) {
    var cu = this._cu;
    var isSubpartition = cu.SubpartitionSplit != 0;
    var largest = 1 << this._sps.MaxTbLog2;
    var isPresent = isSubpartition
      ? index < cu.SubpartitionCount - 1 || !this._inferLumaCoded
      : (cu.Mode == H266CodingMode.Intra && !cu.IsColourTransformed) || isChromaCoded || cu.Width > largest || cu.Height > largest;
    var isCoded = true;
    if (isPresent) {
      var context = cu.IsBdpcm[0] ? 1 : !isSubpartition ? 0 : this._wasLumaCoded ? 3 : 2;
      isCoded = this._wasLumaCoded = this._cabac.Flag(Ctx.TuYCodedFlag + context);
    }

    if (isSubpartition)
      this._inferLumaCoded &= !isCoded;

    return isCoded;
  }

  private int _ReadSecondaryTransform() {
    var cu = this._cu;
    var cabac = this._cabac;
    if (!this._sps.HasLfnst || cu.Mode != H266CodingMode.Intra || Math.Max(cu.Width, cu.Height) > 1 << this._sps.MaxTbLog2)
      return 0;

    for (var i = 0; i < cu.UnitCount; ++i)
    for (var j = 0; j < cu.Units[i].BlockCount; ++j)
      if (cu.Units[i].Blocks[j] is { HasCoefficients: true, IsSkipped: true })
        return 0;

    var width = cu.Width;
    var height = cu.Height;
    if (!cu.HasLuma) {
      width >>= this._shiftX;
      height >>= this._shiftY;
    } else if (cu.SubpartitionSplit == 2)
      width /= cu.SubpartitionCount;
    else if (cu.SubpartitionSplit == 1)
      height /= cu.SubpartitionCount;

    var smaller = Math.Min(width, height);
    if (smaller < 4 || (cu.HasLuma && cu.IsMatrix && smaller < 16))
      return 0;

    if ((cu.SubpartitionSplit == 0 && this._isSecondaryDcOnly) || !this._isSecondaryPossible
        || !cabac.Flag(Ctx.LfnstIdx + (cu.Tree != H266Tree.Single ? 1 : 0)))
      return 0;

    cu.HasSecondaryTransform[0] = cu.HasLuma;
    cu.HasSecondaryTransform[1] = cu.HasSecondaryTransform[2] = !cu.HasLuma;
    return cabac.Flag(Ctx.LfnstIdx + 2) ? 2 : 1;
  }

  private int _ReadMultipleTransform() {
    var cu = this._cu;
    if (!cu.HasLuma || cu.SecondaryTransform != 0 || cu.Units[0].Blocks[0].IsSkipped || Math.Max(cu.Width, cu.Height) > 32
        || cu.SubpartitionSplit != 0 || cu.HasSubblockTransform || !this._isMultiplePossible || this._isMultipleDcOnly
        || !(cu.Mode switch {
          H266CodingMode.Inter => this._sps.HasExplicitMtsInter,
          H266CodingMode.Intra => this._sps.HasExplicitMtsIntra,
          _ => false,
        }))
      return 0;

    var index = 0;
    while (index < 4 && this._cabac.Flag(Ctx.MtsIdx + index))
      ++index;

    return index;
  }
}
