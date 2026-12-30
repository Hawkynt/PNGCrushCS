using System;
using System.Threading.Tasks;

namespace FileFormat.JpegXs;

/// <summary>The reversible 5/3 lifting of ISO/IEC 21122-1 Annex E, in place on interleaved coefficients.</summary>
internal static class JpegXsWavelet {

  /// <summary>Lines handled as one unit of work, so that a thread gets more than a few microseconds of it.</summary>
  private const int _LinesPerTask = 64;

  public static void Inverse(int[] plane, int width, int height, int levelsX, int levelsY) {
    for (var level = levelsX; level > 0; --level) {
      var step = 1 << (level - 1);
      var lineStep = 1 << Math.Min(level - 1, levelsY);
      _Lines(height, lineStep, line => _InverseLine(plane.AsSpan(line * width, width), step));
      if (level > levelsY)
        continue;

      _Lines(height, 2 * step, line => _LiftLines(plane, width, height, line, step, step, true));
      if (height > step)
        _Lines(height - step, 2 * step, line => _LiftLines(plane, width, height, line + step, step, step, false));
    }
  }

  public static void Forward(int[] plane, int width, int height, int levelsX, int levelsY) {
    for (var level = 1; level <= levelsX; ++level) {
      var step = 1 << (level - 1);
      if (level <= levelsY) {
        if (height > step)
          _Lines(height - step, 2 * step, line => _LiftLines(plane, width, height, line + step, step, step, false, -1));
        _Lines(height, 2 * step, line => _LiftLines(plane, width, height, line, step, step, true, -1));
      }

      _Lines(height, 1 << Math.Min(level - 1, levelsY), line => _ForwardLine(plane.AsSpan(line * width, width), step));
    }
  }

  private static void _Lines(int height, int step, Action<int> action) {
    var count = (height + step - 1) / step;
    if (count <= _LinesPerTask) {
      for (var i = 0; i < count; ++i)
        action(i * step);
      return;
    }

    Parallel.For(0, (count + _LinesPerTask - 1) / _LinesPerTask, task => {
      for (var i = task * _LinesPerTask; i < Math.Min(count, (task + 1) * _LinesPerTask); ++i)
        action(i * step);
    });
  }

  /// <summary>Applies one lifting step to a line from the two lines beside it, mirrored at the edges.</summary>
  private static void _LiftLines(int[] plane, int width, int height, int line, int distance, int step, bool low, int direction = 1) {
    if (height <= distance)
      return;

    var above = line >= distance ? line - distance : line + distance;
    var below = line + distance < height ? line + distance : line - distance;
    var target = plane.AsSpan(line * width, width);
    var a = plane.AsSpan(above * width, width);
    var b = plane.AsSpan(below * width, width);
    if (low)
      for (var x = 0; x < target.Length; x += step)
        target[x] -= direction * ((a[x] + b[x] + 2) >> 2);
    else
      for (var x = 0; x < target.Length; x += step)
        target[x] += direction * ((a[x] + b[x]) >> 1);
  }

  private static void _InverseLine(Span<int> line, int step) {
    if (line.Length <= step)
      return;

    var twice = 2 * step;
    for (var x = 0; x < line.Length; x += twice) {
      var left = line[x >= step ? x - step : x + step];
      var right = x + step < line.Length ? line[x + step] : left;
      line[x] -= (left + right + 2) >> 2;
    }

    for (var x = step; x < line.Length; x += twice) {
      var left = line[x - step];
      line[x] += (left + (x + step < line.Length ? line[x + step] : left)) >> 1;
    }
  }

  private static void _ForwardLine(Span<int> line, int step) {
    if (line.Length <= step)
      return;

    var twice = 2 * step;
    for (var x = step; x < line.Length; x += twice) {
      var left = line[x - step];
      line[x] -= (left + (x + step < line.Length ? line[x + step] : left)) >> 1;
    }

    for (var x = 0; x < line.Length; x += twice) {
      var left = line[x >= step ? x - step : x + step];
      var right = x + step < line.Length ? line[x + step] : left;
      line[x] += (left + right + 2) >> 2;
    }
  }
}
