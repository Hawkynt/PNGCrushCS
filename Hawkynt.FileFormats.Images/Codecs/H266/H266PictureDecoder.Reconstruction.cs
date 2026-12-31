using System;

namespace FileFormat.Codecs.H266;

/// <summary>Scaling, transformation and reconstruction (clause 8.7).</summary>
internal sealed partial class H266PictureDecoder {

  private static readonly int[] _LEVEL_SCALES = [40, 45, 51, 57, 64, 72];
  private static readonly int[] _RECTANGULAR_LEVEL_SCALES = [57, 64, 72, 80, 90, 102];

  private readonly byte[] _factors = new byte[64 * 64];

  // The chroma scale of the region of up to 64x64 samples at this place.
  private int _scaleX = -1, _scaleY;
  private int _chromaScale;

  private void _Reconstruct() {
    var cu = this._cu;
    switch (cu.Mode) {
      case H266CodingMode.Inter when cu.HasLuma:
        this._PredictInter();
        break;
      case H266CodingMode.BlockCopy when cu.HasLuma:
        this._CopyBlock();
        break;
      case H266CodingMode.Palette:
        this._PaintPalette();
        break;
    }

    var firstType = cu.HasLuma ? 0 : 1;
    var lastType = this._chromaCount > 1 && cu.Tree != H266Tree.Luma ? 1 : 0;
    for (var type = firstType; type <= lastType; ++type)
      if (cu.IsCoded)
        for (var i = 0; i < cu.UnitCount; ++i) {
          this._PredictUnit(cu.Units[i], i, type);
          this._AddResidual(cu.Units[i], type);
        }
      else
        this._MarkReconstructed(type, cu.X, cu.Y, cu.Width, cu.Height);

    if (this._sps.HasIbc)
      this._RememberForCopies();
  }

  private void _MarkReconstructed(int type, int x, int y, int width, int height) {
    var table = this._isReconstructed[type];
    var at = (y >> 2) * this._motionStride + (x >> 2);
    var cells = Math.Max(1, width >> 2);
    for (var rows = Math.Max(1, height >> 2); rows > 0; --rows, at += this._motionStride)
      table.AsSpan(at, cells).Fill(true);
  }

  /// <summary>Predicts what a transform unit covers in one kind of component (clause 8.4.5.1).</summary>
  private void _PredictUnit(H266TransformUnit unit, int index, int type) {
    var cu = this._cu;
    var (x, y, width, height) = (unit.X, unit.Y, unit.Width, unit.Height);
    if (cu.Mode == H266CodingMode.Intra) {
      if (type == 0) {
        // Narrow columns are predicted four samples at a time.
        if (cu.SubpartitionSplit == 2 && width < 4) {
          if (index % (4 / width) != 0)
            return;

          width = 4;
        }

        this._PredictIntra(x, y, width, height, 0);
      } else {
        if (cu.SubpartitionSplit != 0) {
          if (index != cu.SubpartitionCount - 1)
            return;

          (x, y, width, height) = (cu.X, cu.Y, cu.Width, cu.Height);
        }

        if (cu.ChromaMode >= H266IntraMode.CrossComponent)
          this._PredictFromLuma(x, y, width, height);
        else {
          this._PredictIntra(x, y, width, height, 1);
          this._PredictIntra(x, y, width, height, 2);
        }
      }
    }

    this._MarkReconstructed(type, x, y, width, height);
  }

  private void _AddResidual(H266TransformUnit unit, int type) {
    var cu = this._cu;
    if (cu.IsColourTransformed) {
      if (type == 0) {
        for (var i = 0; i < unit.BlockCount; ++i)
          if (unit.Blocks[i].HasCoefficients)
            this._InvertBlock(unit, unit.Blocks[i]);

        this._ConvertColours(unit);
      }
    } else
      for (var i = 0; i < unit.BlockCount; ++i)
        if (unit.Blocks[i].HasCoefficients && unit.Blocks[i].Component > 0 == type > 0)
          this._InvertBlock(unit, unit.Blocks[i]);

    for (var i = 0; i < unit.BlockCount; ++i) {
      var block = unit.Blocks[i];
      if (block.Component > 0 != type > 0 || !(block.HasCoefficients || cu.IsColourTransformed || (type > 0 && unit.IsJoint)))
        continue;

      var plane = this._picture.Planes[block.Component];
      var stride = this._picture.Widths[block.Component];
      var at = (block.Y >> this._ShiftY(block.Component)) * stride + (block.X >> this._ShiftX(block.Component));
      var width = block.Width;
      var maximum = this._sampleMaximum;
      for (var y = 0; y < block.Height; ++y, at += stride) {
        var target = plane.AsSpan(at, width);
        var residual = this._coefficients.AsSpan(block.Offset + y * width, width);
        for (var x = 0; x < target.Length; ++x)
          target[x] = (ushort)H266Math.ClipSample(target[x] + residual[x], maximum);
      }
    }
  }

  /// <summary>Scales and transforms the coefficients of a block.</summary>
  private void _InvertBlock(H266TransformUnit unit, H266TransformBlock block) {
    var cu = this._cu;
    var component = block.Component;
    var range = this._sps.TransformRange;
    var residual = this._coefficients.AsSpan(block.Offset, block.Width * block.Height);
    if (cu.IsBdpcm[component])
      this._Accumulate(block, residual, range);

    this._Scale(unit, block, residual, range);
    if (!block.IsSkipped) {
      if (cu.HasSecondaryTransform[component] && cu.SecondaryTransform != 0) {
        H266Transform.InvertSecondary(residual, block.Log2Width, block.Log2Height, this._SecondaryMode(block), cu.SecondaryTransform, range);
        block.LastX = block.LastY = block.Log2Width >= 3 && block.Log2Height >= 3 ? 7 : 3;
      }

      var (horizontal, vertical) = this._FindTransforms(block);
      H266Transform.Invert(residual, block.Log2Width, block.Log2Height, horizontal, vertical, block.LastX + 1, block.LastY + 1, this._bitDepth, range);
    }

    if (component == 0)
      return;

    var isScaled = this._slice.HasLumaMapping && this._header.HasChromaScaling && residual.Length > 4;
    if (unit.IsJoint) {
      var other = unit.Blocks[(unit.IsCoded[1] ? 2 : 1) - unit.Blocks[0].Component];
      var target = this._coefficients.AsSpan(other.Offset, residual.Length);
      var sign = this._header.IsJointCbCrNegative ? -1 : 1;
      var shift = unit.IsCoded[1] == unit.IsCoded[2] ? 0 : 1;
      for (var i = 0; i < target.Length; ++i)
        target[i] = (residual[i] * sign) >> shift;

      if (isScaled)
        this._ScaleChroma(target);
    }

    if (isScaled)
      this._ScaleChroma(residual);
  }

  private void _Accumulate(H266TransformBlock block, Span<int> residual, int range) {
    var width = block.Width;
    var (low, high) = (-(1 << range), (1 << range) - 1);
    if ((block.Component == 0 ? this._cu.LumaMode : this._cu.ChromaMode) == H266IntraMode.Vertical) {
      for (var i = width; i < residual.Length; ++i)
        residual[i] = H266Math.Clip(residual[i] + residual[i - width], low, high);

      block.LastY = block.Height - 1;
      return;
    }

    for (var y = 0; y < residual.Length; y += width)
    for (var x = 1; x < width; ++x)
      residual[y + x] = H266Math.Clip(residual[y + x] + residual[y + x - 1], low, high);

    block.LastX = width - 1;
  }

  /// <summary>Multiplies the levels with their quantiser steps (clause 8.7.3).</summary>
  private void _Scale(H266TransformUnit unit, H266TransformBlock block, Span<int> residual, int range) {
    var cu = this._cu;
    var sps = this._sps;
    var component = block.Component;
    var place = component != 0 && _IsJoint(unit) ? 3 : component;
    var qp = cu.Qp[place] + (component == 0 ? sps.QpBdOffset : 0);
    if (cu.IsColourTransformed)
      qp += place switch { 0 => -5, 1 => 1, 2 => 3, _ => 1 };

    qp = H266Math.Clip(qp, block.IsSkipped ? sps.MinQpPrimeTs : 0, 63 + sps.QpBdOffset);
    int shift;
    long scale;
    if (block.IsSkipped) {
      shift = 10;
      scale = (long)_LEVEL_SCALES[qp % 6] << (qp / 6);
    } else {
      var log2 = block.Log2Width + block.Log2Height;
      var isRectangular = (log2 & 1) != 0;
      if (this._slice.HasDependentQuantization)
        ++qp;

      scale = (long)(isRectangular ? _RECTANGULAR_LEVEL_SCALES : _LEVEL_SCALES)[qp % 6] << (qp / 6);
      shift = this._bitDepth + (isRectangular ? 1 : 0) + log2 / 2 + 10 - range + (this._slice.HasDependentQuantization ? 1 : 0);
    }

    var width = block.Width;
    var columns = block.LastX + 1;
    var rows = block.LastY + 1;
    var hasFactors = this._slice.HasScalingLists && !block.IsSkipped && this._scalingSet != null
      && !(sps.IsLfnstUnscaled && cu.HasSecondaryTransform[component] && cu.SecondaryTransform != 0)
      && !(sps.IsAlternativeColourUnscaled && sps.IsDesignatedColourSpace == cu.IsColourTransformed);
    if (hasFactors)
      this._scalingSet!.Fill(this._factors, 64, block.Log2Width, block.Log2Height, component, cu.Mode == H266CodingMode.Intra, columns, rows);
    else
      scale *= 16;

    var offset = 1L << (shift - 1);
    var (low, high) = (-(1L << range), (1L << range) - 1);
    for (var y = 0; y < rows; ++y) {
      var row = residual.Slice(y * width, columns);
      for (var x = 0; x < row.Length; ++x)
        if (row[x] != 0)
          row[x] = (int)Math.Clamp((row[x] * (hasFactors ? scale * this._factors[64 * y + x] : scale) + offset) >> shift, low, high);
    }
  }

  /// <summary>The intra mode that chooses the secondary transform (clause 8.7.4.1).</summary>
  private int _SecondaryMode(H266TransformBlock block) {
    var cu = this._cu;
    var mode = block.Component == 0 ? cu.LumaMode : cu.ChromaMode;
    if (block.Component == 0 && cu.IsMatrix)
      mode = H266IntraMode.Planar;
    else if (mode >= H266IntraMode.CrossComponent)
      mode = this._CentreMode(this._CellOf(
        block.X + (block.Width << this._shiftX >> 1), block.Y + (block.Height << this._shiftY >> 1)));

    return this._WidenAngle(block.Width, block.Height, block.Component, mode);
  }

  private (H266TransformKind Horizontal, H266TransformKind Vertical) _FindTransforms(H266TransformBlock block) {
    var cu = this._cu;
    var sps = this._sps;
    var isSubpartitioned = cu.SubpartitionSplit != 0;
    if (block.Component != 0 || (isSubpartitioned && cu.SecondaryTransform != 0))
      return default;

    var isImplicit = sps.HasMts && (isSubpartitioned
      || (cu.HasSubblockTransform && Math.Max(block.Width, block.Height) <= 32)
      || (!sps.HasExplicitMtsIntra && cu.Mode == H266CodingMode.Intra && cu.SecondaryTransform == 0 && !cu.IsMatrix));
    if (!isImplicit)
      return cu.MultipleTransform switch {
        0 => default,
        1 => (H266TransformKind.Dst7, H266TransformKind.Dst7),
        2 => (H266TransformKind.Dct8, H266TransformKind.Dst7),
        3 => (H266TransformKind.Dst7, H266TransformKind.Dct8),
        _ => (H266TransformKind.Dct8, H266TransformKind.Dct8),
      };

    if (cu.HasSubblockTransform)
      return (
        cu.IsSubblockTransformHorizontal || cu.IsSubblockTransformLast ? H266TransformKind.Dst7 : H266TransformKind.Dct8,
        !cu.IsSubblockTransformHorizontal || cu.IsSubblockTransformLast ? H266TransformKind.Dst7 : H266TransformKind.Dct8);

    return (
      block.Width is >= 4 and <= 16 ? H266TransformKind.Dst7 : H266TransformKind.Dct2,
      block.Height is >= 4 and <= 16 ? H266TransformKind.Dst7 : H266TransformKind.Dct2);
  }

  /// <summary>Turns a residual of luma and two differences back into three components (clause 8.7.4.6).</summary>
  private void _ConvertColours(H266TransformUnit unit) {
    var length = unit.Blocks[0].Width * unit.Blocks[0].Height;
    var first = this._coefficients.AsSpan(unit.Blocks[0].Offset, length);
    var second = this._coefficients.AsSpan(unit.Blocks[1].Offset, length);
    var third = this._coefficients.AsSpan(unit.Blocks[2].Offset, length);
    var (low, high) = (-(2 << this._bitDepth), (2 << this._bitDepth) - 1);
    for (var i = 0; i < length; ++i) {
      var green = H266Math.Clip(second[i], low, high);
      var orange = H266Math.Clip(third[i], low, high);
      var middle = H266Math.Clip(first[i], low, high) - (green >> 1);
      first[i] = green + middle;
      second[i] = middle - (orange >> 1);
      third[i] = orange + second[i];
    }
  }

  // ---- Chroma scaling (clause 8.7.5.3) ----

  private void _ScaleChroma(Span<int> residual) {
    var scale = this._FindChromaScale();
    var (low, high) = (-(1 << this._bitDepth), (1 << this._bitDepth) - 1);
    foreach (ref var value in residual) {
      var clipped = H266Math.Clip(value, low, high);
      value = (int)(((long)clipped * scale + (1 << 10) - (clipped < 0 ? 1 : 0)) >> 11);
    }
  }

  private int _FindChromaScale() {
    var size = Math.Min(this._sps.CtbSize, 64);
    var x = this._cu.X & -size;
    var y = this._cu.Y & -size;
    if (this._scaleX == x && this._scaleY == y)
      return this._chromaScale;

    var plane = this._picture.Planes[0];
    var stride = this._picture.Widths[0];
    var at = y * stride + x;
    var count = 0;
    var sum = 0;
    if (this._LeftAvailable(x, y, 1, 0) > 0) {
      var available = Math.Min(this._pps.Height - y, size);
      for (var i = 0; i < size; ++i)
        sum += plane[at - 1 + Math.Min(i, available - 1) * stride];

      count = size;
    }

    if (this._TopAvailable(x, y, 1, 0) > 0) {
      var available = Math.Min(this._pps.Width - x, size);
      for (var i = 0; i < size; ++i)
        sum += plane[at - stride + Math.Min(i, available - 1)];

      count += size;
    }

    var average = count > 0 ? (sum + (count >> 1)) >> H266Math.Log2(count) : 1 << (this._bitDepth - 1);
    this._scaleX = x;
    this._scaleY = y;
    return this._chromaScale = this._lumaMapping!.ChromaScale(average);
  }

  // ---- Palette and intra block copy ----

  private void _PaintPalette() {
    var unit = this._cu.Units[0];
    for (var i = 0; i < unit.BlockCount; ++i) {
      var block = unit.Blocks[i];
      var plane = this._picture.Planes[block.Component];
      var stride = this._picture.Widths[block.Component];
      var at = (block.Y >> this._ShiftY(block.Component)) * stride + (block.X >> this._ShiftX(block.Component));
      for (var y = 0; y < block.Height; ++y)
      for (var x = 0; x < block.Width; ++x)
        plane[at + y * stride + x] = (ushort)this._coefficients[block.Offset + y * block.Width + x];
    }
  }

  /// <summary>Predicts from the samples decoded shortly before (clause 8.6.3.1).</summary>
  private void _CopyBlock() {
    var cu = this._cu;
    var vector = cu.Info.Points[0];
    for (var component = 0; component < (cu.Tree == H266Tree.Single ? this._chromaCount : 1); ++component) {
      var shiftX = this._ShiftX(component);
      var shiftY = this._ShiftY(component);
      var ring = this._copyWidth >> shiftX;
      var maskX = ring - 1;
      var maskY = (this._sps.CtbSize >> shiftY) - 1;
      var fromX = (cu.X >> shiftX) + (vector.X >> (4 + shiftX));
      var fromY = (cu.Y >> shiftY) + (vector.Y >> (4 + shiftY));
      var buffer = this._copyBuffer[component];
      var plane = this._picture.Planes[component];
      var stride = this._picture.Widths[component];
      var at = (cu.Y >> shiftY) * stride + (cu.X >> shiftX);
      for (var y = 0; y < cu.Height >> shiftY; ++y, at += stride) {
        var row = ((fromY + y) & maskY) * ring;
        for (var x = 0; x < cu.Width >> shiftX; ++x)
          plane[at + x] = buffer[row + ((fromX + x) & maskX)];
      }
    }
  }

  private void _RememberForCopies() {
    var cu = this._cu;
    var last = cu.Tree == H266Tree.Luma ? 0 : this._chromaCount - 1;
    for (var component = cu.HasLuma ? 0 : 1; component <= last; ++component) {
      var shiftX = this._ShiftX(component);
      var shiftY = this._ShiftY(component);
      var ring = this._copyWidth >> shiftX;
      var stride = this._picture.Widths[component];
      var width = cu.Width >> shiftX;
      var x = cu.X >> shiftX;
      for (var y = cu.Y >> shiftY; y < (cu.Y + cu.Height) >> shiftY; ++y)
        this._picture.Planes[component].AsSpan(y * stride + x, width)
          .CopyTo(this._copyBuffer[component].AsSpan((y & ((this._sps.CtbSize >> shiftY) - 1)) * ring + (x & (ring - 1))));
    }
  }
}
