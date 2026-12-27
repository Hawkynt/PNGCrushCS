using System;
using System.Collections.Generic;
using System.Text;

namespace FileFormat.EsriRaster;

/// <summary>The colour the <c>.clr</c> file beside a raster gives one value.</summary>
/// <param name="Value">The value, which may be negative.</param>
/// <param name="Red">Red, from 0 to 255.</param>
/// <param name="Green">Green, from 0 to 255.</param>
/// <param name="Blue">Blue, from 0 to 255.</param>
public readonly record struct EsriRasterColor(int Value, byte Red, byte Green, byte Blue) {

  /// <summary>Reads a colour map; lines that do not open with a number are comments, and so is what follows blue.</summary>
  internal static EsriRasterColor[] Parse(string? text) {
    var result = new List<EsriRasterColor>();
    Span<byte> components = stackalloc byte[3];
    foreach (var line in EsriRasterHeader.Lines(text)) {
      var tokens = EsriRasterHeader.Tokens(line);
      if (tokens.Length < 4 || !EsriRasterHeader.TryNumber(tokens[0], out var value) || value is not (>= int.MinValue and <= int.MaxValue))
        continue;

      var isColor = true;
      for (var i = 0; i < components.Length; ++i) {
        isColor &= EsriRasterHeader.TryNumber(tokens[i + 1], out var component);
        components[i] = (byte)Math.Clamp(component, 0, 255);
      }

      if (isColor)
        result.Add(new((int)value, components[0], components[1], components[2]));
    }

    return [.. result];
  }

  /// <summary>Writes a colour map the way GDAL does.</summary>
  internal static string Format(IEnumerable<EsriRasterColor> colors) {
    var text = new StringBuilder();
    foreach (var (value, red, green, blue) in colors)
      text.Append(value.ToString().PadLeft(3)).Append($" {red,3} {green,3} {blue,3}\n");

    return text.ToString();
  }
}
