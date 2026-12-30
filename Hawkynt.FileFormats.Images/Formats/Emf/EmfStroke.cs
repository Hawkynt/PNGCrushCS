using System;
using System.Collections.Generic;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

/// <summary>Turns a line into the area it covers.</summary>
/// <remarks>
/// The nib is round in the coordinates the width is given in and may be an ellipse on the surface.
/// The outline is therefore laid in coordinates in which the nib is round and about as large as on
/// the surface, and only then brought there. All its pieces are wound the same way, so that they
/// can be filled together by the non-zero rule and a transparent line does not show its overlaps.
/// </remarks>
internal sealed class EmfStroke {

  private readonly VectorPath _outline = new();
  private readonly Matrix2D _toSurface;

  private EmfStroke(Matrix2D toSurface) => this._toSurface = toSurface;

  /// <summary>The area a line covers, to be filled by the non-zero rule.</summary>
  /// <param name="path">The line.</param>
  /// <param name="pen">How it is drawn.</param>
  /// <param name="toSurface">Brings the line onto the surface.</param>
  /// <param name="nib">Brings the width onto the surface.</param>
  public static VectorPath Outline(EmfPath path, EmfPen pen, Matrix2D toSurface, Matrix2D nib) {
    var scale = _LargestScale(nib);
    var round = new Matrix2D(nib.A / scale, nib.B / scale, nib.C / scale, nib.D / scale, 0, 0);

    // A nib squeezed to next to nothing has no way back; the line is then as thin as a line gets.
    if (scale <= 0 || !double.IsFinite(scale) || Math.Abs(round.Determinant) < 1e-3)
      (round, scale) = (Matrix2D.Identity, double.IsFinite(scale) ? scale : 0);

    var stroke = new EmfStroke(round);
    var width = Math.Max(1, pen.Width * scale * (pen.IsInset ? 2 : 1));
    foreach (var (xs, ys, closed) in path.Flatten(toSurface.Then(round.Inverse!.Value)).SubPaths) {
      var points = new List<(double X, double Y)>(xs.Length);
      for (var i = 0; i < xs.Length; ++i)
        if (double.IsFinite(xs.Span[i]) && double.IsFinite(ys.Span[i]) && (points.Count == 0 || _Distance(points[^1], (xs.Span[i], ys.Span[i])) > 1e-6))
          points.Add((xs.Span[i], ys.Span[i]));

      if (closed && points.Count > 1 && _Distance(points[0], points[^1]) <= 1e-6)
        points.RemoveAt(points.Count - 1);

      stroke._Figure(points, closed, pen, width);
    }

    return stroke._outline;
  }

  private static double _LargestScale(Matrix2D m) {
    var sum = m.A * m.A + m.B * m.B + m.C * m.C + m.D * m.D;
    var determinant = m.Determinant;
    return Math.Sqrt((sum + Math.Sqrt(Math.Max(0, sum * sum - 4 * determinant * determinant))) / 2);
  }

  private void _Figure(List<(double X, double Y)> points, bool closed, EmfPen pen, double width) {
    if (points.Count == 0)
      return;

    if (points.Count == 1) {
      if (pen.StartCap == EmfLineCap.Round || pen.EndCap == EmfLineCap.Round)
        this._Disc(points[0], width / 2);
      else if (closed || pen.StartCap == EmfLineCap.Square)
        this._Polygon([(points[0].X - width / 2, points[0].Y - width / 2), (points[0].X + width / 2, points[0].Y - width / 2), (points[0].X + width / 2, points[0].Y + width / 2), (points[0].X - width / 2, points[0].Y + width / 2)]);
      return;
    }

    if (!closed) {
      this._Cap(points[0], points[1], pen.StartCap, pen.CustomStart, width);
      this._Cap(points[^1], points[^2], pen.EndCap, pen.CustomEnd, width);
      points = _Shortened(points, _Inset(pen.StartCap, pen.CustomStart) * width);
      points.Reverse();
      points = _Shortened(points, _Inset(pen.EndCap, pen.CustomEnd) * width);
      points.Reverse();
      if (points.Count < 2)
        return;
    }

    if (pen.Dashes.Length == 0) {
      this._Body(points, closed, pen, width);
      return;
    }

    var whole = new VectorPath();
    whole.MoveTo(points[0].X, points[0].Y);
    for (var i = 1; i < points.Count; ++i)
      whole.LineTo(points[i].X, points[i].Y);
    if (closed)
      whole.Close();

    var length = 0.0;
    for (var i = 1; i < points.Count; ++i)
      length += _Distance(points[i - 1], points[i]);

    var pattern = Array.ConvertAll(pen.Dashes, dash => dash * width);
    var period = 0.0;
    foreach (var dash in pattern)
      period += dash;

    // Dashes too fine to be told apart, or too many to be drawn, are a whole line.
    if (period * 4 < pattern.Length || length / period > 100_000) {
      this._Body(points, closed, pen, width);
      return;
    }

    foreach (var (xs, ys, _) in whole.Dashed(pattern, pen.DashOffset * width).SubPaths) {
      var dash = new List<(double X, double Y)>(xs.Length);
      for (var i = 0; i < xs.Length; ++i)
        dash.Add((xs.Span[i], ys.Span[i]));
      if (dash.Count < 2)
        continue;

      this._Body(dash, false, pen, width);
      if (dash[0] != points[0])
        this._Cap(dash[0], dash[1], pen.DashCap, null, width);
      if (dash[^1] != points[^1])
        this._Cap(dash[^1], dash[^2], pen.DashCap, null, width);
    }
  }

  private void _Body(List<(double X, double Y)> points, bool closed, EmfPen pen, double width) {
    if (pen.Stripes.Length < 2) {
      this._Band(points, closed, pen, width);
      return;
    }

    for (var i = 0; i + 1 < pen.Stripes.Length; i += 2) {
      var (from, to) = (pen.Stripes[i], pen.Stripes[i + 1]);
      if (to > from)
        this._Band(_Beside(points, closed, ((from + to) / 2 - 0.5) * width), closed, pen, (to - from) * width);
    }
  }

  private void _Band(List<(double X, double Y)> points, bool closed, EmfPen pen, double width) {
    var half = width / 2;
    var count = points.Count;
    for (var i = 0; i < (closed ? count : count - 1); ++i) {
      var (from, to) = (points[i], points[(i + 1) % count]);
      var length = _Distance(from, to);
      if (length <= 0)
        continue;

      var (nx, ny) = (-(to.Y - from.Y) / length * half, (to.X - from.X) / length * half);
      this._Polygon([(from.X + nx, from.Y + ny), (to.X + nx, to.Y + ny), (to.X - nx, to.Y - ny), (from.X - nx, from.Y - ny)]);
    }

    for (var i = closed ? 0 : 1; i < (closed ? count : count - 1); ++i)
      this._Join(points[(i + count - 1) % count], points[i], points[(i + 1) % count], half, pen);
  }

  private void _Join((double X, double Y) before, (double X, double Y) at, (double X, double Y) after, double half, EmfPen pen) {
    var (inLength, outLength) = (_Distance(before, at), _Distance(at, after));
    if (inLength <= 0 || outLength <= 0)
      return;

    var (ux, uy) = ((at.X - before.X) / inLength, (at.Y - before.Y) / inLength);
    var (vx, vy) = ((after.X - at.X) / outLength, (after.Y - at.Y) / outLength);
    var turn = ux * vy - uy * vx;
    var cosine = ux * vx + uy * vy;
    if (Math.Abs(turn) < 1e-9 && cosine > 0)
      return;

    // The corner opens on the side the line turns away from.
    var side = turn > 0 ? half : -half;
    var first = (X: at.X + uy * side, Y: at.Y - ux * side);
    var second = (X: at.X + vy * side, Y: at.Y - vx * side);
    if (pen.Join == EmfLineJoin.Round) {
      // The corners a flattened curve is made of are too blunt to need a disc each.
      if (cosine < 0.95)
        this._Disc(at, half);
      else
        this._Polygon([at, first, second]);
      return;
    }

    if (pen.Join == EmfLineJoin.Bevel || cosine <= -1 + 1e-9) {
      this._Polygon([at, first, second]);
      return;
    }

    // How far the tip lies from the corner, in halves of the width: one over the cosine of half the turn.
    var reach = Math.Sqrt(2 / (1 + cosine));
    var (mx, my) = ((first.X + second.X) / 2 - at.X, (first.Y + second.Y) / 2 - at.Y);
    var middle = Math.Sqrt(mx * mx + my * my);
    var (dx, dy) = (mx / middle, my / middle);
    if (reach <= pen.MiterLimit) {
      this._Polygon([at, first, (at.X + dx * reach * half, at.Y + dy * reach * half), second]);
      return;
    }

    // Too long: one kind falls back to a bevel, the other is cut off at the limit.
    var cut = Math.Max(pen.MiterLimit, 1) * half;
    if (pen.Join == EmfLineJoin.MiterClipped || cut <= middle) {
      this._Polygon([at, first, second]);
      return;
    }

    var share = (cut - middle) / (reach * half - middle);
    var tip = (X: at.X + dx * reach * half, Y: at.Y + dy * reach * half);
    this._Polygon([
      at, first,
      (first.X + (tip.X - first.X) * share, first.Y + (tip.Y - first.Y) * share),
      (second.X + (tip.X - second.X) * share, second.Y + (tip.Y - second.Y) * share),
      second
    ]);
  }

  /// <summary>How much of the line gives way to its end, in widths.</summary>
  private static double _Inset(EmfLineCap cap, EmfCustomCap? custom) => cap switch {
    EmfLineCap.ArrowAnchor => 1,
    EmfLineCap.Custom when custom != null => Math.Clamp(custom.Inset * custom.WidthScale, 0, 1000),
    _ => 0
  };

  private void _Cap((double X, double Y) end, (double X, double Y) inside, EmfLineCap cap, EmfCustomCap? custom, double width) {
    var length = _Distance(end, inside);
    if (length <= 0)
      return;

    // Along points out of the line, across to its left.
    var (ax, ay) = ((end.X - inside.X) / length * width, (end.Y - inside.Y) / length * width);
    var (cx, cy) = (-ay, ax);
    switch (cap) {
      case EmfLineCap.Square:
        this._Polygon([At(0, 0.5), At(0.5, 0.5), At(0.5, -0.5), At(0, -0.5)]);
        break;
      case EmfLineCap.Round:
        this._Disc(end, width / 2);
        break;
      case EmfLineCap.Triangle:
        this._Polygon([At(0, 0.5), At(0.5, 0), At(0, -0.5)]);
        break;
      case EmfLineCap.SquareAnchor: {
        var reach = Math.Sqrt(0.5);
        this._Polygon([At(-reach, reach), At(reach, reach), At(reach, -reach), At(-reach, -reach)]);
        break;
      }
      case EmfLineCap.RoundAnchor:
        this._Disc(end, width);
        break;
      case EmfLineCap.DiamondAnchor:
        this._Polygon([At(1, 0), At(0, 1), At(-1, 0), At(0, -1)]);
        break;
      case EmfLineCap.ArrowAnchor:
        this._Polygon([At(0, 0), At(-Math.Sqrt(3), 1), At(-Math.Sqrt(3), -1)]);
        break;
      case EmfLineCap.Custom when custom != null: {
        var scale = custom.WidthScale;
        var place = new Matrix2D(-cx * scale, -cy * scale, ax * scale, ay * scale, end.X, end.Y);
        var plain = new EmfPen { Width = 1, StartCap = _Plain(custom.StartCap), EndCap = _Plain(custom.EndCap), Join = custom.Join, MiterLimit = custom.MiterLimit };
        foreach (var (xs, ys, closed) in custom.Shape.Flatten(place).SubPaths) {
          var points = new List<(double X, double Y)>(xs.Length);
          for (var i = 0; i < xs.Length; ++i)
            points.Add((xs.Span[i], ys.Span[i]));

          if (custom.IsFilled)
            this._Polygon([.. points]);
          else
            this._Figure(points, closed, plain, width);
        }

        break;
      }
    }

    return;

    (double X, double Y) At(double along, double across) => (end.X + ax * along + cx * across, end.Y + ay * along + cy * across);
  }

  /// <summary>The ends inside a drawn end are never drawn ends themselves.</summary>
  private static EmfLineCap _Plain(EmfLineCap cap) => cap is EmfLineCap.Square or EmfLineCap.Round or EmfLineCap.Triangle ? cap : EmfLineCap.Flat;

  private static List<(double X, double Y)> _Shortened(List<(double X, double Y)> points, double by) {
    var from = 0;
    while (by > 0 && from + 1 < points.Count) {
      var length = _Distance(points[from], points[from + 1]);
      if (length > by) {
        var share = by / length;
        var start = (points[from].X + (points[from + 1].X - points[from].X) * share, points[from].Y + (points[from + 1].Y - points[from].Y) * share);
        return [start, .. points[(from + 1)..]];
      }

      by -= length;
      ++from;
    }

    return from == 0 ? points : points[from..];
  }

  /// <summary>The line that runs at a distance beside another.</summary>
  private static List<(double X, double Y)> _Beside(List<(double X, double Y)> points, bool closed, double distance) {
    var beside = new List<(double X, double Y)>(points.Count);
    for (var i = 0; i < points.Count; ++i) {
      var before = closed || i > 0 ? _Direction(points[(i + points.Count - 1) % points.Count], points[i]) : default;
      var after = closed || i + 1 < points.Count ? _Direction(points[i], points[(i + 1) % points.Count]) : before;
      if (before == default)
        before = after;

      var (nx, ny) = (-(before.Y + after.Y), before.X + after.X);
      var square = nx * nx + ny * ny;
      var scale = square < 0.1 ? 0 : 2 * distance / square;
      beside.Add((points[i].X + nx * scale, points[i].Y + ny * scale));
    }

    return beside;
  }

  private static (double X, double Y) _Direction((double X, double Y) from, (double X, double Y) to) {
    var length = _Distance(from, to);
    return length <= 0 ? default : ((to.X - from.X) / length, (to.Y - from.Y) / length);
  }

  private static double _Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

  private void _Disc((double X, double Y) centre, double radius) {
    var corners = Math.Clamp((int)Math.Ceiling(Math.PI / Math.Acos(1 - Math.Min(0.9, 0.1 / radius))), 8, 128);
    var points = new (double X, double Y)[corners];
    for (var i = 0; i < corners; ++i) {
      var (sin, cos) = Math.SinCos(2 * Math.PI * i / corners);
      points[i] = (centre.X + radius * cos, centre.Y + radius * sin);
    }

    this._Polygon(points);
  }

  private void _Polygon(ReadOnlySpan<(double X, double Y)> points) {
    if (points.Length < 3)
      return;

    var placed = new (double X, double Y)[points.Length];
    var area = 0.0;
    for (var i = 0; i < points.Length; ++i)
      placed[i] = this._toSurface.Apply(points[i].X, points[i].Y);
    for (var i = 0; i < placed.Length; ++i) {
      var (from, to) = (placed[i], placed[(i + 1) % placed.Length]);
      area += from.X * to.Y - to.X * from.Y;
    }

    if (area < 0)
      Array.Reverse(placed);

    this._outline.MoveTo(placed[0].X, placed[0].Y);
    for (var i = 1; i < placed.Length; ++i)
      this._outline.LineTo(placed[i].X, placed[i].Y);
    this._outline.Close();
  }
}
