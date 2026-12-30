using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core.Vector;
using FileFormat.Emf;
using FileFormat.Svg;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>Makes paths of the attributes that describe them.</summary>
internal static class OdgPaths {

  /// <summary>The path of <c>svg:d</c>, its curves cut into lines fine enough for where it is brought to.</summary>
  public static EmfPath FromData(string? data, Matrix2D place, bool staysAfterClosing) {
    var path = new EmfPath();
    foreach (var (xs, ys, closed) in SvgPathData.Parse(data, place, staysAfterClosing).SubPaths) {
      var points = new (double X, double Y)[xs.Length];
      for (var i = 0; i < points.Length; ++i)
        points[i] = (xs.Span[i], ys.Span[i]);

      // A figure that ends where it began is a closed one, whether it says so or not.
      path.AddPolygon(points, closed || points.Length > 2 && points[0] == points[^1]);
    }

    return path;
  }

  /// <summary>The points of <c>draw:points</c>.</summary>
  public static EmfPath FromPoints(string? points, bool close) {
    var numbers = OdgUnits.Numbers(points);
    var path = new EmfPath();
    path.AddPolygon([.. Enumerable.Range(0, numbers.Length / 2).Select(i => (numbers[2 * i], numbers[2 * i + 1]))], close);
    return path;
  }

  /// <summary>Brings a view box onto a rectangle at the origin.</summary>
  /// <param name="viewBox">The view box.</param>
  /// <param name="width">How wide the rectangle is.</param>
  /// <param name="height">How high it is.</param>
  /// <param name="content">
  /// What is laid out in the view box. Some programs give its points as they lie on the page and the view
  /// box only as a measure of size. What reaches out of its view box therefore begins at the rectangle's corner.
  /// </param>
  public static Matrix2D FromViewBox(string? viewBox, double width, double height, EmfPath content) {
    var box = OdgUnits.Numbers(viewBox);
    if (box.Length < 4)
      return Matrix2D.Identity;

    var slack = Math.Max(Math.Abs(box[2]), Math.Abs(box[3])) / 100 + 1;
    if (content.Flatten(Matrix2D.Identity).Bounds is { } bounds && (bounds.MinX < box[0] - slack || bounds.MinY < box[1] - slack || bounds.MaxX > box[0] + box[2] + slack || bounds.MaxY > box[1] + box[3] + slack))
      (box[0], box[1]) = (bounds.MinX, bounds.MinY);

    // Flat shapes have a view box without a width or a height, and nothing to stretch that way.
    return Matrix2D.Translation(-box[0], -box[1]).Then(Matrix2D.Scaling(box[2] > 0 ? width / box[2] : 1, box[3] > 0 ? height / box[3] : 1));
  }

  /// <summary>A regular polygon or a star that touches the sides of a box.</summary>
  public static EmfPath Regular(int corners, double? sharpness, double width, double height) {
    corners = Math.Clamp(corners, 3, 1000);
    var points = new List<(double X, double Y)>();
    for (var i = 0; i < corners; ++i) {
      points.Add(At(i, 1));
      if (sharpness is { } share)
        points.Add(At(i + 0.5, 1 - Math.Clamp(share, 0, 1)));
    }

    var path = new EmfPath();
    path.AddPolygon([.. points]);
    return path;

    (double, double) At(double step, double reach) {
      var (sin, cos) = Math.SinCos(2 * Math.PI * step / corners);
      return (width / 2 * (1 + reach * sin), height / 2 * (1 - reach * cos));
    }
  }

  /// <summary>An ellipse, or the part of one its kind and its angles name.</summary>
  public static EmfPath Ellipse(string? kind, string? start, string? end, double width, double height) {
    var path = new EmfPath();
    if (kind is not ("section" or "cut" or "arc")) {
      path.AddEllipse(0, 0, width, height);
      return path;
    }

    // Degrees against the clock on a page whose y points down; from any start the way is no longer than once around.
    var from = -(OdgUnits.Angle(start, Math.PI / 180) ?? 0);
    var sweep = -(OdgUnits.Angle(end, Math.PI / 180) ?? 2 * Math.PI) - from;
    sweep %= 2 * Math.PI;
    if (sweep >= 0)
      sweep -= 2 * Math.PI;

    path.AddArc(0, 0, width, height, from, sweep, true);
    if (kind == "section")
      path.LineTo((width / 2, height / 2));
    if (kind != "arc")
      path.Close();
    return path;
  }
}
