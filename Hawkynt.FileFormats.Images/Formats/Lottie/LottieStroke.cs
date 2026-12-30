using System;
using System.Collections.Generic;
using FileFormat.Core.Vector;

namespace FileFormat.Lottie;

/// <summary>Turns a line into the area it covers.</summary>
/// <remarks>The area is put together from pieces that all run the same way round, to be filled by the non-zero rule.</remarks>
internal sealed class LottieStroke {

  private const int _MaximumDashes = 100_000;

  private readonly LottieOutline _result = new();
  private readonly Matrix2D _transform;
  private readonly double _half, _miterLimit;
  private readonly LottieCap _cap;
  private readonly LottieJoin _join;
  private readonly (double X, double Y)[] _circle;

  private LottieStroke(double width, LottieCap cap, LottieJoin join, double miterLimit, Matrix2D transform) {
    (this._half, this._cap, this._join, this._miterLimit, this._transform) = (width / 2, cap, join, miterLimit, transform);
    var radius = this._half * transform.MeanScale;
    this._circle = new (double, double)[radius < 0.1 ? 8 : Math.Clamp((int)Math.Ceiling(Math.PI / Math.Acos(1 - Math.Min(0.9, 0.05 / radius))), 8, 256)];
    for (var i = 0; i < this._circle.Length; ++i) {
      var (sin, cos) = Math.SinCos(2 * Math.PI * i / this._circle.Length);
      this._circle[i] = (cos * this._half, sin * this._half);
    }
  }

  /// <summary>The area a line covers.</summary>
  /// <param name="line">The line, where its width is measured.</param>
  /// <param name="width">How wide it is.</param>
  /// <param name="cap">How it ends.</param>
  /// <param name="join">How it turns corners.</param>
  /// <param name="miterLimit">How many times as long as wide a pointed corner may be.</param>
  /// <param name="dashes">The lengths drawn and left out in turn.</param>
  /// <param name="offset">Where in the dashes the line begins.</param>
  /// <param name="transform">Brings the area onto the surface.</param>
  public static LottieOutline Outline(LottieOutline line, double width, LottieCap cap, LottieJoin join, double miterLimit, double[] dashes, double offset, Matrix2D transform) {
    var stroke = new LottieStroke(width, cap, join, miterLimit, transform);
    var period = 0.0;
    foreach (ref var dash in dashes.AsSpan())
      period += dash = Math.Max(0, dash);
    if (dashes.Length % 2 == 1)
      (dashes, period) = ([.. dashes, .. dashes], period * 2);

    var points = new List<LottiePoint>();
    for (var i = 0; i < line.Count; ++i) {
      var (first, count, isClosed) = line[i];
      points.Clear();
      for (var k = first; k < first + count; ++k)
        if (points.Count == 0 || LottiePoint.Distance(points[^1], line.Points[k]) > 1e-7)
          points.Add(line.Points[k]);
      if (isClosed && points.Count > 1 && LottiePoint.Distance(points[0], points[^1]) <= 1e-7)
        points.RemoveAt(points.Count - 1);

      // A figure with a single corner has no line at all, one without length is a dot.
      if (count > 1)
        stroke._Figure(points, isClosed, dashes, period, offset);
    }

    return stroke._result;
  }

  private void _Figure(List<LottiePoint> points, bool isClosed, double[] dashes, double period, double offset) {
    if (points.Count == 1) {
      this._End(points[0], new(1, 0));
      this._End(points[0], new(-1, 0));
      return;
    }

    if (period <= 0) {
      this._Line(points, isClosed);
      return;
    }

    if (isClosed)
      points.Add(points[0]);
    var length = 0.0;
    for (var i = 1; i < points.Count; ++i)
      length += LottiePoint.Distance(points[i - 1], points[i]);
    if (length / period * dashes.Length > _MaximumDashes) {
      this._Line(points, false);
      return;
    }

    var rest = offset % period;
    if (rest < 0)
      rest += period;
    var index = 0;
    while (rest >= dashes[index]) {
      rest -= dashes[index];
      index = (index + 1) % dashes.Length;
      if (rest <= 0 && dashes[index] > 0)
        break;
    }

    rest = dashes[index] - rest;
    var dash = new List<LottiePoint>();
    if (index % 2 == 0)
      dash.Add(points[0]);
    for (var i = 1; i < points.Count; ++i) {
      var (from, to) = (points[i - 1], points[i]);
      var side = LottiePoint.Distance(from, to);
      var along = (to - from) * (1 / side);
      var done = 0.0;
      while (side - done > rest) {
        done += rest;
        var at = from + along * done;
        if (index % 2 == 0) {
          dash.Add(at);
          this._Dash(dash, along);
          dash.Clear();
        }

        index = (index + 1) % dashes.Length;
        rest = dashes[index];
        if (index % 2 == 0)
          dash.Add(at);
      }

      rest -= side - done;
      if (index % 2 == 0)
        dash.Add(to);
    }

    if (dash.Count > 1)
      this._Dash(dash, points[^1] - points[^2]);
  }

  private void _Dash(List<LottiePoint> dash, LottiePoint along) {
    for (var i = dash.Count - 1; i > 0; --i)
      if (LottiePoint.Distance(dash[i], dash[i - 1]) <= 1e-9)
        dash.RemoveAt(i);

    if (dash.Count > 1) {
      this._Line(dash, false);
      return;
    }

    along *= 1 / along.Length;
    this._End(dash[0], along);
    this._End(dash[0], along * -1);
  }

  private void _Line(List<LottiePoint> points, bool isClosed) {
    var count = points.Count;
    var sides = isClosed ? count : count - 1;
    for (var i = 0; i < sides; ++i) {
      var (from, to) = (points[i], points[(i + 1) % count]);
      var along = to - from;
      var across = new LottiePoint(-along.Y, along.X) * (this._half / along.Length);
      this._Piece([from + across, to + across, to - across, from - across]);
    }

    for (var i = isClosed ? 0 : 1; i < (isClosed ? count : count - 1); ++i)
      this._Corner(points[(i + count - 1) % count], points[i], points[(i + 1) % count]);
    if (isClosed)
      return;

    this._End(points[0], _Direction(points[1], points[0]));
    this._End(points[^1], _Direction(points[^2], points[^1]));
  }

  private void _Corner(LottiePoint before, LottiePoint at, LottiePoint after) {
    var (u, v) = (_Direction(before, at), _Direction(at, after));
    var (turn, cosine) = (u.X * v.Y - u.Y * v.X, u.X * v.X + u.Y * v.Y);
    if (Math.Abs(turn) < 1e-9 && cosine > 0)
      return;

    // The gap opens on the side the line turns away from.
    var side = turn > 0 ? this._half : -this._half;
    var (first, second) = (at + new LottiePoint(u.Y, -u.X) * side, at + new LottiePoint(v.Y, -v.X) * side);

    // The corners of a curve cut into lines are too blunt to be worth a whole disc.
    if (this._join == LottieJoin.Round && cosine < 0.98) {
      this._Disc(at);
      return;
    }

    if (this._join == LottieJoin.Miter && cosine > -1 + 1e-9 && 2 / (1 + cosine) <= this._miterLimit * this._miterLimit) {
      var middle = (first + second) * 0.5 - at;
      this._Piece([at, first, at + middle * (2 / (1 + cosine)), second]);
      return;
    }

    this._Piece([at, first, second]);
  }

  /// <summary>Draws the end of a line.</summary>
  private void _End(LottiePoint at, LottiePoint outwards) {
    if (this._cap == LottieCap.Round)
      this._Disc(at);
    else if (this._cap == LottieCap.Square) {
      var along = outwards * this._half;
      var across = new LottiePoint(-along.Y, along.X);
      this._Piece([at + across, at + across + along, at - across + along, at - across]);
    }
  }

  private void _Disc(LottiePoint centre) {
    Span<LottiePoint> points = stackalloc LottiePoint[this._circle.Length];
    for (var i = 0; i < points.Length; ++i)
      points[i] = centre + new LottiePoint(this._circle[i].X, this._circle[i].Y);
    this._Piece(points);
  }

  private void _Piece(ReadOnlySpan<LottiePoint> points) {
    Span<LottiePoint> placed = stackalloc LottiePoint[points.Length];
    var area = 0.0;
    for (var i = 0; i < points.Length; ++i) {
      var (x, y) = this._transform.Apply(points[i].X, points[i].Y);
      placed[i] = new(x, y);
      if (i > 0)
        area += placed[i - 1].X * y - x * placed[i - 1].Y;
    }

    area += placed[^1].X * placed[0].Y - placed[0].X * placed[^1].Y;
    this._result.Begin(true);
    for (var i = 0; i < placed.Length; ++i)
      this._result.Add(placed[area < 0 ? placed.Length - 1 - i : i]);
  }

  private static LottiePoint _Direction(LottiePoint from, LottiePoint to) {
    var along = to - from;
    return along * (1 / along.Length);
  }
}
