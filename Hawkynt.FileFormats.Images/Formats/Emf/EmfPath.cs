using System;
using System.Collections.Generic;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

/// <summary>A path whose curves are still curves, so that it can be drawn at any size.</summary>
internal sealed class EmfPath {

  internal enum Verb : byte { Move, Line, Curve, Close }

  private readonly List<Verb> _verbs = [];
  private readonly List<(double X, double Y)> _points = [];
  private (double X, double Y) _start;
  private bool _open;

  public bool IsEmpty => this._verbs.Count == 0;

  public IReadOnlyList<Verb> Verbs => this._verbs;

  public IReadOnlyList<(double X, double Y)> Points => this._points;

  /// <summary>Where the last step ended.</summary>
  public (double X, double Y) Current { get; private set; }

  public void MoveTo((double X, double Y) to) {
    this._verbs.Add(Verb.Move);
    this._points.Add(to);
    this.Current = this._start = to;
    this._open = true;
  }

  public void LineTo((double X, double Y) to) {
    this._EnsureOpen();
    this._verbs.Add(Verb.Line);
    this._points.Add(to);
    this.Current = to;
  }

  public void CurveTo((double X, double Y) first, (double X, double Y) second, (double X, double Y) to) {
    this._EnsureOpen();
    this._verbs.Add(Verb.Curve);
    this._points.Add(first);
    this._points.Add(second);
    this._points.Add(to);
    this.Current = to;
  }

  public void Close() {
    if (!this._open)
      return;

    this._verbs.Add(Verb.Close);
    this._open = false;
    this.Current = this._start;
  }

  public void AddPolygon(ReadOnlySpan<(double X, double Y)> points, bool close = true) {
    if (points.IsEmpty)
      return;

    this.MoveTo(points[0]);
    foreach (var point in points[1..])
      this.LineTo(point);
    if (close)
      this.Close();
  }

  public void AddRectangle(double x, double y, double width, double height)
    => this.AddPolygon([(x, y), (x + width, y), (x + width, y + height), (x, y + height)]);

  public void AddEllipse(double x, double y, double width, double height) {
    this.AddArc(x, y, width, height, 0, 2 * Math.PI, true);
    this.Close();
  }

  /// <summary>Adds part of the ellipse in a box, from an angle over another, in the direction from x to y.</summary>
  public void AddArc(double x, double y, double width, double height, double start, double sweep, bool begins) {
    var (centreX, centreY, radiusX, radiusY) = (x + width / 2, y + height / 2, width / 2, height / 2);
    var pieces = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) - 1e-9));
    var step = sweep / pieces;
    var handle = 4.0 / 3.0 * Math.Tan(step / 4);
    var (sin, cos) = Math.SinCos(start);
    if (begins)
      this.MoveTo(At(cos, sin));
    else
      this.LineTo(At(cos, sin));

    for (var i = 1; i <= pieces; ++i) {
      var (nextSin, nextCos) = Math.SinCos(start + step * i);
      this.CurveTo(At(cos - handle * sin, sin + handle * cos), At(nextCos + handle * nextSin, nextSin - handle * nextCos), At(nextCos, nextSin));
      (sin, cos) = (nextSin, nextCos);
    }

    return;

    (double X, double Y) At(double c, double s) => (centreX + radiusX * c, centreY + radiusY * s);
  }

  /// <summary>Adds a rectangle whose corners are quarters of an ellipse of the given size.</summary>
  public void AddRoundRectangle(double x, double y, double width, double height, double cornerWidth, double cornerHeight) {
    cornerWidth = Math.Min(Math.Abs(cornerWidth), Math.Abs(width)) * Math.Sign(width);
    cornerHeight = Math.Min(Math.Abs(cornerHeight), Math.Abs(height)) * Math.Sign(height);
    const double quarter = Math.PI / 2;
    this.AddArc(x, y, cornerWidth, cornerHeight, 2 * quarter, quarter, true);
    this.AddArc(x + width - cornerWidth, y, cornerWidth, cornerHeight, 3 * quarter, quarter, false);
    this.AddArc(x + width - cornerWidth, y + height - cornerHeight, cornerWidth, cornerHeight, 0, quarter, false);
    this.AddArc(x, y + height - cornerHeight, cornerWidth, cornerHeight, quarter, quarter, false);
    this.Close();
  }

  /// <summary>Adds the cardinal spline through some points, as GDI+ lays it.</summary>
  /// <param name="points">The points the curve runs through.</param>
  /// <param name="tension">How far each handle reaches: nought gives straight lines.</param>
  /// <param name="closed">Whether the curve returns to its first point.</param>
  /// <param name="first">The segment drawing starts with.</param>
  /// <param name="count">How many segments are drawn.</param>
  public void AddSpline(ReadOnlySpan<(double X, double Y)> points, double tension, bool closed, int first, int count) {
    if (points.Length < 2)
      return;

    var last = Math.Min((long)first + count, closed ? points.Length : points.Length - 1);
    for (var i = first; i < last; ++i) {
      var from = points[i];
      var to = points[(i + 1) % points.Length];
      if (i == first)
        this.MoveTo(from);

      var before = this._Neighbour(points, i - 1, closed);
      var after = this._Neighbour(points, i + 2, closed);
      this.CurveTo(
        (from.X + (to.X - before.X) * tension / 3, from.Y + (to.Y - before.Y) * tension / 3),
        (to.X - (after.X - from.X) * tension / 3, to.Y - (after.Y - from.Y) * tension / 3),
        to
      );
    }

    if (closed)
      this.Close();
  }

  private (double X, double Y) _Neighbour(ReadOnlySpan<(double X, double Y)> points, int index, bool closed)
    => closed ? points[(index + points.Length) % points.Length] : points[Math.Clamp(index, 0, points.Length - 1)];

  /// <summary>Adds every step of another path.</summary>
  public void Append(EmfPath other, Matrix2D transform) {
    var at = 0;
    foreach (var verb in other._verbs)
      switch (verb) {
        case Verb.Move:
          this.MoveTo(Next());
          break;
        case Verb.Line:
          this.LineTo(Next());
          break;
        case Verb.Curve:
          this.CurveTo(Next(), Next(), Next());
          break;
        default:
          this.Close();
          break;
      }

    return;

    (double X, double Y) Next() {
      var (x, y) = other._points[at++];
      return transform.Apply(x, y);
    }
  }

  /// <summary>The same path with every figure closed.</summary>
  public EmfPath AllClosed() {
    var result = new EmfPath();
    var at = 0;
    foreach (var verb in this._verbs)
      switch (verb) {
        case Verb.Move:
          result.Close();
          result.MoveTo(this._points[at++]);
          break;
        case Verb.Line:
          result.LineTo(this._points[at++]);
          break;
        case Verb.Curve:
          result.CurveTo(this._points[at], this._points[at + 1], this._points[at + 2]);
          at += 3;
          break;
        default:
          result.Close();
          break;
      }

    result.Close();
    return result;
  }

  /// <summary>Adds the steps of a path that begins where this one ends, without beginning a new figure.</summary>
  public void Continue(EmfPath other, Matrix2D transform) {
    var rest = new EmfPath();
    rest.Append(other, transform);
    var at = 0;
    for (var i = 0; i < rest._verbs.Count; ++i)
      switch (rest._verbs[i]) {
        case Verb.Move when i == 0:
          ++at;
          break;
        case Verb.Move:
          this.MoveTo(rest._points[at++]);
          break;
        case Verb.Line:
          this.LineTo(rest._points[at++]);
          break;
        case Verb.Curve:
          this.CurveTo(rest._points[at], rest._points[at + 1], rest._points[at + 2]);
          at += 3;
          break;
        default:
          this.Close();
          break;
      }
  }

  /// <summary>The path in the coordinates of the surface, with its curves cut into lines.</summary>
  public VectorPath Flatten(Matrix2D transform) {
    var flat = new VectorPath();
    var at = 0;
    foreach (var verb in this._verbs)
      switch (verb) {
        case Verb.Move: {
          var (x, y) = Next();
          flat.MoveTo(x, y);
          break;
        }
        case Verb.Line: {
          var (x, y) = Next();
          flat.LineTo(x, y);
          break;
        }
        case Verb.Curve: {
          var ((x1, y1), (x2, y2), (x3, y3)) = (Next(), Next(), Next());
          flat.CurveTo(x1, y1, x2, y2, x3, y3);
          break;
        }
        default:
          flat.Close();
          break;
      }

    return flat;

    (double X, double Y) Next() {
      var (x, y) = this._points[at++];
      return transform.Apply(x, y);
    }
  }

  private void _EnsureOpen() {
    if (!this._open)
      this.MoveTo(this.Current);
  }
}
