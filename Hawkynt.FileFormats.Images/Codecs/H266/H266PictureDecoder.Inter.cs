using System;

namespace FileFormat.Codecs.H266;

/// <summary>Inter prediction (clauses 8.5.3, 8.5.6 and 8.5.7).</summary>
internal sealed partial class H266PictureDecoder {

  // Predictions keep a border of one sample, which the refinements look at.
  private const int _PREDICTION_STRIDE = 130;
  private const int _PREDICTION_ORIGIN = _PREDICTION_STRIDE + 1;
  private const int _FETCH_STRIDE = 320;

  private readonly int[][] _predictions = [new int[_PREDICTION_STRIDE * 130], new int[_PREDICTION_STRIDE * 130]];
  private readonly ushort[] _fetched = new ushort[_FETCH_STRIDE * _FETCH_STRIDE];
  private readonly int[] _filteredRows = new int[_FETCH_STRIDE * 136];
  private readonly int[] _wideRow = new int[_FETCH_STRIDE];
  private readonly ushort[] _interSamples = new ushort[64 * 64];
  private readonly int[] _gradientsX = new int[2 * 256];
  private readonly int[] _gradientsY = new int[2 * 256];
  private readonly int[] _costs = new int[25];

  private int _FineShift => Math.Max(2, 14 - this._bitDepth);

  private void _PredictInter() {
    var cu = this._cu;
    if (cu.IsGeometric)
      this._PredictGeometric();
    else if (cu.IsAffine)
      this._PredictAffineBlock();
    else {
      var width = cu.Width / cu.PartsX;
      var height = cu.Height / cu.PartsY;
      for (var y = cu.Y; y < cu.Y + cu.Height; y += height)
      for (var x = cu.X; x < cu.X + cu.Width; x += width) {
        var motion = this._MotionAt(x, y);
        var original = motion;
        var hasOpticalFlow = cu.HasOpticalFlow;
        if (cu.HasRefinedVectors) {
          hasOpticalFlow &= this._RefineVectors(ref motion, x, y, width, height);
          for (var row = (y + 7) & ~7; row < y + height; row += 8)
          for (var column = (x + 7) & ~7; column < x + width; column += 8)
            this._KeepMotion(column, row, motion);
        }

        for (var component = 0; component < this._chromaCount; ++component)
          this._PredictPart(motion, original, x, y, width, height, component, hasOpticalFlow && component == 0);
      }
    }

    if (cu.IsCombined)
      this._CombineWithIntra();
    else if (this._slice.HasLumaMapping)
      this._MapLuma(this._picture.Planes[0].AsSpan(cu.Y * this._picture.Widths[0] + cu.X), this._picture.Widths[0], cu.Width, cu.Height);
  }

  private void _MapLuma(Span<ushort> samples, int stride, int width, int height) {
    var table = this._lumaMapping!.Forward;
    for (var y = 0; y < height; ++y)
      foreach (ref var sample in samples.Slice(y * stride, width))
        sample = table[sample];
  }

  /// <summary>Predicts a rectangle that has one motion.</summary>
  private void _PredictPart(
    in H266Motion motion, in H266Motion original, int x0, int y0, int lumaWidth, int lumaHeight, int component, bool hasOpticalFlow) {
    var shiftX = this._ShiftX(component);
    var shiftY = this._ShiftY(component);
    var x = x0 >> shiftX;
    var y = y0 >> shiftY;
    var width = lumaWidth >> shiftX;
    var height = lumaHeight >> shiftY;
    var kind = component == 0 && motion.IsHalfPel ? 1 : 0;
    for (var list = 0; list < 2; ++list)
      if ((motion.Prediction & (1 << list)) != 0)
        this._Interpolate(
          this._predictions[list], this._references[list][motion.Reference[list]], motion.Vector[list], original.Vector[list],
          x, y, width, height, component, kind, hasOpticalFlow);

    var target = this._picture.Planes[component].AsSpan(y * this._picture.Widths[component] + x);
    if (hasOpticalFlow)
      this._FollowOpticalFlow(target, this._picture.Widths[component], width, height);
    else
      this._Average(target, this._picture.Widths[component], width, height, motion, component);
  }

  // ---- Interpolation (clause 8.5.6.3) ----

  /// <summary>The samples of a reference picture, continued beyond its edges.</summary>
  /// <param name="bounds">What a refined vector may read: the area its unrefined one needs.</param>
  private (ushort[] Samples, int Offset, int Stride) _Fetch(
    H266Picture picture, int component, int x, int y, int width, int height, bool canWrap, (int Left, int Top, int Right, int Bottom)? bounds) {
    var plane = picture.Planes[component];
    var stride = picture.Widths[component];
    var (left, top, right, bottom) = (0, 0, stride, picture.Heights[component]);
    var sps = picture.Sps;
    var subpicture = this._slice.Subpicture;
    if (sps.HasSubpictures && subpicture < sps.SubpictureLeft.Length && sps.IsSubpictureTreatedAsPicture[subpicture]) {
      var log2X = sps.CtbLog2 - this._ShiftX(component);
      var log2Y = sps.CtbLog2 - this._ShiftY(component);
      left = Math.Min(sps.SubpictureLeft[subpicture] << log2X, right - 1);
      top = Math.Min(sps.SubpictureTop[subpicture] << log2Y, bottom - 1);
      right = Math.Min(right, left + (sps.SubpictureWidth[subpicture] << log2X));
      bottom = Math.Min(bottom, top + (sps.SubpictureHeight[subpicture] << log2Y));
    }

    var wrap = canWrap ? this._pps.WraparoundOffset >> this._ShiftX(component) : 0;
    if (bounds == null && x >= left && y >= top && x + width <= right && y + height <= bottom)
      return (plane, y * stride + x, stride);

    var box = bounds ?? (x, y, x + width, y + height);
    Span<int> columns = stackalloc int[width];
    for (var i = 0; i < width; ++i) {
      var column = H266Math.Clip(x + i, box.Left, box.Right - 1);
      if (wrap != 0)
        column = column < 0 ? column + wrap : column >= stride ? column - wrap : column;

      columns[i] = H266Math.Clip(column, left, right - 1);
    }

    var target = this._fetched;
    for (var i = 0; i < height; ++i) {
      var row = plane.AsSpan(H266Math.Clip(H266Math.Clip(y + i, box.Top, box.Bottom - 1), top, bottom - 1) * stride, stride);
      var line = target.AsSpan(i * _FETCH_STRIDE, width);
      for (var j = 0; j < line.Length; ++j)
        line[j] = row[columns[j]];
    }

    return (target, 0, _FETCH_STRIDE);
  }

  private static ReadOnlySpan<sbyte> _Filter(int component, int kind, int fraction)
    => component == 0
      ? H266Tables.LumaFilters.Slice((kind * 16 + fraction) * 8, 8)
      : H266Tables.ChromaFilters.Slice((kind * 32 + fraction) * 4, 4);

  /// <summary>Interpolates one component of a rectangle, given in samples of that component.</summary>
  private void _Interpolate(
    int[] target, H266Reference reference, H266Vector vector, H266Vector original, int x, int y, int width, int height,
    int component, int kind, bool hasBorder) {
    if (reference.IsScaled) {
      this._InterpolateScaled(target, reference, vector, x, y, width, height, component, kind);
      return;
    }

    var shiftX = this._ShiftX(component);
    var shiftY = this._ShiftY(component);
    var isLuma = component == 0;
    var fractionX = (vector.X & ((16 << shiftX) - 1)) << (isLuma ? 0 : 1 - shiftX);
    var fractionY = (vector.Y & ((16 << shiftY) - 1)) << (isLuma ? 0 : 1 - shiftY);
    var before = isLuma ? 3 : 1;
    var taps = isLuma ? 8 : 4;
    var fromX = x + (vector.X >> (4 + shiftX)) - before;
    var fromY = y + (vector.Y >> (4 + shiftY)) - before;
    (int, int, int, int)? bounds = null;
    if (original != vector) {
      var left = x + (original.X >> (4 + shiftX)) - before;
      var top = y + (original.Y >> (4 + shiftY)) - before;
      bounds = (left, top, left + width + taps - 1, top + height + taps - 1);
    }

    var (samples, offset, stride) = this._Fetch(
      reference.Picture, component, fromX, fromY, width + taps - 1, height + taps - 1, this._pps.WraparoundOffset > 0, bounds);
    this._Filter2D(
      target, samples, offset, stride, width, height, before, taps,
      fractionX == 0 ? default : _Filter(component, kind, fractionX), fractionY == 0 ? default : _Filter(component, kind, fractionY));
    if (!hasBorder)
      return;

    // The border comes from the nearest whole samples (clause 8.5.6.3.3).
    var shift = this._FineShift;
    var at = offset + (before + (fractionY >> 3) - 1) * stride + before + (fractionX >> 3) - 1;
    var place = 0;
    for (var row = 0; row < height + 2; ++row, at += stride, place += _PREDICTION_STRIDE)
      if (row == 0 || row == height + 1)
        for (var i = 0; i < width + 2; ++i)
          target[place + i] = samples[at + i] << shift;
      else {
        target[place] = samples[at] << shift;
        target[place + width + 1] = samples[at + width + 1] << shift;
      }
  }

  private void _Filter2D(
    int[] target, ushort[] samples, int offset, int stride, int width, int height, int before, int taps,
    ReadOnlySpan<sbyte> horizontal, ReadOnlySpan<sbyte> vertical) {
    var firstShift = Math.Min(4, this._bitDepth - 8);
    if (horizontal.IsEmpty && vertical.IsEmpty) {
      var shift = this._FineShift;
      for (var y = 0; y < height; ++y) {
        var row = target.AsSpan(_PREDICTION_ORIGIN + y * _PREDICTION_STRIDE, width);
        H266Math.Widen(samples.AsSpan(offset + (y + before) * stride + before, width), row);
        foreach (ref var value in row)
          value <<= shift;
      }

      return;
    }

    if (vertical.IsEmpty) {
      for (var y = 0; y < height; ++y)
        _FilterRow(samples.AsSpan(offset + (y + before) * stride, width + taps - 1), target.AsSpan(_PREDICTION_ORIGIN + y * _PREDICTION_STRIDE, width), horizontal);

      return;
    }

    var rows = this._filteredRows;
    for (var y = 0; y < height + taps - 1; ++y)
      if (horizontal.IsEmpty)
        H266Math.Widen(samples.AsSpan(offset + y * stride + before, width), rows.AsSpan(y * _PREDICTION_STRIDE, width));
      else
        _FilterRow(samples.AsSpan(offset + y * stride, width + taps - 1), rows.AsSpan(y * _PREDICTION_STRIDE, width), horizontal);

    var lastShift = horizontal.IsEmpty ? firstShift : 6;
    for (var y = 0; y < height; ++y) {
      var row = target.AsSpan(_PREDICTION_ORIGIN + y * _PREDICTION_STRIDE, width);
      row.Clear();
      for (var i = 0; i < taps; ++i)
        if (vertical[i] != 0)
          H266Math.AddScaled(row, rows.AsSpan((y + i) * _PREDICTION_STRIDE, width), vertical[i]);

      foreach (ref var value in row)
        value >>= lastShift;
    }

    return;

    void _FilterRow(ReadOnlySpan<ushort> source, Span<int> row, ReadOnlySpan<sbyte> filter) {
      var wide = this._wideRow.AsSpan(0, source.Length);
      H266Math.Widen(source, wide);
      row.Clear();
      for (var i = 0; i < filter.Length; ++i)
        if (filter[i] != 0)
          H266Math.AddScaled(row, wide.Slice(i, row.Length), filter[i]);

      foreach (ref var value in row)
        value >>= firstShift;
    }
  }

  /// <summary>Interpolates from a picture of another size (clauses 8.5.6.3.1 to 8.5.6.3.4).</summary>
  private void _InterpolateScaled(
    int[] target, H266Reference reference, H266Vector vector, int x, int y, int width, int height, int component, int kind) {
    var picture = reference.Picture;
    var isLuma = component == 0;
    var (startX, stepX) = _Position(
      x, vector.X, reference.ScaleX, this._ShiftX(component), this._pps.Scaling.Left, picture.Pps.Scaling.Left, this._sps.IsChromaHorizontallyCollocated);
    var (startY, stepY) = _Position(
      y, vector.Y, reference.ScaleY, this._ShiftY(component), this._pps.Scaling.Top, picture.Pps.Scaling.Top, this._sps.IsChromaVerticallyCollocated);
    var before = isLuma ? 3 : 1;
    var taps = isLuma ? 8 : 4;
    var fromX = startX >> 10;
    var fromY = startY >> 10;
    var columns = ((startX + (width - 1) * stepX) >> 10) - fromX + 1;
    var rows = ((startY + (height - 1) * stepY) >> 10) - fromY + 1;
    var (samples, offset, stride) = this._Fetch(
      picture, component, fromX - before, fromY - before, columns + taps - 1, rows + taps - 1, false, null);
    var firstShift = Math.Min(4, this._bitDepth - 8);
    var fractionShift = isLuma ? 6 : 5;
    var fractionMask = isLuma ? 15 : 31;
    var kindX = _Kind(reference.ScaleX);
    var kindY = _Kind(reference.ScaleY);
    var middle = this._filteredRows;
    for (var j = 0; j < rows + taps - 1; ++j) {
      var source = samples.AsSpan(offset + j * stride, columns + taps - 1);
      for (var i = 0; i < width; ++i) {
        var position = startX + i * stepX;
        var filter = _Filter(component, kindX, (position >> fractionShift) & fractionMask);
        var window = source.Slice((position >> 10) - fromX, filter.Length);
        var sum = 0;
        for (var k = 0; k < filter.Length; ++k)
          sum += window[k] * filter[k];

        middle[j * _PREDICTION_STRIDE + i] = sum >> firstShift;
      }
    }

    for (var j = 0; j < height; ++j) {
      var position = startY + j * stepY;
      var filter = _Filter(component, kindY, (position >> fractionShift) & fractionMask);
      var row = target.AsSpan(_PREDICTION_ORIGIN + j * _PREDICTION_STRIDE, width);
      row.Clear();
      for (var k = 0; k < filter.Length; ++k)
        H266Math.AddScaled(row, middle.AsSpan(((position >> 10) - fromY + k) * _PREDICTION_STRIDE, width), filter[k]);

      foreach (ref var value in row)
        value >>= 6;
    }

    return;

    (int Start, int Step) _Position(int place, int motion, int scale, int shift, int window, int referenceWindow, bool isCollocated) {
      var offset = isLuma || isCollocated ? 0 : 8 * (scale - (1 << 14));
      var position = (((long)place << (4 + shift)) - 16 * window + motion) * scale + offset;
      var rounded = (Math.Abs(position) + (128 << shift)) >> (8 + shift);
      return ((int)((position < 0 ? -rounded : rounded) + ((long)referenceWindow << (10 - shift)) + (isLuma ? 32 : 16)), (scale + 8) >> 4);
    }

    int _Kind(int scale) {
      var size = scale > 28672 ? 2 : scale > 20480 ? 1 : 0;
      if (!isLuma)
        return size;

      return kind >= 4 ? 4 + size : size > 0 ? 1 + size : scale == 1 << 14 ? kind : 0;
    }
  }

  // ---- Weighted sums (clauses 8.5.6.6.2 and 8.5.6.6.3) ----

  private void _Average(Span<ushort> target, int stride, int width, int height, in H266Motion motion, int component) {
    var weights = this._slice.Weights;
    var maximum = this._sampleMaximum;
    var fine = this._FineShift;
    var isWeighted = this._slice.Type == H266SliceType.P ? this._pps.HasWeightedPrediction : this._pps.HasWeightedBiprediction;
    if (motion.Prediction != H266Prediction.Both) {
      var list = motion.Prediction - 1;
      var source = this._predictions[list];
      var (weight, offset, shift) = (1, 0, fine);
      if (isWeighted) {
        weight = weights.Weight(list, motion.Reference[list], component);
        offset = weights.Offset(list, motion.Reference[list], component) << (this._bitDepth - 8);
        shift += weights.Shifts[component == 0 ? 0 : 1];
      }

      var half = 1 << (shift - 1);
      for (var y = 0; y < height; ++y) {
        var from = source.AsSpan(_PREDICTION_ORIGIN + y * _PREDICTION_STRIDE, width);
        var row = target.Slice(y * stride, width);
        for (var x = 0; x < row.Length; ++x)
          row[x] = (ushort)H266Math.ClipSample(((from[x] * weight + half) >> shift) + offset, maximum);
      }

      return;
    }

    var (first, second, sum, total) = (1, 1, 1, fine + 1);
    if (motion.Weight != 0) {
      if (!this._cu.IsCombined) {
        second = _BI_WEIGHTS[motion.Weight];
        first = 8 - second;
        total += 2;
      }
    } else if (isWeighted && !this._cu.HasRefinedVectors) {
      first = weights.Weight(0, motion.Reference[0], component);
      second = weights.Weight(1, motion.Reference[1], component);
      sum += (weights.Offset(0, motion.Reference[0], component) + weights.Offset(1, motion.Reference[1], component)) << (this._bitDepth - 8);
      total += weights.Shifts[component == 0 ? 0 : 1];
    }

    sum <<= total - 1;
    for (var y = 0; y < height; ++y) {
      var a = this._predictions[0].AsSpan(_PREDICTION_ORIGIN + y * _PREDICTION_STRIDE, width);
      var b = this._predictions[1].AsSpan(_PREDICTION_ORIGIN + y * _PREDICTION_STRIDE, width);
      var row = target.Slice(y * stride, width);
      for (var x = 0; x < row.Length; ++x)
        row[x] = (ushort)H266Math.ClipSample((a[x] * first + b[x] * second + sum) >> total, maximum);
    }
  }

  // ---- Affine blocks (clauses 8.5.5.9 and 8.5.6.4) ----

  private void _PredictAffineBlock() {
    var cu = this._cu;
    for (var y = cu.Y; y < cu.Y + cu.Height; y += 4)
    for (var x = cu.X; x < cu.X + cu.Width; x += 4) {
      ref readonly var motion = ref this._MotionAt(x, y);
      for (var list = 0; list < 2; ++list) {
        if ((motion.Prediction & (1 << list)) == 0)
          continue;

        this._Interpolate(
          this._predictions[list], this._references[list][motion.Reference[list]], motion.Vector[list], motion.Vector[list],
          x, y, 4, 4, 0, 4, cu.HasRefinement[list]);
        if (cu.HasRefinement[list])
          this._RefineSamples(list);
      }

      this._Average(this._picture.Planes[0].AsSpan(y * this._picture.Widths[0] + x), this._picture.Widths[0], 4, 4, motion, 0);
    }

    for (var component = 1; component < this._chromaCount; ++component)
    for (var y = cu.Y; y < cu.Y + cu.Height; y += 4 << this._shiftY)
    for (var x = cu.X; x < cu.X + cu.Width; x += 4 << this._shiftX) {
      var motion = this._MotionAt(x, y);
      ref readonly var other = ref this._MotionAt(x + 4 * this._shiftX, y + 4 * this._shiftY);
      for (var list = 0; list < 2; ++list)
        motion.Vector[list] = (motion.Vector[list] + other.Vector[list]).Rounded(0, 1);

      this._PredictPart(motion, motion, x, y, 4 << this._shiftX, 4 << this._shiftY, component, false);
    }
  }

  /// <summary>Corrects a 4x4 block by its gradients, the vectors within it differing.</summary>
  private void _RefineSamples(int list) {
    var samples = this._predictions[list];
    var limit = 1 << Math.Max(13, this._bitDepth + 1);
    Span<int> differences = stackalloc int[16];
    for (var i = 0; i < 16; ++i) {
      var at = _PREDICTION_ORIGIN + (i >> 2) * _PREDICTION_STRIDE + (i & 3);
      var gradientX = (samples[at + 1] >> 6) - (samples[at - 1] >> 6);
      var gradientY = (samples[at + _PREDICTION_STRIDE] >> 6) - (samples[at - _PREDICTION_STRIDE] >> 6);
      differences[i] = H266Math.Clip(gradientX * this._cu.RefinementX[list][i] + gradientY * this._cu.RefinementY[list][i], -limit, limit - 1);
    }

    for (var i = 0; i < 16; ++i)
      samples[_PREDICTION_ORIGIN + (i >> 2) * _PREDICTION_STRIDE + (i & 3)] += differences[i];
  }

  // ---- Bi-directional optical flow (clause 8.5.6.5) ----

  private void _FollowOpticalFlow(Span<ushort> target, int stride, int width, int height) {
    var first = this._predictions[0];
    var second = this._predictions[1];
    for (var list = 0; list < 2; ++list) {
      var samples = this._predictions[list];
      for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = _PREDICTION_ORIGIN + y * _PREDICTION_STRIDE + x;
        var to = 256 * list + 16 * y + x;
        this._gradientsX[to] = (samples[at + 1] >> 6) - (samples[at - 1] >> 6);
        this._gradientsY[to] = (samples[at + _PREDICTION_STRIDE] >> 6) - (samples[at - _PREDICTION_STRIDE] >> 6);
      }
    }

    var shift = Math.Max(3, 15 - this._bitDepth);
    for (var y0 = 0; y0 < height; y0 += 4)
    for (var x0 = 0; x0 < width; x0 += 4) {
      int sumXX = 0, sumYY = 0, sumXY = 0, sumXD = 0, sumYD = 0;
      for (var j = -1; j < 5; ++j) {
        var y = H266Math.Clip(y0 + j, 0, height - 1);
        for (var i = -1; i < 5; ++i) {
          var x = H266Math.Clip(x0 + i, 0, width - 1);
          var at = _PREDICTION_ORIGIN + y * _PREDICTION_STRIDE + x;
          var from = 16 * y + x;
          var difference = (first[at] >> 4) - (second[at] >> 4);
          var gradientX = (this._gradientsX[from] + this._gradientsX[from + 256]) >> 1;
          var gradientY = (this._gradientsY[from] + this._gradientsY[from + 256]) >> 1;
          var signX = H266Math.Sign(gradientX);
          var signY = H266Math.Sign(gradientY);
          sumXX += Math.Abs(gradientX);
          sumYY += Math.Abs(gradientY);
          sumXY += signY * gradientX;
          sumXD -= signX * difference;
          sumYD -= signY * difference;
        }
      }

      var flowX = sumXX > 0 ? H266Math.Clip((sumXD * 4) >> H266Math.Log2(sumXX), -15, 15) : 0;
      var flowY = sumYY > 0 ? H266Math.Clip((sumYD * 4 - ((flowX * sumXY) >> 1)) >> H266Math.Log2(sumYY), -15, 15) : 0;
      for (var y = y0; y < y0 + 4; ++y)
      for (var x = x0; x < x0 + 4; ++x) {
        var at = _PREDICTION_ORIGIN + y * _PREDICTION_STRIDE + x;
        var from = 16 * y + x;
        var correction = flowX * (this._gradientsX[from] - this._gradientsX[from + 256]) + flowY * (this._gradientsY[from] - this._gradientsY[from + 256]);
        target[y * stride + x] = (ushort)H266Math.ClipSample((first[at] + second[at] + correction + (1 << (shift - 1))) >> shift, this._sampleMaximum);
      }
    }
  }

  // ---- Refinement of vectors by the decoder (clause 8.5.3) ----

  /// <returns>Whether optical flow is still worth following.</returns>
  private bool _RefineVectors(ref H266Motion motion, int x, int y, int width, int height) {
    for (var list = 0; list < 2; ++list)
      this._InterpolateCoarsely(
        this._predictions[list], this._references[list][motion.Reference[list]].Picture, motion.Vector[list], x - 2, y - 2, width + 4, height + 4);

    var costs = this._costs;
    var best = this._Cost(2, 2, width, height);
    best -= best >> 2;
    costs[12] = best;
    if (best >= width * height) {
      var index = 12;
      for (var i = 0; i < 25; ++i) {
        if (i == 12)
          continue;

        costs[i] = this._Cost(i % 5, i / 5, width, height);
        if (costs[i] >= best)
          continue;

        best = costs[i];
        index = i;
      }

      var (row, column) = Math.DivRem(index, 5);
      var offset = new H266Vector((column - 2) * 16, (row - 2) * 16);
      if (column is > 0 and < 4 && row is > 0 and < 4)
        offset += new H266Vector(
          _FindMinimum(costs[index - 1], costs[index], costs[index + 1]), _FindMinimum(costs[index - 5], costs[index], costs[index + 5]));

      motion.Vector[0] = (motion.Vector[0] + offset).Clipped();
      motion.Vector[1] = (motion.Vector[1] - offset).Clipped();
    }

    return best >= 2 * width * height;

    // The lowest point of the parabola through three costs (clause 8.5.3.5).
    static int _FindMinimum(int before, int centre, int after) {
      var divisor = (before + after - 2 * centre) << 3;
      if (divisor == 0)
        return 0;
      if (before == centre)
        return -8;
      if (after == centre)
        return 8;

      var rest = (before - after) << 4;
      var isNegative = rest < 0;
      rest = Math.Abs(rest);
      var quotient = 0;
      for (var i = 0; i < 3; ++i, divisor >>= 1) {
        quotient <<= 1;
        if (rest < divisor)
          continue;

        rest -= divisor;
        ++quotient;
      }

      return isNegative ? -quotient : quotient;
    }
  }

  private int _Cost(int x, int y, int width, int height) {
    var sum = 0;
    for (var row = 0; row < height; row += 2) {
      var first = this._predictions[0].AsSpan((y + row) * _PREDICTION_STRIDE + x, width);
      var second = this._predictions[1].AsSpan((4 - y + row) * _PREDICTION_STRIDE + 4 - x, width);
      for (var i = 0; i < first.Length; ++i)
        sum += Math.Abs(first[i] - second[i]);
    }

    return sum;
  }

  /// <summary>Interpolates with two taps and ten bits (clause 8.5.3.2.2).</summary>
  private void _InterpolateCoarsely(int[] target, H266Picture picture, H266Vector vector, int x, int y, int width, int height) {
    var (samples, offset, stride) = this._Fetch(
      picture, 0, x + (vector.X >> 4), y + (vector.Y >> 4), width + 1, height + 1, this._pps.WraparoundOffset > 0, null);
    var fractionX = vector.X & 15;
    var fractionY = vector.Y & 15;
    var shift = this._bitDepth - 6;
    var half = 1 << (shift - 1);
    var above = this._wideRow.AsSpan(0, width);
    for (var row = 0; row < height + (fractionY != 0 && fractionX != 0 ? 1 : 0); ++row) {
      var source = samples.AsSpan(offset + row * stride, width + 1);
      if (fractionX == 0 && fractionY == 0) {
        var line = target.AsSpan(row * _PREDICTION_STRIDE, width);
        for (var i = 0; i < line.Length; ++i)
          line[i] = this._bitDepth <= 10 ? source[i] << (10 - this._bitDepth) : (source[i] + (1 << (this._bitDepth - 11))) >> (this._bitDepth - 10);
      } else if (fractionY == 0) {
        var line = target.AsSpan(row * _PREDICTION_STRIDE, width);
        for (var i = 0; i < line.Length; ++i)
          line[i] = ((16 - fractionX) * source[i] + fractionX * source[i + 1] + half) >> shift;
      } else if (fractionX == 0) {
        var below = samples.AsSpan(offset + (row + 1) * stride, width);
        var line = target.AsSpan(row * _PREDICTION_STRIDE, width);
        for (var i = 0; i < line.Length; ++i)
          line[i] = ((16 - fractionY) * source[i] + fractionY * below[i] + half) >> shift;
      } else
        for (var i = 0; i < width; ++i) {
          var value = ((16 - fractionX) * source[i] + fractionX * source[i + 1] + half) >> shift;
          if (row > 0)
            target[(row - 1) * _PREDICTION_STRIDE + i] = ((16 - fractionY) * above[i] + fractionY * value + 8) >> 4;

          above[i] = value;
        }
    }
  }

  // ---- Geometric partitions (clause 8.5.7) ----

  private void _PredictGeometric() {
    var cu = this._cu;
    var angle = H266Tables.GpmAngle[cu.GeometricPartition];
    var distance = H266Tables.GpmDistance[cu.GeometricPartition];
    var stepX = H266Tables.GpmDistanceLut[angle];
    var stepY = H266Tables.GpmDistanceLut[(angle + 8) % 32];
    var isFlipped = angle is >= 13 and <= 27;
    var isVertical = angle % 16 == 8 || (angle % 16 != 0 && cu.Height >= cu.Width);
    var sign = angle < 16 ? 1 : -1;
    var offsetX = -cu.Width >> 1;
    var offsetY = -cu.Height >> 1;
    if (isVertical)
      offsetY += sign * ((distance * cu.Height) >> 3);
    else
      offsetX += sign * ((distance * cu.Width) >> 3);

    var shift = Math.Max(5, 17 - this._bitDepth);
    var half = 1 << (shift - 1);
    for (var component = 0; component < this._chromaCount; ++component) {
      var shiftX = this._ShiftX(component);
      var shiftY = this._ShiftY(component);
      var x0 = cu.X >> shiftX;
      var y0 = cu.Y >> shiftY;
      var width = cu.Width >> shiftX;
      var height = cu.Height >> shiftY;
      for (var i = 0; i < 2; ++i) {
        ref readonly var motion = ref cu.GeometricMotion[i];
        var list = motion.Prediction - 1;
        this._Interpolate(
          this._predictions[i], this._references[list][motion.Reference[list]], motion.Vector[list], motion.Vector[list],
          x0, y0, width, height, component, 0, false);
      }

      var stride = this._picture.Widths[component];
      for (var y = 0; y < height; ++y) {
        var row = this._picture.Planes[component].AsSpan((y0 + y) * stride + x0, width);
        var from = _PREDICTION_ORIGIN + y * _PREDICTION_STRIDE;
        for (var x = 0; x < row.Length; ++x) {
          var place = (2 * ((x << shiftX) + offsetX) + 1) * stepX + (2 * ((y << shiftY) + offsetY) + 1) * stepY;
          var weight = H266Math.Clip((36 + (isFlipped ? -place : place)) >> 3, 0, 8);
          row[x] = (ushort)H266Math.ClipSample(
            (this._predictions[0][from + x] * weight + this._predictions[1][from + x] * (8 - weight) + half) >> shift, this._sampleMaximum);
        }
      }
    }
  }

  // ---- Combined inter and intra prediction (clause 8.5.6.7) ----

  private void _CombineWithIntra() {
    var cu = this._cu;
    var weight = 1;
    this._FindAvailability(cu.X, cu.Y, cu.Width, cu.Height);
    if (this._hasAbove && this._MotionAt(cu.X + cu.Width - 1, cu.Y - 1).Prediction == H266Prediction.Intra)
      ++weight;
    if (this._hasLeft && this._MotionAt(cu.X - 1, cu.Y + cu.Height - 1).Prediction == H266Prediction.Intra)
      ++weight;

    for (var component = 0; component < this._chromaCount; ++component) {
      var width = cu.Width >> this._ShiftX(component);
      var height = cu.Height >> this._ShiftY(component);
      if (component != 0 && width <= 2)
        continue;

      var stride = this._picture.Widths[component];
      var samples = this._picture.Planes[component].AsSpan((cu.Y >> this._ShiftY(component)) * stride + (cu.X >> this._ShiftX(component)));
      var inter = this._interSamples;
      for (var y = 0; y < height; ++y)
        samples.Slice(y * stride, width).CopyTo(inter.AsSpan(y * width));

      if (component == 0 && this._slice.HasLumaMapping)
        this._MapLuma(inter, width, width, height);

      this._PredictIntra(cu.X, cu.Y, cu.Width, cu.Height, component);
      for (var y = 0; y < height; ++y) {
        var row = samples.Slice(y * stride, width);
        for (var x = 0; x < row.Length; ++x)
          row[x] = (ushort)((row[x] * weight + inter[y * width + x] * (4 - weight) + 2) >> 2);
      }
    }
  }
}
