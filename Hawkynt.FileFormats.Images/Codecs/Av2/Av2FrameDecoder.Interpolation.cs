using System;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  private readonly int[] _interpolated = new int[(2 * 256 + 16) * 256];
  private readonly int[] _interpolationLine = new int[2 * 256 + 24];

  private static int _InterpolationFilter(int filter, int length) => length > 4
    ? filter
    : filter switch {
      Eighttap or EighttapSharp => 4,
      EighttapSmooth => 5,
      _ => filter,
    };

  /// <summary>7.13.3.18, Block inter prediction process.</summary>
  private void _BlockInterPrediction(int plane, int refList, int refIdx, int x, int y, int xStep, int yStep, int w, int h, bool useRefArea, int interp) {
    var source = refIdx < 0 ? this._currFrame[plane] : this._frameStore[refIdx][plane];
    var subX = plane > 0 ? this._subsamplingX : 0;
    var subY = plane > 0 ? this._subsamplingY : 0;
    var (firstX, firstY, lastX, lastY) = (0, 0, 0, 0);
    if (useRefArea)
      (firstX, firstY, lastX, lastY) = (this._refFirstX[refList], this._refFirstY[refList], this._refLastX[refList], this._refLastY[refList]);
    else if (this._useIntrabc)
      (lastX, lastY) = (((this._miCols * MiSize) >> subX) - 1, ((this._miRows * MiSize) >> subY) - 1);
    else
      (lastX, lastY) = (((this._refMiCols[refIdx] * MiSize) >> subX) - 1, ((this._refMiRows[refIdx] * MiSize) >> subY) - 1);

    var rows = (((h - 1) * yStep + (1 << ScaleSubpelBits) - 1) >> ScaleSubpelBits) + 8;
    var filters = SubpelFilters[_InterpolationFilter(interp, w)];
    var left = (x >> 10) - 3;
    var reach = Math.Min(this._interpolationLine.Length, ((((x & 1023) + xStep * (w - 1)) >> 10) + 8));
    var line = this._interpolationLine.AsSpan(0, reach);
    var round = this._interRound0;
    var half = round > 0 ? 1 << (round - 1) : 0;
    var isWhole = xStep == 1024 && ((x >> 6) & SubpelMask) == 0;
    for (var row = 0; row < rows; ++row) {
      var from = source[Math.Clamp((y >> 10) + row - 3, firstY, lastY)];
      if (left >= firstX && left + reach - 1 <= lastX) {
        var part = from.AsSpan(left, reach);
        for (var i = 0; i < line.Length; ++i)
          line[i] = part[i];
      } else
        for (var i = 0; i < line.Length; ++i)
          line[i] = from[Math.Clamp(left + i, firstX, lastX)];

      var target = this._interpolated.AsSpan(row * w, w);
      if (isWhole) {
        for (var column = 0; column < target.Length; ++column)
          target[column] = ((line[column + 3] << 7) + half) >> round;
        continue;
      }

      for (var column = 0; column < target.Length; ++column) {
        var position = (x & 1023) + xStep * column;
        var taps = filters[(position >> 6) & SubpelMask];
        var at = line.Slice(position >> 10, 8);
        target[column] = (taps[0] * at[0] + taps[1] * at[1] + taps[2] * at[2] + taps[3] * at[3]
          + taps[4] * at[4] + taps[5] * at[5] + taps[6] * at[6] + taps[7] * at[7] + half) >> round;
      }
    }

    filters = SubpelFilters[_InterpolationFilter(interp, h)];
    round = this._interRound1;
    half = round > 0 ? 1 << (round - 1) : 0;
    for (var row = 0; row < h; ++row) {
      var position = (y & 1023) + yStep * row;
      var taps = filters[(position >> 6) & SubpelMask];
      var target = this._preds[refList][row].AsSpan(0, w);
      var at = this._interpolated.AsSpan((position >> 10) * w, 8 * w);
      if (((position >> 6) & SubpelMask) == 0) {
        for (var column = 0; column < target.Length; ++column)
          target[column] = ((at[3 * w + column] << 7) + half) >> round;
        continue;
      }

      for (var column = 0; column < target.Length; ++column)
        target[column] = (taps[0] * at[column] + taps[1] * at[w + column] + taps[2] * at[2 * w + column] + taps[3] * at[3 * w + column]
          + taps[4] * at[4 * w + column] + taps[5] * at[5 * w + column] + taps[6] * at[6 * w + column] + taps[7] * at[7 * w + column] + half) >> round;
    }
  }
}
