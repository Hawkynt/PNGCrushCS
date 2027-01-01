using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.DatumShiftGrid;

/// <summary>What the header of an ISG grid says about its values.</summary>
internal sealed class IsgGridHeader {

  /// <summary>What version 2.0 writes for a value that is unknown or does not apply.</summary>
  private const string _UNKNOWN = "---";
  private const string _DEFAULT_NO_DATA = "-9999.0000";
  private const int _KEYWORD_LENGTH = 14;
  private const int _NUMBER_LENGTH = 11;

  /// <summary>How far a distance worked out may lie from the rounded one a header states.</summary>
  private const double _STEP_TOLERANCE = 0.005;

  /// <summary>Keywords of version 2.0 that describe the model and hold for a picture of any size.</summary>
  private static readonly string[] _Descriptions = ["model name", "model year", "model type", "data type", "data units"];
  private static readonly string[] _References = ["ref ellipsoid", "ref frame", "height datum", "tide system"];

  private readonly Dictionary<string, string> _fields;
  private bool _startsInSouth;
  private bool _startsInEast;

  public int Columns { get; private init; }
  public int Rows { get; private init; }

  /// <summary>The number of a node without data, or <c>null</c>.</summary>
  public double? NoData { get; private init; }

  private IsgGridHeader(Dictionary<string, string> fields) => this._fields = fields;

  public static IsgGridHeader? TryParse(string text) {
    try {
      return Parse(text);
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static IsgGridHeader Parse(string text) {
    var fields = _Fields(text);
    if (fields.TryGetValue("data format", out var format) && !format.Equals("grid", StringComparison.OrdinalIgnoreCase) && format != _UNKNOWN)
      throw new InvalidDataException($"ISG data in the format '{format}' are points, not a grid.");

    return new(fields) {
      Columns = _Count(fields, "ncols"), Rows = _Count(fields, "nrows"),
      NoData = !fields.TryGetValue("nodata", out var blank) || blank.StartsWith("--", StringComparison.Ordinal) ? null
        : _Number(blank) ?? throw new InvalidDataException($"The ISG header's nodata '{blank}' is no number."),
      _startsInSouth = _Order(fields) is 2 or 3, _startsInEast = _Order(fields) is 1 or 3,
    };
  }

  private static Dictionary<string, string> _Fields(string text) {
    var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var line in text.Split('\n'))
      if (line.AsSpan().IndexOfAny(':', '=') is var at and > 0)
        fields[line[..at].Trim()] = line[(at + 1)..].Trim();

    return fields;
  }

  private static int _Count(Dictionary<string, string> fields, string name)
    => fields.TryGetValue(name, out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) && count > 0
      ? count
      : throw new InvalidDataException($"The ISG header's {name} is missing or no count.");

  private static double? _Number(string text)
    => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;

  /// <summary>The order of the values: 1 for rows from the east, 2 for the lowest row first, 3 for both.</summary>
  private static int _Order(Dictionary<string, string> fields) {
    if (!fields.TryGetValue("data ordering", out var text) || text == _UNKNOWN)
      return 0;

    // The description itself writes both "N-to-S, W-to-E" and "N-S, W-E".
    return text.Replace(" ", "").ToUpperInvariant().Replace("-TO-", "-") switch {
      "N-S,W-E" => 0,
      "N-S,E-W" => 1,
      "S-N,W-E" => 2,
      "S-N,E-W" => 3,
      _ => throw new InvalidDataException($"ISG data in the order '{text}' are not rows of a grid."),
    };
  }

  /// <summary>Turns values from the file's order into the one of pictures, or back.</summary>
  public void Reorder(Span<double> values) {
    if (this._startsInSouth && this._startsInEast) {
      values.Reverse();
      return;
    }

    if (!this._startsInSouth && !this._startsInEast)
      return;

    if (this._startsInSouth)
      values.Reverse();

    // Turning the grid around also turned every row.
    for (var y = 0; y < this.Rows; ++y)
      values.Slice(y * this.Columns, this.Columns).Reverse();
  }

  /// <summary>Whether a file with this header gives these values back.</summary>
  public bool Holds(double[] values) {
    foreach (var value in values)
      if (double.IsInfinity(value) || (double.IsNaN(value) ? this.NoData == null : value == this.NoData))
        return false;

    return true;
  }

  /// <summary>The south-western node and the distances between nodes in degrees.</summary>
  public (double South, double West, double LatitudeStep, double LongitudeStep)? Place()
    => this._Axis("lat", this.Rows) is var (south, latitudeStep) && this._Axis("lon", this.Columns) is var (west, longitudeStep)
      ? (south, west, latitudeStep, longitudeStep)
      : null;

  /// <summary>The first node of an axis and the distance to the next.</summary>
  /// <remarks>
  /// Version 1 states the edges of the outermost cells and version 2 the outermost nodes. Not every file keeps to it, so where
  /// the stated distance contradicts that, it decides. It is rounded to four digits in many files and worked out anew.
  /// </remarks>
  private (double First, double Step)? _Axis(string name, int count) {
    if (this._Angle(name + " min") is not { } minimum || this._Angle(name + " max") is not { } maximum || this._Angle("delta " + name) is not { } stated)
      return null;

    var span = maximum - minimum;
    if (!(span >= 0) || !(stated > 0))
      return null;

    var statesEdges = this._fields.TryGetValue("ISG format", out var version) && version.StartsWith('1');
    var (between, within) = (count > 1 ? span / (count - 1) : stated, span / count);
    var (usual, other) = statesEdges ? (within, between) : (between, within);
    if (Math.Abs(usual - stated) > _STEP_TOLERANCE * stated && Math.Abs(other - stated) < Math.Abs(usual - stated))
      statesEdges = !statesEdges;

    var step = statesEdges ? within : between;
    return step > 0 ? (statesEdges ? minimum + within / 2 : minimum, step) : null;
  }

  /// <summary>An angle in degrees, which may be written with the signs of degrees, minutes and seconds.</summary>
  private double? _Angle(string name) {
    if (!this._fields.TryGetValue(name, out var text))
      return null;
    if (_Number(text) is { } plain)
      return plain;

    var isNegative = text.StartsWith('-');
    var rest = isNegative ? text[1..] : text;
    var sum = 0d;
    foreach (var (sign, parts) in new[] { ('°', 1d), ('\'', 60d), ('"', 3600d) }) {
      var at = rest.IndexOf(sign);
      if (at < 0)
        continue;
      if (_Number(rest[..at]) is not (>= 0 and var number))
        return null;

      sum += number / parts;
      rest = rest[(at + 1)..];
    }

    return rest.Trim().Length > 0 || text.IndexOfAny(['°', '\'', '"']) < 0 ? null : isNegative ? -sum : sum;
  }

  /// <summary>A header of version 2.0 for a grid without a place, which keeps what another one says about the model.</summary>
  public static string Make(int columns, int rows, string? other) {
    var known = _Fields(other ?? "");
    foreach (var (old, name) in new[] { ("units", "data units"), ("reference", "ref ellipsoid") })
      if (known.TryGetValue(old, out var value))
        known.TryAdd(name, value.StartsWith("--", StringComparison.Ordinal) ? _UNKNOWN : value);

    var text = new StringBuilder();
    void Line(string name, string value) => text.Append(name.PadRight(_KEYWORD_LENGTH)).Append(" : ").Append(value).Append('\n');
    void Number(string name, string value) => text.Append(name.PadRight(_KEYWORD_LENGTH)).Append(" = ").Append(value.PadLeft(_NUMBER_LENGTH)).Append('\n');
    void Known(string name) => Line(name, known.TryGetValue(name, out var value) && value.Length > 0 ? value : _UNKNOWN);

    // Whole millionths of a degree, so that boundaries, distances and counts agree to the last digit.
    var step = (long)Math.Max(Math.Floor(DatumShiftPicture.DefaultStep(columns, rows) * 1e6), 1);
    string Degrees(long millionths) => (millionths / 1e6).ToString("F6", CultureInfo.InvariantCulture);

    foreach (var name in _Descriptions)
      Known(name);

    Line("data format", "grid");
    Line("data ordering", "N-to-S, W-to-E");
    foreach (var name in _References)
      Known(name);

    Line("coord type", "geodetic");
    Line("coord units", "deg");
    Line("map projection", _UNKNOWN);
    Known("EPSG code");
    Number("lat min", Degrees(0));
    Number("lat max", Degrees((rows - 1) * step));
    Number("lon min", Degrees(0));
    Number("lon max", Degrees((columns - 1) * step));
    Number("delta lat", Degrees(step));
    Number("delta lon", Degrees(step));
    Number("nrows", rows.ToString(CultureInfo.InvariantCulture));
    Number("ncols", columns.ToString(CultureInfo.InvariantCulture));
    Number("nodata", _DEFAULT_NO_DATA);
    text.Append("creation date".PadRight(_KEYWORD_LENGTH)).Append(" = ").Append(_UNKNOWN).Append('\n');
    Number("ISG format", "2.0");
    return text.ToString().TrimEnd('\n');
  }
}
