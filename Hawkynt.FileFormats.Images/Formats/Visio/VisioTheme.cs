using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace FileFormat.Visio;

/// <summary>The fill of a quick style: one colour, or a ramp.</summary>
/// <param name="Stops">The colours and where they are.</param>
/// <param name="Angle">The way the ramp goes, in radians with the clock from the right; null for one from the middle.</param>
internal sealed record VisioThemeFill(IReadOnlyList<(double Offset, int Colour)> Stops, double? Angle);

/// <summary>The colours quick styles refer to.</summary>
/// <remarks>Converted from libvisio's <c>VSDXTheme.cpp</c>; see the notice beside this file.</remarks>
internal sealed class VisioTheme {

  /// <summary>The colours that quick styles know by the numbers from nought.</summary>
  private static readonly string[] _Numbered = ["dk1", "lt1", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "bkgnd"];

  private readonly Dictionary<string, int> _colours = new(StringComparer.Ordinal);
  private readonly int?[][] _variations;
  private readonly (int Line, int Fill)[][] _styles;
  private readonly XElement[] _fills, _lines, _connectors;

  /// <summary>The typeface of running text, or null.</summary>
  public string? Typeface { get; }

  public VisioTheme(XElement root) {
    var scheme = _First(root, "clrScheme");
    foreach (var name in (ReadOnlySpan<string>)["dk1", "lt1", "dk2", "lt2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink", "bkgnd"])
      if (_First(scheme, name) is { } element && this._ColourIn(element) is { } colour)
        this._colours[name] = colour;

    this._variations = [.. _All(scheme, "variationClrScheme").Select(variation => Enumerable.Range(1, 7).Select(number => _First(variation, $"varColor{number}") is { } element ? this._ColourIn(element) : null).ToArray())];
    this._styles = [.. _All(root, "variationStyleScheme").Select(variation => _All(variation, "varStyle").Select(style => (Index(style, "lineIdx"), Index(style, "fillIdx"))).Take(4).ToArray())];
    this._fills = [.. _First(root, "fillStyleLst")?.Elements() ?? []];
    this._lines = [.. _First(root, "lnStyleLst")?.Elements() ?? []];
    this._connectors = [.. _First(root, "fmtConnectorScheme") is { } connectors ? _First(connectors, "lnStyleLst")?.Elements() ?? [] : []];
    this.Typeface = (string?)_First(_First(root, "minorFont"), "latin")?.Attribute("typeface") is { Length: > 0 } typeface ? typeface : null;

    static int Index(XElement style, string name) => int.TryParse((string?)style.Attribute(name), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 0;
  }

  private static XElement? _First(XElement? parent, string name) => parent?.Descendants().FirstOrDefault(element => element.Name.LocalName == name);

  private static IEnumerable<XElement> _All(XElement? parent, string name) => parent?.Descendants().Where(element => element.Name.LocalName == name) ?? [];

  /// <summary>The first colour below an element.</summary>
  /// <param name="element">The element.</param>
  /// <param name="own">The colour of the shape, which styles leave a place for.</param>
  private int? _ColourIn(XElement element, int? own = null) {
    foreach (var candidate in element.DescendantsAndSelf()) {
      var name = (string?)candidate.Attribute("val") ?? "";
      int? colour;
      switch (candidate.Name.LocalName) {
        case "srgbClr":
          colour = Of(name);
          break;
        case "sysClr":
          colour = Of((string?)candidate.Attribute("lastClr"));
          break;
        case "schemeClr":
          colour = name == "phClr" ? own : this._colours.TryGetValue(name, out var known) ? known : null;
          break;
        default:
          continue;
      }

      foreach (var change in candidate.Elements())
        if (colour is { } before && change.Name.LocalName is "tint" or "shade" && int.TryParse((string?)change.Attribute("val"), NumberStyles.None, CultureInfo.InvariantCulture, out var share))
          colour = _Mixed(before, Math.Clamp(share / 100000.0, 0, 1), change.Name.LocalName == "tint" ? 1 : 0);
      return colour;
    }

    return null;

    static int? Of(string? digits) => int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var colour) ? colour & 0xFFFFFF : null;
  }

  /// <summary>Mixes a colour with white or black, as light and not as numbers.</summary>
  private static int _Mixed(int colour, double share, double other) {
    var result = 0;
    for (var shift = 16; shift >= 0; shift -= 8) {
      var value = (colour >> shift & 0xFF) / 255.0;
      var light = (value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4)) * share + other * (1 - share);
      result |= (int)Math.Round(255 * (light <= 0.0031308 ? light * 12.92 : 1.055 * Math.Pow(light, 1 / 2.4) - 0.055)) << shift;
    }

    return result;
  }

  /// <summary>The colour of a quick style, or null for none.</summary>
  public int? Colour(int number, int variation) {
    if (number is >= 0 and < 100)
      return number < _Numbered.Length && this._colours.TryGetValue(_Numbered[number], out var colour) ? colour : null;
    if (number is not (>= 100 and <= 106 or >= 200 and <= 206) || this._variations.Length == 0)
      return null;

    return this._variations[(uint)variation < (uint)this._variations.Length ? variation : 0][number % 100];
  }

  /// <summary>The fill of a quick style, or null for none.</summary>
  /// <param name="matrix">Which fill: one of the theme's counting from one, or from 100 on one of the variation's.</param>
  /// <param name="variation">The variation.</param>
  /// <param name="own">The colour of the shape.</param>
  public VisioThemeFill? Fill(int matrix, int variation, int? own) {
    if (_At(this._fills, this._IndexOf(matrix, variation).Fill) is not { } fill)
      return null;

    if (fill.Name.LocalName != "gradFill")
      return this._ColourIn(fill, own) is { } colour ? new([(0, colour)], null) : null;

    var stops = new List<(double, int)>();
    foreach (var stop in _All(fill, "gs"))
      if (this._ColourIn(stop, own) is { } colour && double.TryParse((string?)stop.Attribute("pos"), NumberStyles.None, CultureInfo.InvariantCulture, out var position))
        stops.Add((Math.Clamp(position / 100000, 0, 1), colour));
    var angle = double.TryParse((string?)_First(fill, "lin")?.Attribute("ang"), NumberStyles.None, CultureInfo.InvariantCulture, out var turn) ? turn / 60000 * Math.PI / 180 : (double?)null;
    return stops.Count == 0 ? null : new(stops, angle);
  }

  /// <summary>The colour of the lines of a quick style, or null for none; connectors have styles of their own.</summary>
  public int? Line(int matrix, int variation, int? own, bool isConnector) => _At(isConnector ? this._connectors : this._lines, this._IndexOf(matrix, variation).Line) is { } line ? this._ColourIn(line, own) : null;

  private static XElement? _At(XElement[] list, int index) => index >= 1 && index <= list.Length ? list[index - 1] : null;

  private (int Line, int Fill) _IndexOf(int matrix, int variation) {
    if (matrix < 100)
      return (matrix, matrix);
    if (matrix is not (<= 103 or >= 200 and <= 203) || this._styles.Length == 0)
      return default;

    var styles = this._styles[(uint)variation < (uint)this._styles.Length ? variation : 0];
    return matrix % 100 < styles.Length ? styles[matrix % 100] : default;
  }
}
