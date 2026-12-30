using System;
using System.Collections.Generic;

namespace FileFormat.ClipStudio;

/// <summary>The curve the application draws along a row of points: pieces of parabolas that start and end midway between them.</summary>
/// <remarks>This is a quadratic B-spline whose ends are held at the first and the last point.</remarks>
internal sealed class ClipStudioCurve {

  private const int _StepsPerPiece = 256;

  private readonly List<double> _xs = [];
  private readonly List<double> _ys = [];

  /// <summary>One point makes a constant, two make a line, none leaves everything as it is.</summary>
  public ClipStudioCurve(IReadOnlyList<(double X, double Y)> points) {
    switch (points.Count) {
      case 0:
        _Add((0, 0));
        _Add((1, 1));
        return;
      case 1 or 2:
        foreach (var point in points)
          _Add(point);
        return;
    }

    for (var i = 0; i < points.Count - 2; ++i) {
      var start = i == 0 ? points[0] : _Middle(points[i], points[i + 1]);
      var control = points[i + 1];
      var end = i == points.Count - 3 ? points[^1] : _Middle(points[i + 1], points[i + 2]);
      for (var step = i == 0 ? 0 : 1; step <= _StepsPerPiece; ++step) {
        var t = (double)step / _StepsPerPiece;
        var (a, b, c) = ((1 - t) * (1 - t), 2 * t * (1 - t), t * t);
        _Add((a * start.X + b * control.X + c * end.X, a * start.Y + b * control.Y + c * end.Y));
      }
    }

    void _Add((double X, double Y) point) {
      this._xs.Add(point.X);
      this._ys.Add(point.Y);
    }

    static (double X, double Y) _Middle((double X, double Y) a, (double X, double Y) b) => ((a.X + b.X) / 2, (a.Y + b.Y) / 2);
  }

  /// <summary>The height at <paramref name="x"/>; before the first and behind the last point it stays the same.</summary>
  public double At(double x) {
    if (!(x > this._xs[0]))
      return this._ys[0];

    // The first sample that is not to the left.
    var (low, high) = (0, this._xs.Count);
    while (low < high) {
      var middle = (low + high) / 2;
      if (this._xs[middle] < x)
        low = middle + 1;
      else
        high = middle;
    }

    if (low >= this._xs.Count)
      return this._ys[^1];

    // Points out of order could make the first sample the one that is found.
    if (low == 0)
      return this._ys[0];

    var (x0, x1) = (this._xs[low - 1], this._xs[low]);
    return x1 <= x0 ? this._ys[low] : this._ys[low - 1] + (this._ys[low] - this._ys[low - 1]) * (x - x0) / (x1 - x0);
  }

  /// <summary>The curve for the values 0 to 255.</summary>
  public float[] ToTable() {
    var result = new float[256];
    for (var i = 0; i < result.Length; ++i)
      result[i] = (float)Math.Clamp(this.At(i / 255.0) * 255, 0, 255);
    return result;
  }
}
