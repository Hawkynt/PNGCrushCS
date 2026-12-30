using System;
using System.Collections.Generic;
using FileFormat.Core.Vector;

namespace FileFormat.Visio;

/// <summary>Follows the rows of a shape's geometry.</summary>
internal static class VisioOutline {

  /// <summary>Adds a section to an outline.</summary>
  /// <param name="rows">The steps.</param>
  /// <param name="path">The outline.</param>
  /// <param name="width">The width of the shape, which some points are shares of.</param>
  /// <param name="height">Its height.</param>
  /// <param name="paper">The corners of the page in the shape's coordinates, where endless lines end.</param>
  public static void Add(IEnumerable<VisioRow> rows, VisioPath path, double width, double height, IReadOnlyList<(double X, double Y)> paper) {
    var isFirst = true;
    List<(double X, double Y, double Weight)>? spline = null;
    var (knots, lastKnot, degree) = (new List<double>(), 0.0, 0);
    foreach (var row in rows) {
      var cells = row.Cells;
      var x = cells.Number(VisioCell.X, 0);
      var y = cells.Number(VisioCell.Y, 0);
      if (row.Type == VisioRowType.SplineKnot && spline != null) {
        spline.Add((x, y, 1));
        knots.Add(cells.Number(VisioCell.A, 0));
        continue;
      }

      EndSpline();
      if (isFirst && row.Type is not (VisioRowType.MoveTo or VisioRowType.RelMoveTo or VisioRowType.Ellipse or VisioRowType.InfiniteLine))
        path.MoveTo((0, 0));
      isFirst = false;

      switch (row.Type) {
        case VisioRowType.MoveTo:
          path.MoveTo((x, y));
          break;
        case VisioRowType.RelMoveTo:
          path.MoveTo(Share(x, y));
          break;
        case VisioRowType.LineTo:
          path.LineTo((x, y));
          break;
        case VisioRowType.RelLineTo:
          path.LineTo(Share(x, y));
          break;
        case VisioRowType.ArcTo:
          path.Bow((x, y), cells.Number(VisioCell.A, 0));
          break;
        case VisioRowType.EllipticalArcTo:
          path.ArcOver(Pair(VisioCell.A, VisioCell.B), (x, y), cells.Number(VisioCell.C, 0), cells.Number(VisioCell.D, 1));
          break;
        case VisioRowType.RelEllipticalArcTo: {
          var over = Pair(VisioCell.A, VisioCell.B);
          path.ArcOver(Share(over.X, over.Y), Share(x, y), cells.Number(VisioCell.C, 0), cells.Number(VisioCell.D, 1));
          break;
        }
        case VisioRowType.RelCubBezTo: {
          var (first, second) = (Pair(VisioCell.A, VisioCell.B), Pair(VisioCell.C, VisioCell.D));
          path.CurveTo(Share(first.X, first.Y), Share(second.X, second.Y), Share(x, y));
          break;
        }
        case VisioRowType.RelQuadBezTo: {
          var tip = Pair(VisioCell.A, VisioCell.B);
          tip = Share(tip.X, tip.Y);
          var (from, to) = (path.Current, Share(x, y));
          path.CurveTo((from.X + (tip.X - from.X) * 2 / 3, from.Y + (tip.Y - from.Y) * 2 / 3), (to.X + (tip.X - to.X) * 2 / 3, to.Y + (tip.Y - to.Y) * 2 / 3), to);
          break;
        }
        case VisioRowType.Ellipse: {
          var (a, b) = (Pair(VisioCell.A, VisioCell.B), Pair(VisioCell.C, VisioCell.D));
          var unit = new Matrix2D(a.X - x, a.Y - y, b.X - x, b.Y - y, x, y);
          path.MoveTo(a);
          path.ArcTo(unit, 0, 2 * Math.PI, a);
          break;
        }
        case VisioRowType.InfiniteLine:
          if (_AcrossPaper((x, y), Pair(VisioCell.A, VisioCell.B), paper) is { } line) {
            path.MoveTo(line.From);
            path.LineTo(line.To);
          }

          break;
        case VisioRowType.PolylineTo:
          foreach (var (px, py, _, _) in row.Curve?.Points ?? [])
            path.LineTo(OfCurve(row.Curve!, px, py));
          path.LineTo((x, y));
          break;
        case VisioRowType.NURBSTo when row.Curve is { Degree: > 0 } curve: {
          var points = new List<(double X, double Y, double Weight)> { (path.Current.X, path.Current.Y, cells.Number(VisioCell.D, 1)) };
          var own = new List<double> { cells.Number(VisioCell.C, 0) };
          foreach (var (px, py, knot, weight) in curve.Points) {
            var (cx, cy) = OfCurve(curve, px, py);
            points.Add((cx, cy, weight));
            own.Add(knot);
          }

          points.Add((x, y, cells.Number(VisioCell.B, 1)));
          own.Add(cells.Number(VisioCell.A, 0));
          own.Add(curve.LastKnot);
          path.Spline(points, own, curve.Degree);
          break;
        }
        case VisioRowType.NURBSTo:
          path.LineTo((x, y));
          break;
        case VisioRowType.SplineStart:
          spline = [(path.Current.X, path.Current.Y, 1), (x, y, 1)];
          knots = [cells.Number(VisioCell.B, 0), cells.Number(VisioCell.A, 0)];
          (lastKnot, degree) = (cells.Number(VisioCell.C, 0), cells.Integer(VisioCell.D, 3));
          break;
      }

      (double X, double Y) Pair(VisioCell first, VisioCell second) => (cells.Number(first, 0), cells.Number(second, 0));
    }

    EndSpline();

    (double X, double Y) Share(double x, double y) => (x * width, y * height);

    (double X, double Y) OfCurve(VisioCurve curve, double x, double y) => (curve.IsShareX ? x * width : x, curve.IsShareY ? y * height : y);

    void EndSpline() {
      if (spline != null) {
        knots.Add(lastKnot);
        path.Spline(spline, knots, degree);
      }

      spline = null;
    }
  }

  /// <summary>Where an endless line enters and leaves the page, or null where it misses it.</summary>
  private static ((double X, double Y) From, (double X, double Y) To)? _AcrossPaper((double X, double Y) a, (double X, double Y) b, IReadOnlyList<(double X, double Y)> paper) {
    var (dx, dy) = (b.X - a.X, b.Y - a.Y);
    if (dx == 0 && dy == 0)
      return null;

    var (least, most) = (double.MaxValue, double.MinValue);
    for (var i = 0; i < paper.Count; ++i) {
      var (from, to) = (paper[i], paper[(i + 1) % paper.Count]);
      var (ex, ey) = (to.X - from.X, to.Y - from.Y);
      var cross = dx * ey - dy * ex;
      if (Math.Abs(cross) < 1e-12)
        continue;

      var along = ((from.X - a.X) * ey - (from.Y - a.Y) * ex) / cross;
      var side = ((from.X - a.X) * dy - (from.Y - a.Y) * dx) / cross;
      if (side is >= -1e-9 and <= 1 + 1e-9)
        (least, most) = (Math.Min(least, along), Math.Max(most, along));
    }

    return most > least ? ((a.X + dx * least, a.Y + dy * least), (a.X + dx * most, a.Y + dy * most)) : null;
  }
}
