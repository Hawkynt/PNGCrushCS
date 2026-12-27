using System;
using System.Collections.Generic;

namespace FileFormat.EsriRaster;

/// <summary>What the <c>.stx</c> file beside a raster says about one band.</summary>
/// <param name="Band">The band, counted from 1.</param>
/// <param name="Minimum">The smallest value.</param>
/// <param name="Maximum">The largest value.</param>
/// <param name="Mean">The mean value, where the file gives one.</param>
/// <param name="StandardDeviation">The standard deviation, where the file gives one.</param>
/// <param name="StretchMinimum">The value to be shown black, where the file gives one.</param>
/// <param name="StretchMaximum">The value to be shown white, where the file gives one.</param>
public readonly record struct EsriRasterStatistics(
  int Band, double Minimum, double Maximum, double? Mean = null, double? StandardDeviation = null, double? StretchMinimum = null, double? StretchMaximum = null) {

  /// <summary>Reads a statistics file; lines that do not open with a number are comments.</summary>
  internal static EsriRasterStatistics[] Parse(string? text) {
    var result = new List<EsriRasterStatistics>();
    foreach (var line in EsriRasterHeader.Lines(text)) {
      var tokens = EsriRasterHeader.Tokens(line);
      if (tokens.Length < 3 || !EsriRasterHeader.TryNumber(tokens[0], out var band) || band is not (>= 1 and <= int.MaxValue)
          || !EsriRasterHeader.TryNumber(tokens[1], out var minimum) || !EsriRasterHeader.TryNumber(tokens[2], out var maximum))
        continue;

      // A number sign stands for a value left out.
      double? Optional(int index) => index < tokens.Length && EsriRasterHeader.TryNumber(tokens[index], out var value) ? value : null;
      result.Add(new((int)band, minimum, maximum, Optional(3), Optional(4), Optional(5), Optional(6)));
    }

    return [.. result];
  }
}
