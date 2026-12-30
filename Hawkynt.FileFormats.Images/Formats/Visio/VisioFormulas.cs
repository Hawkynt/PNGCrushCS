using System;
using System.Collections.Generic;
using System.Globalization;

namespace FileFormat.Visio;

/// <summary>Reads the functions that stand in cells for the points of a curve.</summary>
internal static class VisioFormulas {

  private const int _MaximumDegree = 64;

  /// <summary>The curve of <c>NURBS(…)</c> or <c>POLYLINE(…)</c>, or null for anything else.</summary>
  public static VisioCurve? Curve(string? formula) {
    if (formula == null)
      return null;

    var open = formula.IndexOf('(');
    var close = formula.LastIndexOf(')');
    if (open < 0 || close < open)
      return null;

    var numbers = new List<double>();
    foreach (var argument in formula[(open + 1)..close].Split(',')) {
      if (!double.TryParse(argument, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
        return null;

      numbers.Add(number);
    }

    var points = new List<(double, double, double, double)>();
    switch (formula[..open].Trim().ToUpperInvariant()) {
      case "NURBS" when numbers.Count >= 4 && numbers[1] is >= 1 and <= _MaximumDegree:
        for (var i = 4; i + 3 < numbers.Count; i += 4)
          points.Add((numbers[i], numbers[i + 1], numbers[i + 2], numbers[i + 3]));
        return new(numbers[2] == 0, numbers[3] == 0, points, numbers[0], (int)numbers[1]);
      case "POLYLINE" when numbers.Count >= 2:
        for (var i = 2; i + 1 < numbers.Count; i += 2)
          points.Add((numbers[i], numbers[i + 1], 0, 1));
        return new(numbers[0] == 0, numbers[1] == 0, points);
      default:
        return null;
    }
  }
}
