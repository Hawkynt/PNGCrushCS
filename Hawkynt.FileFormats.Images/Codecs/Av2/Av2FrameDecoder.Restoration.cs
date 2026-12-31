using System;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  private const int _WindowStride = 96;
  private const int _WindowMargin = 16;
  private const int _LumaMargin = 5;

  private static readonly int[] _gdfOffsets = Array.ConvertAll(GdfCoords, static at => at[0] * _WindowStride + at[1]);
  private static readonly int[] _lumaFilterOffsets = Array.ConvertAll(WienerNsConfigY, static at => at[0] * _WindowStride + at[1]);
  private static readonly int[] _chromaFilterOffsets = Array.ConvertAll(WienerNsConfigUv, static at => at[0] * _WindowStride + at[1]);

  /// <summary>The samples around a cell of 64 by 64 luma samples as the restoration filters see them, one window per plane.</summary>
  /// <remarks>
  /// The last window holds luma at the size of the chroma planes. Beyond the stripe the samples before CDEF count, two
  /// rows of them; what lies further outside repeats the last row or column.
  /// </remarks>
  private readonly int[][] _windows = [new int[_WindowStride * _WindowStride], new int[_WindowStride * _WindowStride], new int[_WindowStride * _WindowStride], new int[_WindowStride * _WindowStride]];
  private readonly (int Left, int Top, int StripeStart, int StripeEnd)[] _windowPlaces = new (int, int, int, int)[4];

  /// <summary>7.20, Loop restoration process.</summary>
  private void _LoopRestorationFrame() {
    Array.Fill(this._windowPlaces, (int.MinValue, 0, 0, 0));
    for (var plane = 0; plane < this._numPlanes; ++plane) {
      if (this._frameRestorationType[plane] == RestoreNone && !(plane == 0 && this._gdfFrameEnable))
        continue;

      for (var cell = 0; cell < this._miCols; cell += 16)
        for (var row = 0; row < this._miRows; ++row)
          for (var column = cell; column < Math.Min(this._miCols, cell + 16); ++column)
            this._LoopRestoreBlock(plane, row, column);
    }
  }

  /// <summary>Fills the windows for the cell and stripe of a block unless they hold it already.</summary>
  private void _PrepareWindows(int plane, int x, int stripeStart) {
    this._PrepareWindow(0, plane > 0 ? x << this._subsamplingX : x, stripeStart);
    if (plane == 0)
      return;

    this._PrepareWindow(plane, x << this._subsamplingX, stripeStart);
    var place = this._windowPlaces[plane];
    if (this._windowPlaces[3] == place)
      return;

    this._windowPlaces[3] = place;
    var window = this._windows[3];
    var width = (64 >> this._subsamplingX) + _LumaMargin;
    var height = (64 >> this._subsamplingY) + _LumaMargin;
    for (var row = -_LumaMargin; row < height; ++row)
      for (var column = -_LumaMargin; column < width; ++column)
        window[(row + _WindowMargin) * _WindowStride + column + _WindowMargin] = this._GetLumaSample(place.Left + _WindowMargin + column, place.Top + _WindowMargin + row);
  }

  private void _PrepareWindow(int plane, int lumaX, int lumaStripe) {
    var shiftX = plane > 0 ? this._subsamplingX : 0;
    var shiftY = plane > 0 ? this._subsamplingY : 0;
    var place = (((lumaX & ~63) >> shiftX) - _WindowMargin, (lumaStripe >> shiftY) - _WindowMargin, this._lumaStripeStartY, this._lumaStripeEndY);
    if (this._windowPlaces[plane] == place)
      return;

    this._windowPlaces[plane] = place;
    var (left, top, _, _) = place;
    var window = this._windows[plane];
    var first = this._lumaStartX >> shiftX;
    var last = this._lumaEndX >> shiftX;
    var stripeStart = this._lumaStripeStartY >> shiftY;
    var stripeEnd = this._lumaStripeEndY >> shiftY;
    var width = (64 >> shiftX) + 2 * _WindowMargin;
    var height = (64 >> shiftY) + 2 * _WindowMargin;
    for (var row = 0; row < height; ++row) {
      var y = Math.Clamp(top + row, this._lumaStartY >> shiftY, this._lumaEndY >> shiftY);
      var source = y < stripeStart
        ? this._currFrame[plane][Math.Max(stripeStart - 2, y)]
        : y > stripeEnd
          ? this._currFrame[plane][Math.Min(stripeEnd + 2, y)]
          : this._cdefFrame[plane][y];
      var target = window.AsSpan(row * _WindowStride, width);
      for (var column = 0; column < width; ++column)
        target[column] = source[Math.Clamp(left + column, first, last)];
    }
  }

  /// <summary>7.20.2, Get source sample process.</summary>
  private int _GetSourceSample(int plane, int x, int y) {
    var place = this._windowPlaces[plane];
    return this._windows[plane][(y - place.Top) * _WindowStride + x - place.Left];
  }

  /// <summary>7.20.3, Non-separable Wiener filter process.</summary>
  private void _WienerNsFilter(int plane, int unitRow, int unitCol, int x, int y, int w, int h) {
    var hasFrameFilters = this._frameFiltersOn[plane] != 0;
    var filter = 0;
    if (plane == 0 && hasFrameFilters && this._numFilterClasses > 1)
      filter = this._subclassLookup[this._filterClass[y >> 2][x >> 2]];
    var coefficients = hasFrameFilters ? this._frameLrWienerNs[plane][filter] : this._lrWienerNs[plane][unitRow][unitCol];
    var offsets = plane == 0 ? _lumaFilterOffsets : _chromaFilterOffsets;
    var config = plane == 0 ? WienerNsConfigY : WienerNsConfigUv;
    var window = this._windows[plane];
    var luma = this._windows[3];
    var maximum = (1 << this._bitDepth) - 1;
    var place = this._windowPlaces[plane];
    for (var row = 0; row < h; ++row) {
      var target = this._lrFrame[plane][y + row];
      var at = (y + row - place.Top) * _WindowStride + x - place.Left;
      for (var column = 0; column < w; ++column, ++at) {
        var middle = window[at];
        var sum = middle << WienerNsPrecBits;
        for (var i = 0; i < offsets.Length; ++i)
          sum += (window[at + offsets[i]] - middle) * coefficients[config[i][2]];

        if (plane > 0) {
          var lumaMiddle = luma[at];
          for (var i = 0; i < offsets.Length; ++i)
            sum += (luma[at + offsets[i]] - lumaMiddle) * coefficients[i + 6];
        }

        target[x + column] = (ushort)Math.Clamp(Av2Math.Round2(sum, WienerNsPrecBits), 0, maximum);
      }
    }
  }

  /// <summary>7.20.5, Apply GDF filter process.</summary>
  private void _ApplyGdfFilter(int x, int y, int qpIdx, int refDstIdx, int w, int h, int stripeEndY) {
    var window = this._windows[0];
    var place = this._windowPlaces[0];
    var origin = (y - place.Top) * _WindowStride + x - place.Left;

    // how much the samples bend along each direction, on the block and one sample around it
    Span<int> bends = stackalloc int[4 * 36];
    for (var row = 0; row < 6; ++row)
      for (var column = 0; column < 6; ++column) {
        var at = origin + (row - 1) * _WindowStride + column - 1;
        var twice = window[at] * 2;
        var cell = row * 6 + column;
        bends[GdfVer * 36 + cell] = Math.Abs(twice - window[at - _WindowStride] - window[at + _WindowStride]);
        bends[GdfHor * 36 + cell] = Math.Abs(twice - window[at - 1] - window[at + 1]);
        bends[GdfDiag0 * 36 + cell] = Math.Abs(twice - window[at - _WindowStride - 1] - window[at + _WindowStride + 1]);
        bends[GdfDiag1 * 36 + cell] = Math.Abs(twice - window[at + _WindowStride - 1] - window[at - _WindowStride + 1]);
      }

    var limits = GdfAlpha[refDstIdx][qpIdx];
    var weights = GdfWeight[refDstIdx][qpIdx];
    var bias = GdfBias[refDstIdx][qpIdx];
    var errors = refDstIdx == 0 ? GdfIntraError[qpIdx] : GdfInterError[refDstIdx - 1][qpIdx];
    var scale = refDstIdx == 0 ? 8 : 5;
    var up = 10 - Math.Min(10, this._bitDepth);
    var down = this._bitDepth == 8 ? 2 : 4;
    var maximum = (1 << this._bitDepth) - 1;
    Span<int> strengths = stackalloc int[4];
    for (var blockRow = 0; blockRow < h; blockRow += 2)
      for (var blockColumn = 0; blockColumn < w; blockColumn += 2) {
        for (var direction = 0; direction < 4; ++direction) {
          var sum = 0;
          for (var row = blockRow; row < blockRow + 4; ++row) {
            var cell = direction * 36 + row * 6 + blockColumn;
            sum += bends[cell] + bends[cell + 1] + bends[cell + 2] + bends[cell + 3];
          }

          strengths[direction] = sum;
        }

        var group = (strengths[GdfVer] > strengths[GdfHor] ? 0 : 1) | (strengths[GdfDiag0] > strengths[GdfDiag1] ? 0 : 2);
        int base0 = bias[0], base1 = bias[1], base2 = bias[2];
        for (var direction = 0; direction < 4; ++direction) {
          var part = Math.Min(strengths[direction] >> down, limits[18 + direction][group]);
          base0 += part * weights[0][18 + direction][group];
          base1 += part * weights[1][18 + direction][group];
          base2 += part * weights[2][18 + direction][group];
        }

        for (var row = blockRow; row < blockRow + 2; ++row)
          for (var column = blockColumn; column < blockColumn + 2; ++column) {
            var at = origin + row * _WindowStride + column;
            var middle = window[at];
            int sum0 = base0, sum1 = base1, sum2 = base2;
            for (var i = 0; i < _gdfOffsets.Length; ++i) {
              var limit = (int)limits[i][group];
              var offset = _gdfOffsets[i];
              var part = Math.Clamp((window[at - offset] - middle) << up, -limit, limit) + Math.Clamp((window[at + offset] - middle) << up, -limit, limit);
              part = Math.Clamp(part, -512, 511);
              sum0 += part * weights[0][i][group];
              sum1 += part * weights[1][i][group];
              sum2 += part * weights[2][i][group];
            }

            var index = _GdfStep(sum0, scale);
            index = index * scale * 2 + _GdfStep(sum1, scale);
            index = index * scale * 2 + _GdfStep(sum2, scale);
            ref var sample = ref this._lrFrame[0][y + row][x + column];
            sample = (ushort)Math.Clamp(sample + Av2Math.Round2Signed(errors[index] * this._gdfPixScale, 12 - this._bitDepth), 0, maximum);
          }
      }
  }

  private static int _GdfStep(int sum, int scale) => Math.Clamp(Av2Math.Round2Signed(sum * scale, 15), -scale, scale - 1) + scale;

  /// <summary>7.18.3, CDEF filter process.</summary>
  private void _CdefFilter(int plane, int r, int c, int priStr, int secStr, int damping, int dir) {
    this._miColStart = this._miColStartGrid[r][c];
    this._miRowStart = this._miRowStartGrid[r][c];
    this._miColEnd = this._miColEndGrid[r][c];
    this._miRowEnd = this._miRowEndGrid[r][c];
    var subX = plane > 0 ? this._subsamplingX : 0;
    var subY = plane > 0 ? this._subsamplingY : 0;
    var left = (c * MiSize) >> subX;
    var top = (r * MiSize) >> subY;
    var width = 8 >> subX;
    var height = 8 >> subY;
    var isWithin = this._disableLoopfiltersAcrossTiles
      ? (this._miRowStart, this._miRowEnd, this._miColStart, this._miColEnd)
      : (0, this._miRows, 0, this._miCols);
    var firstRow = (isWithin.Item1 * MiSize) >> subY;
    var lastRow = (isWithin.Item2 * MiSize) >> subY;
    var firstColumn = (isWithin.Item3 * MiSize) >> subX;
    var lastColumn = (isWithin.Item4 * MiSize) >> subX;
    var source = this._currFrame[plane];
    var strengthSet = (priStr >> (this._bitDepth - 8)) & 1;
    var primaryShift = priStr == 0 ? 0 : Math.Max(0, damping - Av2Math.FloorLog2(priStr));
    var secondaryShift = secStr == 0 ? 0 : Math.Max(0, damping - Av2Math.FloorLog2(secStr));
    for (var i = 0; i < height; ++i) {
      var line = source[top + i];
      var target = this._cdefFrame[plane][top + i];
      for (var j = 0; j < width; ++j) {
        int middle = line[left + j];
        int sum = 0, maximum = middle, minimum = middle;
        for (var k = 0; k < 2; ++k)
          for (var kind = 0; kind < 3; ++kind) {
            var direction = CdefDirections[(dir + (kind == 0 ? 0 : kind == 1 ? -2 : 2)) & 7][k];
            var weight = kind == 0 ? CdefPriTaps[strengthSet][k] : CdefSecTaps[strengthSet][k];
            var strength = kind == 0 ? priStr : secStr;
            var shift = kind == 0 ? primaryShift : secondaryShift;
            for (var sign = -1; sign <= 1; sign += 2) {
              var y = top + i + sign * direction[0];
              var x = left + j + sign * direction[1];
              if (y < firstRow || y >= lastRow || x < firstColumn || x >= lastColumn)
                continue;

              int sample = source[y][x];
              maximum = Math.Max(maximum, sample);
              minimum = Math.Min(minimum, sample);
              if (strength == 0)
                continue;

              var difference = sample - middle;
              var size = Math.Abs(difference);
              var part = Math.Clamp(strength - (size >> shift), 0, size);
              sum += weight * (difference < 0 ? -part : part);
            }
          }

        target[left + j] = (ushort)Math.Clamp(middle + ((8 + sum - (sum < 0 ? 1 : 0)) >> 4), minimum, maximum);
      }
    }
  }
}
