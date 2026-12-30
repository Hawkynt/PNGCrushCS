using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using FileFormat.Core.Vector;

namespace FileFormat.Visio;

/// <summary>An outline on the page, made of lines and cubic curves.</summary>
/// <param name="place">Brings the coordinates steps are given in onto the page.</param>
internal sealed class VisioPath(Matrix2D place) {

  private const double _Tolerance = 1e-6;

  /// <summary>How far apart, in hundredths of a millimetre, the ends of a closed figure may lie.</summary>
  private const double _Gap = 0.003;

  private readonly record struct Step((double X, double Y) First, (double X, double Y) Second, (double X, double Y) End, bool IsLine);

  private sealed class Figure((double X, double Y) start) {
    public (double X, double Y) Start = start;
    public List<Step> Steps { get; } = [];
    public (double X, double Y) End => this.Steps.Count > 0 ? this.Steps[^1].End : this.Start;
    public bool ReturnsToStart => Math.Abs(this.Start.X - this.End.X) < _Gap && Math.Abs(this.Start.Y - this.End.Y) < _Gap;
  }

  private readonly List<Figure> _figures = [];

  /// <summary>Where the last step ended, in the coordinates steps are given in.</summary>
  public (double X, double Y) Current { get; private set; }

  public bool IsEmpty => this._figures.All(figure => figure.Steps.Count == 0);

  private static bool _IsNear((double X, double Y) a, (double X, double Y) b) => Math.Abs(a.X - b.X) < _Tolerance && Math.Abs(a.Y - b.Y) < _Tolerance;

  private (double X, double Y) _On((double X, double Y) point) => place.Apply(point.X, point.Y);

  public void MoveTo((double X, double Y) point) {
    this._figures.Add(new(this._On(point)));
    this.Current = point;
  }

  public void LineTo((double X, double Y) point) => this._Add(new(default, default, this._On(point), true), point);

  public void CurveTo((double X, double Y) first, (double X, double Y) second, (double X, double Y) end) => this._Add(new(this._On(first), this._On(second), this._On(end), false), end);

  private void _Add(Step step, (double X, double Y) end) {
    if (this._figures.Count == 0)
      this._figures.Add(new(this._On(this.Current)));
    var figure = this._figures[^1];
    this.Current = end;
    if (!step.IsLine || !_IsNear(figure.End, step.End))
      figure.Steps.Add(step);
  }

  /// <summary>Goes a part of an ellipse.</summary>
  /// <param name="unit">Brings the unit circle to the ellipse.</param>
  /// <param name="from">The angle on the unit circle to begin at.</param>
  /// <param name="sweep">How far to go, against the clock.</param>
  /// <param name="end">The point it ends at, for rounding not to open a gap.</param>
  public void ArcTo(Matrix2D unit, double from, double sweep, (double X, double Y)? end = null) {
    var count = (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) - 1e-9);
    if (count <= 0)
      return;

    var step = sweep / count;
    var reach = 4.0 / 3 * Math.Tan(step / 4);
    for (var i = 0; i < count; ++i) {
      var (sin1, cos1) = Math.SinCos(from + i * step);
      var (sin2, cos2) = Math.SinCos(from + (i + 1) * step);
      this.CurveTo(unit.Apply(cos1 - reach * sin1, sin1 + reach * cos1), unit.Apply(cos2 + reach * sin2, sin2 - reach * cos2), i == count - 1 && end is { } point ? point : unit.Apply(cos2, sin2));
    }
  }

  /// <summary>Goes over one point to another on an ellipse whose axes are known but for their size.</summary>
  /// <param name="over">A point on the way.</param>
  /// <param name="end">The end.</param>
  /// <param name="angle">The angle of the first axis.</param>
  /// <param name="ratio">How much longer than the second axis it is.</param>
  public void ArcOver((double X, double Y) over, (double X, double Y) end, double angle, double ratio) {
    // Turned and stretched the ellipse is a circle, and three points make one.
    var toCircle = Matrix2D.Rotation(-angle).Then(Matrix2D.Scaling(1, ratio == 0 ? 1 : ratio));
    var (x1, y1) = toCircle.Apply(this.Current.X, this.Current.Y);
    var (x2, y2) = toCircle.Apply(over.X, over.Y);
    var (x3, y3) = toCircle.Apply(end.X, end.Y);
    var turn = (x2 - x1) * (y3 - y2) - (y2 - y1) * (x3 - x2);
    if (Math.Abs(turn) <= 1e-10 || toCircle.Inverse is not { } back) {
      this.LineTo(end);
      return;
    }

    var (s1, s2, s3) = (x1 * x1 + y1 * y1, x2 * x2 + y2 * y2, x3 * x3 + y3 * y3);
    var twice = 2 * (x1 * (y2 - y3) + x2 * (y3 - y1) + x3 * (y1 - y2));
    var (x, y) = ((s1 * (y2 - y3) + s2 * (y3 - y1) + s3 * (y1 - y2)) / twice, (s1 * (x3 - x2) + s2 * (x1 - x3) + s3 * (x2 - x1)) / twice);
    var radius = Math.Sqrt((x1 - x) * (x1 - x) + (y1 - y) * (y1 - y));
    var from = Math.Atan2(y1 - y, x1 - x);
    var sweep = Math.Atan2(y3 - y, x3 - x) - from;
    if (turn > 0 && sweep <= 0)
      sweep += 2 * Math.PI;
    else if (turn < 0 && sweep >= 0)
      sweep -= 2 * Math.PI;
    this.ArcTo(Matrix2D.Scaling(radius, radius).Then(Matrix2D.Translation(x, y)).Then(back), from, sweep, end);
  }

  /// <summary>Goes to a point on an arc whose middle lies some way off the straight line.</summary>
  public void Bow((double X, double Y) end, double bow) {
    var (dx, dy) = (end.X - this.Current.X, end.Y - this.Current.Y);
    var length = Math.Sqrt(dx * dx + dy * dy);
    if (length < _Tolerance || Math.Abs(bow) < _Tolerance)
      this.LineTo(end);
    else
      this.ArcOver(((this.Current.X + end.X) / 2 + bow * dy / length, (this.Current.Y + end.Y) / 2 - bow * dx / length), end, 0, 1);
  }

  public void Close() {
    if (this._figures.Count > 0 && this._figures[^1] is { Steps.Count: > 0 } figure && !figure.ReturnsToStart)
      figure.Steps.Add(new(default, default, figure.Start, true));
  }

  /// <summary>Goes a B-spline with weights.</summary>
  /// <remarks>De Boor's algorithm; "The NURBS Book" by Piegl and Tiller, 4.1.</remarks>
  public void Spline(IReadOnlyList<(double X, double Y, double Weight)> points, IReadOnlyList<double> knots, int degree) {
    const int perSpan = 24;
    degree = Math.Min(degree, points.Count - 1);
    if (degree < 1) {
      if (points.Count > 0)
        this.LineTo((points[^1].X, points[^1].Y));
      return;
    }

    // The files leave out the last knots, which are all alike.
    var all = new double[points.Count + degree + 1];
    for (var i = 0; i < all.Length; ++i)
      all[i] = Math.Max(i < knots.Count ? knots[i] : knots.Count > 0 ? knots[^1] : 0, i > 0 ? all[i - 1] : double.MinValue);

    var work = new (double X, double Y, double W)[degree + 1];
    for (var span = degree; span < points.Count; ++span) {
      if (all[span + 1] - all[span] <= 0)
        continue;

      for (var part = 1; part <= perSpan; ++part) {
        var at = all[span] + (all[span + 1] - all[span]) * part / perSpan;
        for (var i = 0; i <= degree; ++i) {
          var (x, y, weight) = points[span - degree + i];
          work[i] = (x * weight, y * weight, weight);
        }

        for (var level = 1; level <= degree; ++level)
          for (var i = degree; i >= level; --i) {
            var low = all[span - degree + i];
            var width = all[span + 1 + i - level] - low;
            var share = width > 0 ? (at - low) / width : 0;
            var (a, b) = (work[i - 1], work[i]);
            work[i] = (a.X + (b.X - a.X) * share, a.Y + (b.Y - a.Y) * share, a.W + (b.W - a.W) * share);
          }

        var (sx, sy, sum) = work[degree];
        if (Math.Abs(sum) > 1e-12)
          this.LineTo((sx / sum, sy / sum));
      }
    }

    this.LineTo((points[^1].X, points[^1].Y));
  }

  /// <summary>Rounds the corners between straight lines.</summary>
  /// <remarks>Converted from libvisio's <c>computeRounding</c>; see the notice beside this file.</remarks>
  private static void _Round(Figure figure, bool isClosed, double rounding) {
    var steps = figure.Steps;
    var result = new List<Step>(steps.Count * 2);
    var starts = new (double X, double Y)[steps.Count];
    for (var i = 0; i < steps.Count; ++i)
      starts[i] = i == 0 ? figure.Start : steps[i - 1].End;

    var start = figure.Start;
    for (var i = 0; i < steps.Count; ++i) {
      var next = i + 1 < steps.Count ? i + 1 : isClosed ? 0 : -1;
      if (next < 0 || !steps[i].IsLine || !steps[next].IsLine || Corner(starts[i], steps[i].End, steps[next].End) is not { } corner) {
        result.Add(steps[i]);
        continue;
      }

      var (from, to) = corner;
      var tip = steps[i].End;
      result.Add(steps[i] with { End = from });
      result.Add(new(Between(from, tip), Between(to, tip), to, false));
      if (next == 0)
        start = to;
    }

    steps.Clear();
    steps.AddRange(result);
    figure.Start = start;

    // A quadratic curve about the corner, as the cubic one it is.
    static (double X, double Y) Between((double X, double Y) end, (double X, double Y) tip) => (end.X + (tip.X - end.X) * 2 / 3, end.Y + (tip.Y - end.Y) * 2 / 3);

    ((double X, double Y) From, (double X, double Y) To)? Corner((double X, double Y) before, (double X, double Y) tip, (double X, double Y) after) {
      var (ax, ay, bx, by) = (before.X - tip.X, before.Y - tip.Y, after.X - tip.X, after.Y - tip.Y);
      var (a, b) = (Math.Sqrt(ax * ax + ay * ay), Math.Sqrt(bx * bx + by * by));
      if (a < _Tolerance || b < _Tolerance)
        return null;

      var angle = Math.Acos(Math.Clamp((ax * bx + ay * by) / (a * b), -1, 1));
      if (Math.PI - angle < 1e-6)
        return null;

      var tangent = Math.Tan(angle / 2);
      var cut = Math.Min(Math.Min(a, b) / 2, tangent > 1e-9 ? rounding / tangent : double.MaxValue);
      return ((tip.X + ax / a * cut, tip.Y + ay / a * cut), (tip.X + bx / b * cut, tip.Y + by / b * cut));
    }
  }

  /// <summary>The outline as <c>svg:d</c>.</summary>
  /// <param name="isArea">Whether every figure is closed, or only those that return to their start.</param>
  /// <param name="rounding">The radius of corners.</param>
  public string ToData(bool isArea, double rounding) {
    var data = new StringBuilder();
    foreach (var figure in this._figures) {
      if (figure.Steps.Count == 0)
        continue;

      var isClosed = isArea || figure.ReturnsToStart;
      if (isArea && !figure.ReturnsToStart)
        figure.Steps.Add(new(default, default, figure.Start, true));
      if (rounding > _Tolerance)
        _Round(figure, isClosed, rounding);

      Append('M', figure.Start);
      foreach (var step in figure.Steps)
        if (step.IsLine)
          Append('L', step.End);
        else {
          Append('C', step.First);
          Append(' ', step.Second);
          Append(' ', step.End);
        }
      if (isClosed)
        data.Append('Z');
    }

    return data.ToString();

    void Append(char verb, (double X, double Y) point) => data.Append(verb).Append(CultureInfo.InvariantCulture, $"{Math.Clamp(point.X, -1e9, 1e9):0.###} {Math.Clamp(point.Y, -1e9, 1e9):0.###}");
  }
}
