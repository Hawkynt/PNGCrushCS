using System;

namespace FileFormat.Codecs.H266;

/// <summary>Intra prediction (clause 8.4.5.2).</summary>
internal sealed partial class H266PictureDecoder {

  // Where sample 0 lies in the lines of reference samples, which reach to either side of it.
  private const int _ORIGIN = 80;
  private const int _LINE_LENGTH = 512;

  private ushort[] _left = new ushort[_LINE_LENGTH];
  private ushort[] _top = new ushort[_LINE_LENGTH];
  private ushort[] _smoothLeft = new ushort[_LINE_LENGTH];
  private ushort[] _smoothTop = new ushort[_LINE_LENGTH];
  private readonly ushort[] _reducedLuma = new ushort[64 * 64];

  private static ReadOnlySpan<short> _ANGLES => [
    0, 1, 2, 3, 4, 6, 8, 10, 12, 14, 16, 18, 20, 23, 26, 29, 32, 35, 39, 45, 51, 57, 64, 73, 86, 102, 128, 171, 256, 341, 512,
  ];

  private static int _MatrixSize(int width, int height)
    => width == 4 && height == 4 ? 0 : width == 4 || height == 4 || (width == 8 && height == 8) ? 1 : 2;

  private static int _AngleOf(int mode) {
    var index = mode > H266IntraMode.Diagonal ? mode - H266IntraMode.Vertical
      : mode > 0 ? H266IntraMode.Horizontal - mode
      : H266IntraMode.Horizontal - 2 - mode;
    return index < 0 ? -_ANGLES[-index] : _ANGLES[index];
  }

  private static int _InverseAngleOf(int angle) {
    var size = Math.Abs(angle);
    var inverse = (32 * 512 + (size >> 1)) / size;
    return angle < 0 ? -inverse : inverse;
  }

  /// <summary>Replaces the steepest angles of long blocks by some beyond the diagonals (clause 8.4.5.2.7).</summary>
  private int _WidenAngle(int width, int height, int component, int mode) {
    if (this._cu.SubpartitionSplit != 0 && component == 0)
      (width, height) = (this._cu.Width, this._cu.Height);

    if (width == height || mode < 2 || mode > H266IntraMode.VerticalDiagonal)
      return mode;

    var ratio = Math.Abs(H266Math.Log2(width) - H266Math.Log2(height));
    var reach = ratio > 1 ? 2 * ratio : 0;
    return width > height
      ? mode < 8 + reach ? mode + 65 : mode
      : mode > 60 - reach ? mode - 67 : mode;
  }

  /// <summary>How many samples above a place are decoded, in samples of the component.</summary>
  private int _TopAvailable(int x, int y, int wanted, int component) {
    var shift = this._ShiftX(component);
    var lumaX = x << shift;
    var lumaY = y << this._ShiftY(component);
    var ctbRight = ((this._cu.X >> this._ctbLog2) + 1) << this._ctbLog2;
    if ((lumaY & this._ctbMask) == 0) {
      if (!this._hasCtbAbove)
        return 0;

      var end = this._sps.HasWavefront ? Math.Min(this._tileRight, ctbRight) : this._tileRight;
      return Math.Min(wanted, (end >> shift) - x);
    }

    var limit = Math.Min(lumaX + (wanted << shift), Math.Min(this._pps.Width, ctbRight));
    var table = this._isReconstructed[component == 0 ? 0 : 1];
    var row = ((lumaY - 1) >> 2) * this._motionStride;
    var at = lumaX;
    while (at < limit && table[row + (at >> 2)])
      at = (at | 3) + 1;

    return Math.Max(0, (Math.Min(at, limit) >> shift) - x);
  }

  /// <summary>How many samples left of a place are decoded, in samples of the component.</summary>
  private int _LeftAvailable(int x, int y, int wanted, int component) {
    var shift = this._ShiftY(component);
    var lumaX = x << this._ShiftX(component);
    var lumaY = y << shift;
    var isAtEdge = (lumaX & this._ctbMask) == 0;
    if (isAtEdge && !this._hasCtbLeft)
      return 0;

    var limit = Math.Min(lumaY + (wanted << shift), Math.Min(this._pps.Height, ((this._cu.Y >> this._ctbLog2) + 1) << this._ctbLog2));
    var at = lumaY;
    if (isAtEdge)
      at = limit;
    else {
      var table = this._isReconstructed[component == 0 ? 0 : 1];
      var column = (lumaX - 1) >> 2;
      while (at < limit && table[(at >> 2) * this._motionStride + column])
        at = (at | 3) + 1;
    }

    return Math.Max(0, (Math.Min(at, limit) >> shift) - y);
  }

  /// <summary>Predicts a block given in luma samples in one component.</summary>
  private void _PredictIntra(int lumaX, int lumaY, int lumaWidth, int lumaHeight, int component) {
    var cu = this._cu;
    this._FindAvailability(lumaX, lumaY, lumaWidth, lumaHeight);
    var x = lumaX >> this._ShiftX(component);
    var y = lumaY >> this._ShiftY(component);
    var width = lumaWidth >> this._ShiftX(component);
    var height = lumaHeight >> this._ShiftY(component);
    var line = component == 0 ? cu.ReferenceLine : 0;
    var isMatrix = component == 0 ? cu.IsMatrix : cu.IsMatrixForChroma;
    var mode = isMatrix ? H266IntraMode.Planar : this._WidenAngle(width, height, component, component == 0 ? cu.LumaMode : cu.ChromaMode);
    var isAngular = !isMatrix && mode is not (H266IntraMode.Planar or H266IntraMode.Dc or H266IntraMode.Horizontal or H266IntraMode.Vertical);
    var scale = isAngular ? _WeightScale(width, height, mode) : (H266Math.Log2(width) + H266Math.Log2(height) - 2) >> 2;
    var isWeighted = !isMatrix && width >= 4 && height >= 4 && line == 0 && !cu.IsBdpcm[component]
      && (!isAngular || (mode is <= H266IntraMode.Horizontal or >= H266IntraMode.Vertical && scale >= 0));

    var hasFilter = this._PrepareReferences(x, y, width, height, component, mode, isMatrix, isAngular, isWeighted, line, out var left, out var top);
    var plane = this._picture.Planes[component];
    var stride = this._picture.Widths[component];
    var target = plane.AsSpan(y * stride + x);
    if (isMatrix) {
      this._PredictByMatrix(target, stride, width, height, left, top);
      return;
    }

    switch (mode) {
      case H266IntraMode.Planar:
        _PredictPlanar(target, stride, width, height, left, top);
        break;
      case H266IntraMode.Dc:
        _PredictDc(target, stride, width, height, left, top);
        break;
      case H266IntraMode.Vertical:
        for (var row = 0; row < height; ++row)
          top.AsSpan(_ORIGIN, width).CopyTo(target[(row * stride)..]);
        break;
      case H266IntraMode.Horizontal:
        for (var row = 0; row < height; ++row)
          target.Slice(row * stride, width).Fill(left[_ORIGIN + row]);
        break;
      default:
        if (mode >= H266IntraMode.Diagonal)
          this._PredictFromTop(target, stride, width, height, left, top, component, mode, line, hasFilter, isWeighted, scale);
        else
          this._PredictFromLeft(target, stride, width, height, left, top, component, mode, line, hasFilter, isWeighted, scale);
        return;
    }

    if (isWeighted)
      this._WeightByPosition(target, stride, width, height, left, top, mode, scale);
  }

  private static int _WeightScale(int width, int height, int mode) {
    if (mode is > H266IntraMode.Horizontal and < H266IntraMode.Vertical)
      return -1;

    var side = mode >= H266IntraMode.Vertical ? height : width;
    return Math.Min(2, H266Math.Log2(side) - H266Math.Log2(3 * _InverseAngleOf(_AngleOf(mode)) - 2) + 8);
  }

  /// <summary>Collects, extends and smooths the samples around a block (clauses 8.4.5.2.8 to 8.4.5.2.10).</summary>
  /// <returns>Whether directions between the samples interpolate with the smoothing filter.</returns>
  private bool _PrepareReferences(
    int x, int y, int width, int height, int component, int mode, bool isMatrix, bool isAngular, bool isWeighted, int line,
    out ushort[] left, out ushort[] top) {
    var cu = this._cu;
    var isSubpartitioned = cu.SubpartitionSplit != 0;
    var isWholeAngle = !isMatrix && mode is -14 or -12 or -10 or -6 or H266IntraMode.Planar or 2 or 34 or 66 or 72 or 76 or 78 or 80;
    isWholeAngle &= !isMatrix;
    var isSmoothed = isWholeAngle && line == 0 && width * height > 32 && component == 0 && !isSubpartitioned;
    var (leftSize, topSize) = (height, width);
    if (isMatrix || mode == H266IntraMode.Planar) {
      ++leftSize;
      ++topSize;
    } else if (mode == H266IntraMode.Vertical)
      leftSize = isWeighted ? height : 1;
    else if (mode == H266IntraMode.Horizontal)
      topSize = isWeighted ? width : 1;
    else if (isAngular)
      (leftSize, topSize) = isSubpartitioned && component == 0 ? (cu.Height + height, cu.Width + width) : (2 * height, 2 * width);

    var rawLeft = leftSize;
    var rawTop = topSize;
    if (isSmoothed && !isAngular) {
      ++rawLeft;
      ++rawTop;
    }

    left = this._left;
    top = this._top;
    var plane = this._picture.Planes[component];
    var stride = this._picture.Widths[component];
    var origin = y * stride + x;
    var column = origin - 1 - line;
    var hasLeft = this._LeftAvailable(x, y, rawLeft, component);
    for (var i = 0; i < hasLeft; ++i)
      left[_ORIGIN + i] = plane[column + i * stride];

    var hasTop = this._TopAvailable(x, y, rawTop, component);
    if (hasTop > 0)
      plane.AsSpan(origin - (1 + line) * stride, hasTop).CopyTo(top.AsSpan(_ORIGIN));

    var otherwise = hasLeft > 0 ? left[_ORIGIN] : hasTop > 0 ? top[_ORIGIN] : (ushort)(1 << (this._bitDepth - 1));
    for (var i = -1; i >= -1 - line; --i)
      if (this._hasAboveLeft) {
        left[_ORIGIN + i] = plane[column + i * stride];
        top[_ORIGIN + i] = plane[origin - (1 + line) * stride + i];
      } else
        left[_ORIGIN + i] = top[_ORIGIN + i] = otherwise;

    left.AsSpan(_ORIGIN + hasLeft, rawLeft - hasLeft).Fill(left[_ORIGIN + hasLeft - 1]);
    top.AsSpan(_ORIGIN + hasTop, rawTop - hasTop).Fill(top[_ORIGIN + hasTop - 1]);
    if (isSmoothed) {
      _Smooth(left, top, this._smoothLeft, rawLeft, leftSize == rawLeft);
      _Smooth(top, left, this._smoothTop, rawTop, topSize == rawTop);
      (left, top) = (this._smoothLeft, this._smoothTop);
    }

    if (!isAngular)
      return false;

    ReadOnlySpan<byte> thresholds = [24, 14, 2, 0, 0];
    var hasFilter = !isWholeAngle && line == 0 && !isSubpartitioned
      && Math.Min(Math.Abs(mode - H266IntraMode.Vertical), Math.Abs(mode - H266IntraMode.Horizontal))
        > thresholds[Math.Max(0, ((H266Math.Log2(width) + H266Math.Log2(height)) >> 1) - 2)];
    var angle = _AngleOf(mode);
    if (mode >= H266IntraMode.Diagonal)
      _Extend(top, left, angle, line, height, topSize, Math.Max(1, width / height));
    else
      _Extend(left, top, angle, line, width, leftSize, Math.Max(1, height / width));

    return hasFilter;

    static void _Smooth(ushort[] source, ushort[] other, ushort[] target, int count, bool keepsLast) {
      target[_ORIGIN - 1] = (ushort)((source[_ORIGIN] + 2 * source[_ORIGIN - 1] + other[_ORIGIN] + 2) >> 2);
      var last = keepsLast ? count - 1 : count;
      for (var i = _ORIGIN; i < _ORIGIN + last; ++i)
        target[i] = (ushort)((source[i - 1] + 2 * source[i] + source[i + 1] + 2) >> 2);

      if (keepsLast)
        target[_ORIGIN + last] = source[_ORIGIN + last];
    }

    // Continues a line of samples beyond its corner with those of the other side, or beyond its end.
    static void _Extend(ushort[] line, ushort[] other, int angle, int offset, int size, int count, int ratio) {
      if (angle < 0) {
        var inverse = _InverseAngleOf(angle);
        for (var i = -size; i < 0; ++i)
          line[_ORIGIN - 1 - offset + i] = other[_ORIGIN - 1 - offset + Math.Min((i * inverse + 256) >> 9, size)];
      } else
        line.AsSpan(_ORIGIN + count, ratio * offset + 2).Fill(line[_ORIGIN + count - 1]);
    }
  }

  private static void _PredictPlanar(Span<ushort> target, int stride, int width, int height, ushort[] left, ushort[] top) {
    var log2Width = H266Math.Log2(width);
    var log2Height = H266Math.Log2(height);
    var size = width * height;
    int bottom = left[_ORIGIN + height];
    int right = top[_ORIGIN + width];
    for (var y = 0; y < height; ++y) {
      var row = target.Slice(y * stride, width);
      int side = left[_ORIGIN + y];
      for (var x = 0; x < row.Length; ++x) {
        var vertical = ((height - 1 - y) * top[_ORIGIN + x] + (y + 1) * bottom) << log2Width;
        var horizontal = ((width - 1 - x) * side + (x + 1) * right) << log2Height;
        row[x] = (ushort)((vertical + horizontal + size) >> (log2Width + log2Height + 1));
      }
    }
  }

  private static void _PredictDc(Span<ushort> target, int stride, int width, int height, ushort[] left, ushort[] top) {
    var count = width == height ? 2 * width : Math.Max(width, height);
    var sum = count >> 1;
    for (var i = 0; width >= height && i < width; ++i)
      sum += top[_ORIGIN + i];
    for (var i = 0; width <= height && i < height; ++i)
      sum += left[_ORIGIN + i];

    var value = (ushort)(sum >> H266Math.Log2(count));
    for (var y = 0; y < height; ++y)
      target.Slice(y * stride, width).Fill(value);
  }

  private void _PredictFromTop(
    Span<ushort> target, int stride, int width, int height, ushort[] left, ushort[] top,
    int component, int mode, int line, bool hasFilter, bool isWeighted, int scale) {
    var angle = _AngleOf(mode);
    var inverse = isWeighted ? _InverseAngleOf(angle) : 0;
    var maximum = this._sampleMaximum;
    for (var y = 0; y < height; ++y) {
      var position = (y + 1 + line) * angle;
      var fraction = position & 31;
      var source = top.AsSpan(_ORIGIN - 1 + (position >> 5), width + 4);
      var row = target.Slice(y * stride, width);
      if (fraction == 0 && (component != 0 || !hasFilter))
        source.Slice(1, width).CopyTo(row);
      else if (component == 0) {
        var filter = H266Tables.IntraFilters.Slice((hasFilter ? 128 : 0) + 4 * fraction, 4);
        int f0 = filter[0], f1 = filter[1], f2 = filter[2], f3 = filter[3];
        for (var x = 0; x < row.Length; ++x)
          row[x] = (ushort)H266Math.ClipSample((source[x] * f0 + source[x + 1] * f1 + source[x + 2] * f2 + source[x + 3] * f3 + 32) >> 6, maximum);
      } else
        for (var x = 0; x < row.Length; ++x)
          row[x] = (ushort)(((32 - fraction) * source[x + 1] + fraction * source[x + 2] + 16) >> 5);

      if (!isWeighted)
        continue;

      var sum = 256 + inverse;
      for (var x = 0; x < Math.Min(width, 3 << scale); ++x, sum += inverse) {
        int value = row[x];
        row[x] = (ushort)H266Math.ClipSample(value + (((left[_ORIGIN + y + (sum >> 9)] - value) * (32 >> ((2 * x) >> scale)) + 32) >> 6), maximum);
      }
    }
  }

  private void _PredictFromLeft(
    Span<ushort> target, int stride, int width, int height, ushort[] left, ushort[] top,
    int component, int mode, int line, bool hasFilter, bool isWeighted, int scale) {
    var angle = _AngleOf(mode);
    var inverse = isWeighted ? _InverseAngleOf(angle) : 0;
    var maximum = this._sampleMaximum;
    for (var x = 0; x < width; ++x) {
      var position = (x + 1 + line) * angle;
      var fraction = position & 31;
      var source = left.AsSpan(_ORIGIN - 1 + (position >> 5), height + 4);
      if (fraction == 0 && (component != 0 || !hasFilter))
        for (var y = 0; y < height; ++y)
          target[y * stride + x] = source[y + 1];
      else if (component == 0) {
        var filter = H266Tables.IntraFilters.Slice((hasFilter ? 128 : 0) + 4 * fraction, 4);
        int f0 = filter[0], f1 = filter[1], f2 = filter[2], f3 = filter[3];
        for (var y = 0; y < height; ++y)
          target[y * stride + x] = (ushort)H266Math.ClipSample((source[y] * f0 + source[y + 1] * f1 + source[y + 2] * f2 + source[y + 3] * f3 + 32) >> 6, maximum);
      } else
        for (var y = 0; y < height; ++y)
          target[y * stride + x] = (ushort)(((32 - fraction) * source[y + 1] + fraction * source[y + 2] + 16) >> 5);
    }

    if (!isWeighted)
      return;

    var sum = 256 + inverse;
    for (var y = 0; y < Math.Min(height, 3 << scale); ++y, sum += inverse) {
      var weight = 32 >> ((2 * y) >> scale);
      var row = target.Slice(y * stride, width);
      for (var x = 0; x < row.Length; ++x) {
        int value = row[x];
        row[x] = (ushort)H266Math.ClipSample(value + (((top[_ORIGIN + x + (sum >> 9)] - value) * weight + 32) >> 6), maximum);
      }
    }
  }

  /// <summary>Pulls samples near the edges towards those outside (clause 8.4.5.2.15).</summary>
  private void _WeightByPosition(Span<ushort> target, int stride, int width, int height, ushort[] left, ushort[] top, int mode, int scale) {
    var maximum = this._sampleMaximum;
    var columns = Math.Min(width, 3 << scale);
    var rows = Math.Min(height, 3 << scale);
    var isVertical = mode == H266IntraMode.Vertical;
    var isHorizontal = mode == H266IntraMode.Horizontal;
    for (var y = 0; y < height; ++y) {
      var weightTop = !isVertical && y < rows ? 32 >> ((2 * y) >> scale) : 0;
      var end = weightTop != 0 ? width : columns;
      if (isHorizontal && weightTop == 0)
        break;

      int side = left[_ORIGIN + y];
      var row = target.Slice(y * stride, end);
      for (var x = 0; x < row.Length; ++x) {
        int value = row[x];
        var weightLeft = !isHorizontal && x < columns ? 32 >> ((2 * x) >> scale) : 0;
        var (towardLeft, towardTop) = isVertical || isHorizontal
          ? (side - left[_ORIGIN - 1], top[_ORIGIN + x] - top[_ORIGIN - 1])
          : (side - value, top[_ORIGIN + x] - value);
        row[x] = (ushort)H266Math.ClipSample(value + ((weightLeft * towardLeft + weightTop * towardTop + 32) >> 6), maximum);
      }
    }
  }

  /// <summary>Matrix-based prediction (clauses 8.4.5.2.1 to 8.4.5.2.5).</summary>
  private void _PredictByMatrix(Span<ushort> target, int stride, int width, int height, ushort[] left, ushort[] top) {
    var info = this._matrixModes[this._CellOf(this._cu.X, this._cu.Y)];
    var isTransposed = (info & 2) != 0;
    var mode = info >> 2;
    var kind = _MatrixSize(width, height);
    var boundary = kind == 0 ? 2 : 4;
    var size = kind == 2 ? 8 : 4;
    var inputs = 2 * boundary - (kind == 2 ? 1 : 0);
    var matrix = (kind switch { 0 => H266Tables.MipMatrix4, 1 => H266Tables.MipMatrix8, _ => H266Tables.MipMatrix16 })
      [(mode * size * size * inputs)..];
    Span<int> reduced = stackalloc int[8];
    _Reduce(reduced.Slice(isTransposed ? boundary : 0, boundary), top.AsSpan(_ORIGIN, width));
    _Reduce(reduced.Slice(isTransposed ? 0 : boundary, boundary), left.AsSpan(_ORIGIN, height));
    var first = reduced[0];
    if (kind == 2)
      for (var i = 0; i < inputs; ++i)
        reduced[i] = reduced[i + 1] - first;
    else {
      reduced[0] = (1 << (this._bitDepth - 1)) - first;
      for (var i = 1; i < inputs; ++i)
        reduced[i] -= first;
    }

    var offset = 0;
    for (var i = 0; i < inputs; ++i)
      offset += reduced[i];

    offset = 32 - 32 * offset;
    var stepX = width / size;
    var stepY = height / size;
    var maximum = this._sampleMaximum;
    for (var y = 0; y < size; ++y)
    for (var x = 0; x < size; ++x) {
      var sum = offset;
      for (var i = 0; i < inputs; ++i)
        sum += reduced[i] * matrix[i];

      matrix = matrix[inputs..];
      var (column, row) = isTransposed ? (y, x) : (x, y);
      target[((row + 1) * stepY - 1) * stride + (column + 1) * stepX - 1] = (ushort)H266Math.ClipSample((sum >> 6) + first, maximum);
    }

    // The samples between are interpolated, first along the rows that have some.
    if (stepX > 1)
      for (var y = stepY - 1; y < height; y += stepY) {
        int before = left[_ORIGIN + y];
        for (var x = 0; x < width; x += stepX) {
          int after = target[y * stride + x + stepX - 1];
          for (var i = 1; i < stepX; ++i)
            target[y * stride + x + i - 1] = (ushort)(((stepX - i) * before + i * after + (stepX >> 1)) / stepX);

          before = after;
        }
      }

    if (stepY <= 1)
      return;

    for (var x = 0; x < width; ++x) {
      int before = top[_ORIGIN + x];
      for (var y = 0; y < height; y += stepY) {
        int after = target[(y + stepY - 1) * stride + x];
        for (var i = 1; i < stepY; ++i)
          target[(y + i - 1) * stride + x] = (ushort)(((stepY - i) * before + i * after + (stepY >> 1)) / stepY);

        before = after;
      }
    }

    return;

    static void _Reduce(Span<int> target, ReadOnlySpan<ushort> source) {
      var step = source.Length / target.Length;
      for (var i = 0; i < target.Length; ++i) {
        var sum = step >> 1;
        foreach (var sample in source.Slice(i * step, step))
          sum += sample;

        target[i] = sum / step;
      }
    }
  }

  // ---- Prediction of chroma from luma (clause 8.4.5.2.14) ----

  private void _PredictFromLuma(int lumaX, int lumaY, int lumaWidth, int lumaHeight) {
    this._FindAvailability(lumaX, lumaY, lumaWidth, lumaHeight);
    var hasTop = this._TopAvailable(lumaX, lumaY, 1, 0) > 0;
    var hasLeft = this._LeftAvailable(lumaX, lumaY, 1, 0) > 0;
    var x = lumaX >> this._shiftX;
    var y = lumaY >> this._shiftY;
    var width = lumaWidth >> this._shiftX;
    var height = lumaHeight >> this._shiftY;
    Span<int> luma = stackalloc int[4];
    Span<int> places = stackalloc int[4];
    var count = this._SelectSamples(lumaX, lumaY, x, y, width, height, hasLeft, hasTop, luma, places);
    if (count > 0)
      this._ReduceLuma(lumaX, lumaY, width, height, hasLeft, hasTop);

    var stride = this._picture.Widths[1];
    for (var component = 1; component < 3; ++component) {
      var plane = this._picture.Planes[component];
      var (factor, offset, shift) = count > 0 ? _FitLine(luma, places, plane, count) : (0, 1 << (this._bitDepth - 1), 0);
      for (var row = 0; row < height; ++row) {
        var target = plane.AsSpan((y + row) * stride + x, width);
        for (var i = 0; i < target.Length; ++i)
          target[i] = (ushort)H266Math.ClipSample(((this._reducedLuma[row * width + i] * factor) >> shift) + offset, this._sampleMaximum);
      }
    }
  }

  /// <summary>Chooses up to four places around the block and finds the luma there.</summary>
  private int _SelectSamples(int lumaX, int lumaY, int x, int y, int width, int height, bool hasLeft, bool hasTop, Span<int> luma, Span<int> places) {
    var mode = this._cu.ChromaMode;
    int above, beside;
    if (mode == H266IntraMode.CrossComponent) {
      above = hasTop ? width : 0;
      beside = hasLeft ? height : 0;
    } else {
      above = hasTop && mode == H266IntraMode.CrossComponentTop ? this._TopAvailable(x, y, width + Math.Min(width, height), 1) : 0;
      beside = hasLeft && mode == H266IntraMode.CrossComponentLeft ? this._LeftAvailable(x, y, height + Math.Min(width, height), 1) : 0;
    }

    var isOneSided = !hasTop || !hasLeft || mode != H266IntraMode.CrossComponent ? 1 : 0;
    var stride = this._picture.Widths[1];
    var count = 0;
    for (var side = 0; side < 2; ++side) {
      var available = side == 0 ? above : beside;
      var start = available >> (2 + isOneSided);
      var step = Math.Max(1, available >> (1 + isOneSided));
      for (var i = 0; i < Math.Min(available, 2 + 2 * isOneSided); ++i, ++count) {
        var place = start + i * step;
        luma[count] = side == 0
          ? this._LumaAbove(lumaX, lumaY, place << this._shiftX, hasLeft)
          : this._LumaBeside(lumaX, lumaY, place << this._shiftY, hasTop);
        places[count] = side == 0 ? (y - 1) * stride + x + place : (y + place) * stride + x - 1;
      }
    }

    return count;
  }

  private int _LumaAbove(int x0, int y0, int x, bool hasLeft) {
    var plane = this._picture.Planes[0];
    var stride = this._picture.Widths[0];
    if (this._shiftX == 0)
      return plane[(y0 - 1) * stride + x0 + x];

    var before = x > 0 || hasLeft ? 1 : 0;
    if (this._shiftY == 0 || (y0 & this._ctbMask) == 0) {
      var at = (y0 - 1) * stride + x0 + x;
      return (plane[at - before] + 2 * plane[at] + plane[at + 1] + 2) >> 2;
    } else {
      var at = (y0 - 2) * stride + x0 + x;
      return this._sps.IsChromaVerticallyCollocated
        ? (plane[at - stride] + plane[at - before] + 4 * plane[at] + plane[at + 1] + plane[at + stride] + 4) >> 3
        : (plane[at - before] + plane[at + stride - before] + 2 * (plane[at] + plane[at + stride]) + plane[at + 1] + plane[at + stride + 1] + 4) >> 3;
    }
  }

  private int _LumaBeside(int x0, int y0, int y, bool hasTop) {
    var plane = this._picture.Planes[0];
    var stride = this._picture.Widths[0];
    if (this._shiftX == 0)
      return plane[(y0 + y) * stride + x0 - 1];

    var at = (y0 + y) * stride + x0 - 2;
    if (this._shiftY == 0)
      return (plane[at - 1] + 2 * plane[at] + plane[at + 1] + 2) >> 2;

    return this._sps.IsChromaVerticallyCollocated
      ? (plane[y > 0 || hasTop ? at - stride : at] + plane[at - 1] + 4 * plane[at] + plane[at + 1] + plane[at + stride] + 4) >> 3
      : (plane[at - 1] + plane[at + stride - 1] + 2 * (plane[at] + plane[at + stride]) + plane[at + 1] + plane[at + stride + 1] + 4) >> 3;
  }

  /// <summary>Brings the luma of the block to the size of its chroma.</summary>
  private void _ReduceLuma(int x0, int y0, int width, int height, bool hasLeft, bool hasTop) {
    var plane = this._picture.Planes[0];
    var stride = this._picture.Widths[0];
    var target = this._reducedLuma;
    for (var y = 0; y < height; ++y) {
      var at = (y0 + (y << this._shiftY)) * stride + x0;
      if (this._shiftX == 0) {
        plane.AsSpan(at, width).CopyTo(target.AsSpan(y * width));
        continue;
      }

      var above = y > 0 || hasTop ? stride : 0;
      for (var x = 0; x < width; ++x, at += 2) {
        var before = x > 0 || hasLeft ? 1 : 0;
        target[y * width + x] = (ushort)(this._shiftY == 0
          ? (plane[at - before] + 2 * plane[at] + plane[at + 1] + 2) >> 2
          : this._sps.IsChromaVerticallyCollocated
            ? (plane[at - above] + plane[at - before] + 4 * plane[at] + plane[at + 1] + plane[at + stride] + 4) >> 3
            : (plane[at - before] + plane[at + stride - before] + 2 * (plane[at] + plane[at + stride]) + plane[at + 1] + plane[at + stride + 1] + 4) >> 3);
      }
    }
  }

  /// <summary>The line through the two lower and the two higher of the chosen samples.</summary>
  private static (int Factor, int Offset, int Shift) _FitLine(ReadOnlySpan<int> luma, ReadOnlySpan<int> places, ushort[] plane, int count) {
    Span<int> from = [0, 1, 2, 3];
    if (count == 2)
      (from[0], from[1], from[2], from[3]) = (1, 0, 1, 0);

    var (low0, low1, high0, high1) = (from[0], from[2], from[1], from[3]);
    if (luma[low0] > luma[low1])
      (low0, low1) = (low1, low0);
    if (luma[high0] > luma[high1])
      (high0, high1) = (high1, high0);
    if (luma[low0] > luma[high1])
      (low0, low1, high0, high1) = (high0, high1, low0, low1);
    if (luma[low1] > luma[high0])
      (low1, high0) = (high0, low1);

    var minimum = (luma[low0] + luma[low1] + 1) >> 1;
    var range = ((luma[high0] + luma[high1] + 1) >> 1) - minimum;
    var chromaMinimum = (plane[places[low0]] + plane[places[low1]] + 1) >> 1;
    if (range == 0)
      return (0, chromaMinimum, 0);

    ReadOnlySpan<byte> significands = [0, 7, 6, 5, 5, 4, 4, 3, 3, 2, 2, 1, 1, 1, 1, 0];
    var chromaRange = ((plane[places[high0]] + plane[places[high1]] + 1) >> 1) - chromaMinimum;
    var x = H266Math.Log2(range);
    var fraction = ((range << 4) >> x) & 15;
    if (fraction != 0)
      ++x;

    var y = chromaRange != 0 ? H266Math.Log2(Math.Abs(chromaRange)) + 1 : 0;
    var factor = (chromaRange * (significands[fraction] | 8) + ((1 << y) >> 1)) >> y;
    var shift = 3 + x - y;
    if (shift < 1) {
      factor = 15 * H266Math.Sign(factor);
      shift = 1;
    }

    return (factor, chromaMinimum - ((factor * minimum) >> shift), shift);
  }
}
