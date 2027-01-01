using System;
using System.Runtime.Intrinsics;

namespace FileFormat.Codecs.H266;

/// <summary>The adaptive loop filter and the correction of chroma from luma (clause 8.8.5).</summary>
internal sealed partial class H266PictureDecoder {

  private const int _ALF_BORDER = 3;
  private const int _ALF_STRIDE = 128 + 2 * _ALF_BORDER + 10;
  private const int _ALF_ORIGIN = _ALF_BORDER * _ALF_STRIDE + _ALF_BORDER;

  private sealed class AlfScratch {
    internal readonly int[] Luma = new int[_ALF_STRIDE * (128 + 2 * _ALF_BORDER)];
    internal readonly int[] Chroma = new int[_ALF_STRIDE * (128 + 2 * _ALF_BORDER)];

    // Four directions of 2x2 samples of the block and a border of two.
    internal readonly int[] Gradients = new int[4 * 66 * 66];
  }

  /// <summary>Which coefficient goes where when a block is turned.</summary>
  private static ReadOnlySpan<byte> _ALF_TURNS => [
    0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11,
    9, 4, 10, 8, 1, 5, 11, 7, 3, 0, 2, 6,
    0, 3, 2, 1, 8, 7, 6, 5, 4, 9, 10, 11,
    9, 8, 10, 4, 3, 7, 11, 5, 1, 0, 2, 6,
  ];

  private static ReadOnlySpan<byte> _ALF_ACTIVITIES => [0, 1, 2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3, 3, 4];

  /// <summary>Whether the coding tree block needs the component from before the filter.</summary>
  private bool _IsAdaptivelyFiltered(int ctb, int component) {
    if (this._sliceOf[ctb] == null)
      return false;

    ref readonly var alf = ref this._alf[ctb];
    return alf.IsFiltered[component] || (component == 0 && (alf.CbCross | alf.CrCross) != 0);
  }

  private void _FilterAdaptively(int column, int row, AlfScratch scratch) {
    var ctb = row * this._pps.WidthInCtbs + column;
    ref readonly var alf = ref this._alf[ctb];
    if (this._sliceOf[ctb] is not { } slice
        || !(alf.IsFiltered[0] || alf.IsFiltered[1] || alf.IsFiltered[2] || (alf.CbCross | alf.CrCross) != 0))
      return;

    var left = column << this._ctbLog2;
    var top = row << this._ctbLog2;
    var right = Math.Min(left + this._sps.CtbSize, this._pps.Width);
    var bottom = Math.Min(top + this._sps.CtbSize, this._pps.Height);
    var hasLeft = this._CanReach(column, row, -1, 0) && !_IsBoundary(this._header.VerticalBoundaries, left);
    var hasRight = this._CanReach(column, row, 1, 0) && !_IsBoundary(this._header.VerticalBoundaries, right);
    var hasTop = this._CanReach(column, row, 0, -1) && !_IsBoundary(this._header.HorizontalBoundaries, top);
    var hasBottom = this._CanReach(column, row, 0, 1) && !_IsBoundary(this._header.HorizontalBoundaries, bottom);

    // Virtual boundaries cut the block into parts that do not see each other.
    for (var y = top; y < bottom;) {
      var nextY = _NextBoundary(this._header.HorizontalBoundaries, y, bottom);
      for (var x = left; x < right;) {
        var nextX = _NextBoundary(this._header.VerticalBoundaries, x, right);
        var area = new AlfArea(x, y, nextX, nextY) {
          Left = x == left && hasLeft ? 0 : x,
          Top = y == top && hasTop ? 0 : y,
          Right = nextX == right && hasRight ? this._pps.Width : nextX,
          Bottom = nextY == bottom && hasBottom ? this._pps.Height : nextY,
          CutsAboveLeft = x == left && y == top && hasLeft && hasTop && !this._IsSameSlice(slice, column - 1, row - 1),
          CutsBelowRight = nextX == right && nextY == bottom && hasRight && hasBottom && !this._IsSameSlice(slice, column + 1, row + 1),
          Boundary = top + this._sps.CtbSize - 4,
        };
        this._FilterArea(slice, alf, area, scratch);
        x = nextX;
      }

      y = nextY;
    }

    return;

    static int _NextBoundary(int[] boundaries, int from, int to) {
      foreach (var boundary in boundaries)
        if (boundary > from && boundary < to)
          return boundary;

      return to;
    }
  }

  private bool _IsSameSlice(H266Slice slice, int column, int row)
    => this._pps.IsFilteredAcrossSlices || this._sliceOf[row * this._pps.WidthInCtbs + column] == slice;

  /// <summary>A part of a coding tree block, in luma samples, and what may be read around it.</summary>
  private readonly record struct AlfArea(int X, int Y, int EndX, int EndY) {
    internal int Left { get; init; }
    internal int Top { get; init; }
    internal int Right { get; init; }
    internal int Bottom { get; init; }
    internal bool CutsAboveLeft { get; init; }
    internal bool CutsBelowRight { get; init; }

    /// <summary>The row the filters do not look across, so that decoders need fewer line buffers.</summary>
    internal int Boundary { get; init; }
  }

  private void _FilterArea(H266Slice slice, in H266AlfBlock alf, in AlfArea area, AlfScratch scratch) {
    var hasCross = (alf.CbCross | alf.CrCross) != 0;
    if (alf.IsFiltered[0] || hasCross)
      this._LoadArea(scratch.Luma, area, 0);
    if (alf.IsFiltered[0])
      this._FilterLuma(slice, alf.LumaSet, area, scratch);

    for (var component = 1; component < this._chromaCount; ++component) {
      if (alf.IsFiltered[component]) {
        this._LoadArea(scratch.Chroma, area, component);
        this._FilterChroma(slice.ChromaSet!, component == 1 ? alf.CbAlternative : alf.CrAlternative, area, component, scratch);
      }

      var cross = component == 1 ? alf.CbCross : alf.CrCross;
      if (cross != 0)
        this._CorrectFromLuma(
          slice.CrossSets[component - 1]!.Cross[component - 1].AsSpan((cross - 1) * H266AlfSet.CrossCoefficients, H266AlfSet.CrossCoefficients),
          area, component, scratch);
    }
  }

  private void _LoadArea(int[] target, in AlfArea area, int component) {
    var shiftX = this._ShiftX(component);
    var shiftY = this._ShiftY(component);
    var x0 = area.X >> shiftX;
    var y0 = area.Y >> shiftY;
    var width = (area.EndX - area.X) >> shiftX;
    var height = (area.EndY - area.Y) >> shiftY;
    var stride = this._picture.Widths[component];
    var source = this._unfiltered[component];
    var left = area.Left >> shiftX;
    var right = area.Right >> shiftX;
    for (var y = -_ALF_BORDER; y < height + _ALF_BORDER; ++y) {
      var row = source.AsSpan(H266Math.Clip(y0 + y, area.Top >> shiftY, (area.Bottom >> shiftY) - 1) * stride, stride);
      var line = target.AsSpan((y + _ALF_BORDER) * _ALF_STRIDE, width + 2 * _ALF_BORDER);
      H266Math.Widen(row.Slice(x0, width), line[_ALF_BORDER..]);
      for (var i = 1; i <= _ALF_BORDER; ++i) {
        line[_ALF_BORDER - i] = row[area.CutsAboveLeft && y < 0 ? x0 : Math.Max(left, x0 - i)];
        line[_ALF_BORDER + width - 1 + i] = row[area.CutsBelowRight && y >= height ? x0 + width - 1 : Math.Min(right - 1, x0 + width - 1 + i)];
      }
    }
  }

  // ---- Luma (clauses 8.8.5.2 and 8.8.5.3) ----

  private void _FilterLuma(H266Slice slice, int set, in AlfArea area, AlfScratch scratch) {
    var width = area.EndX - area.X;
    var height = area.EndY - area.Y;
    var boundary = area.Boundary - area.Y;
    this._MeasureGradients(scratch, width, height, boundary);
    var own = set >= 16 ? slice.LumaSets[set - 16] : null;
    Span<int> coefficients = stackalloc int[H266AlfSet.LumaCoefficients];
    Span<int> clips = stackalloc int[H266AlfSet.LumaCoefficients];
    Span<int> clipValues = [1 << this._bitDepth, 1 << (this._bitDepth - 3), 1 << (this._bitDepth - 5), 1 << (this._bitDepth - 7)];
    var previous = -1;
    for (var y = 0; y < height; y += 4)
    for (var x = 0; x < width; x += 4) {
      var (kind, turn) = this._Classify(scratch.Gradients, x, y, width, boundary);
      if (previous != 4 * kind + turn) {
        previous = 4 * kind + turn;
        var order = _ALF_TURNS.Slice(turn * H266AlfSet.LumaCoefficients, H266AlfSet.LumaCoefficients);
        var from = (own != null ? kind : H266Tables.AlfClassToFilter[set * H266AlfSet.LumaClasses + kind]) * H266AlfSet.LumaCoefficients;
        for (var i = 0; i < order.Length; ++i) {
          coefficients[i] = own != null ? own.Luma[from + order[i]] : H266Tables.AlfFixedFilters[from + order[i]];
          clips[i] = own != null ? clipValues[own.LumaClip[from + order[i]]] : clipValues[0];
        }
      }

      this._FilterLumaBlock(scratch, area.X, area.Y, x, y, boundary, coefficients, clips);
    }
  }

  private void _MeasureGradients(AlfScratch scratch, int width, int height, int boundary) {
    var samples = scratch.Luma;
    var gradients = scratch.Gradients;
    var stride = (width + 4) / 2 * 4;
    for (var y = -2; y < height + 2; y += 2) {
      var first = _ALF_ORIGIN + y * _ALF_STRIDE - 2;
      var second = first + _ALF_STRIDE;
      var above = y == boundary ? first : first - _ALF_STRIDE;
      var below = y + 2 == boundary ? second : second + _ALF_STRIDE;
      var to = (y + 2) / 2 * stride;
      for (var x = 0; x < width + 4; x += 2, to += 4) {
        var a = 2 * samples[first + x];
        var b = 2 * samples[second + x + 1];
        gradients[to] = Math.Abs(a - samples[above + x] - samples[second + x])
          + Math.Abs(b - samples[first + x + 1] - samples[below + x + 1]);
        gradients[to + 1] = Math.Abs(a - samples[first + x - 1] - samples[first + x + 1])
          + Math.Abs(b - samples[second + x] - samples[second + x + 2]);
        gradients[to + 2] = Math.Abs(a - samples[above + x - 1] - samples[second + x + 1])
          + Math.Abs(b - samples[first + x] - samples[below + x + 2]);
        gradients[to + 3] = Math.Abs(a - samples[above + x + 1] - samples[second + x - 1])
          + Math.Abs(b - samples[first + x + 2] - samples[below + x]);
      }
    }
  }

  private (int Class, int Turn) _Classify(int[] gradients, int x, int y, int width, int boundary) {
    var stride = (width + 4) / 2 * 4;
    var (start, end, scale) = y + 4 == boundary ? (0, 3, 3) : y == boundary ? (1, 4, 3) : (0, 4, 2);
    int vertical = 0, horizontal = 0, falling = 0, rising = 0;
    for (var i = start; i < end; ++i) {
      var line = gradients.AsSpan((y / 2 + i) * stride + x / 2 * 4, 16);
      for (var j = 0; j < 16; j += 4) {
        vertical += line[j];
        horizontal += line[j + 1];
        falling += line[j + 2];
        rising += line[j + 3];
      }
    }

    var turn = (falling <= rising ? 2 : 0) + (vertical <= horizontal ? 1 : 0);
    var (straightLow, straightHigh) = vertical < horizontal ? (vertical, horizontal) : (horizontal, vertical);
    var (diagonalLow, diagonalHigh) = falling < rising ? (falling, rising) : (rising, falling);
    var isStraight = (long)diagonalHigh * straightLow <= (long)straightHigh * diagonalLow;
    var (low, high) = isStraight ? (straightLow, straightHigh) : (diagonalLow, diagonalHigh);
    int kind = _ALF_ACTIVITIES[Math.Min(15, (int)((long)(vertical + horizontal) * scale >> (this._bitDepth - 1)))];
    if (high * 2L > 9L * low)
      kind += (isStraight ? 4 : 2) * 5;
    else if (high > 2L * low)
      kind += (isStraight ? 3 : 1) * 5;

    return (kind, turn);
  }

  /// <summary>How far rows above and below may be read next to the virtual boundary.</summary>
  private static int _Reach(int y, int boundary, int most) => y < boundary ? Math.Min(most, boundary - 1 - y) : Math.Min(most, y - boundary);

  private void _FilterLumaBlock(
    AlfScratch scratch, int areaX, int areaY, int x, int y, int boundary, ReadOnlySpan<int> coefficients, ReadOnlySpan<int> clips) {
    var samples = scratch.Luma;
    var stride = this._picture.Widths[0];
    for (var row = y; row < y + 4; ++row) {
      var reach = _Reach(row, boundary, 3);
      var shift = reach == 0 ? 10 : 7;
      var at = _ALF_ORIGIN + row * _ALF_STRIDE + x;
      var one = Math.Min(1, reach) * _ALF_STRIDE;
      var two = Math.Min(2, reach) * _ALF_STRIDE;
      var three = reach * _ALF_STRIDE;
      var centre = Vector128.Create(samples.AsSpan(at, 4));
      var line = samples.AsSpan(at - 3 * _ALF_STRIDE - 3);
      ReadOnlySpan<int> distances = [three, two + 1, two, two - 1, one + 2, one + 1, one, one - 1, one - 2, 3, 2, 1];
      var sum = Vector128.Create(1 << (shift - 1));
      for (var i = 0; i < distances.Length; ++i) {
        var limit = Vector128.Create(clips[i]);
        sum += (_Clip(_Load(line, distances[i]) - centre, limit) + _Clip(_Load(line, -distances[i]) - centre, limit)) * coefficients[i];
      }

      sum = centre + (sum >> shift);
      sum = Vector128.Min(Vector128.Max(sum, Vector128<int>.Zero), Vector128.Create(this._sampleMaximum));
      var target = this._picture.Planes[0].AsSpan((areaY + row) * stride + areaX + x, 4);
      for (var i = 0; i < 4; ++i)
        target[i] = (ushort)sum[i];
    }

    return;

    static Vector128<int> _Load(ReadOnlySpan<int> line, int distance) => Vector128.Create(line.Slice(3 * _ALF_STRIDE + 3 + distance, 4));

    static Vector128<int> _Clip(Vector128<int> value, Vector128<int> limit) => Vector128.Min(Vector128.Max(value, -limit), limit);
  }

  // ---- Chroma (clause 8.8.5.4) ----

  private void _FilterChroma(H266AlfSet set, int alternative, in AlfArea area, int component, AlfScratch scratch) {
    var shiftY = this._ShiftY(component);
    var x0 = area.X >> this._ShiftX(component);
    var y0 = area.Y >> shiftY;
    var width = (area.EndX - area.X) >> this._ShiftX(component);
    var height = (area.EndY - area.Y) >> shiftY;
    var boundary = ((area.Boundary + 4) >> shiftY) - 2 - y0;
    var from = alternative * H266AlfSet.ChromaCoefficients;
    var coefficients = set.Chroma.AsSpan(from, H266AlfSet.ChromaCoefficients);
    Span<int> limits = stackalloc int[H266AlfSet.ChromaCoefficients];
    for (var i = 0; i < limits.Length; ++i)
      limits[i] = 1 << (this._bitDepth - set.ChromaClip[from + i] switch { 0 => 0, 1 => 3, 2 => 5, _ => 7 });

    var samples = scratch.Chroma;
    var stride = this._picture.Widths[component];
    for (var y = 0; y < height; ++y) {
      var reach = _Reach(y, boundary, 2);
      var shift = reach == 0 ? 10 : 7;
      var one = Math.Min(1, reach) * _ALF_STRIDE;
      ReadOnlySpan<int> distances = [reach * _ALF_STRIDE, one + 1, one, one - 1, 2, 1];
      var at = _ALF_ORIGIN + y * _ALF_STRIDE;
      var target = this._picture.Planes[component].AsSpan((y0 + y) * stride + x0, width);
      for (var x = 0; x < target.Length; ++x, ++at) {
        var centre = samples[at];
        var sum = 1 << (shift - 1);
        for (var i = 0; i < distances.Length; ++i)
          sum += coefficients[i] * (H266Math.Clip(samples[at + distances[i]] - centre, -limits[i], limits[i])
            + H266Math.Clip(samples[at - distances[i]] - centre, -limits[i], limits[i]));

        target[x] = (ushort)H266Math.ClipSample(centre + (sum >> shift), this._sampleMaximum);
      }
    }
  }

  // ---- Chroma from luma (clause 8.8.5.7) ----

  private void _CorrectFromLuma(ReadOnlySpan<short> filter, in AlfArea area, int component, AlfScratch scratch) {
    var x0 = area.X >> this._shiftX;
    var y0 = area.Y >> this._shiftY;
    var width = (area.EndX - area.X) >> this._shiftX;
    var height = (area.EndY - area.Y) >> this._shiftY;
    var boundary = area.Boundary - area.Y;
    var samples = scratch.Luma;
    var stride = this._picture.Widths[component];
    var limit = 1 << (this._bitDepth - 1);
    for (var y = 0; y < height; ++y) {
      var row = y << this._shiftY;
      if (this._shiftY == 0 && (row == boundary || row == boundary + 1))
        continue;

      var isAtBoundary = row == boundary - 1 || row == boundary;
      var one = isAtBoundary ? 0 : _ALF_STRIDE;
      var two = isAtBoundary ? 0 : row == boundary - 2 || row == boundary + 1 ? _ALF_STRIDE : 2 * _ALF_STRIDE;
      var at = _ALF_ORIGIN + row * _ALF_STRIDE;
      var target = this._picture.Planes[component].AsSpan((y0 + y) * stride + x0, width);
      for (var x = 0; x < target.Length; ++x, at += 1 << this._shiftX) {
        var centre = samples[at];
        var sum = filter[0] * (samples[at - one] - centre)
          + filter[1] * (samples[at - 1] - centre) + filter[2] * (samples[at + 1] - centre)
          + filter[3] * (samples[at + one - 1] - centre) + filter[4] * (samples[at + one] - centre) + filter[5] * (samples[at + one + 1] - centre)
          + filter[6] * (samples[at + two] - centre);
        target[x] = (ushort)H266Math.ClipSample(target[x] + H266Math.Clip((sum + 64) >> 7, -limit, limit - 1), this._sampleMaximum);
      }
    }
  }
}
