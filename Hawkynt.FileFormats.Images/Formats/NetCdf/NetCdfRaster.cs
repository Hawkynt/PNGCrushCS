using System;
using System.Collections.Generic;
using System.Linq;

namespace FileFormat.NetCdf;

/// <summary>A variable seen as a raster: which of its dimensions are columns and rows, what holds no data, and where it lies.</summary>
/// <remarks>
/// The rules are those of GDAL's netCDF driver (MIT), so that both see the same raster. The last dimension is the
/// columns and the one before it the rows, except where the bands are known to come last. All further dimensions make
/// bands. The first row of a variable is the southern one unless its coordinates say otherwise; bands are handed out
/// with the top row first.
/// </remarks>
public sealed class NetCdfRaster {

  private readonly NetCdfFile _file;
  private readonly int _columnAxis;
  private readonly int _rowAxis;
  private readonly long[] _lengths;
  private readonly long[] _steps;
  private readonly bool _isTopDown;
  private readonly (double Lowest, double Highest)? _validRange;

  internal NetCdfRaster(NetCdfFile file, NetCdfVariable variable) {
    this._file = file;
    this.Variable = variable;
    var ids = variable.DimensionIds;
    var names = ids.Select(id => file.Dimensions[id].Name).ToArray();
    this._lengths = ids.Select(id => file.Dimensions[id].Length).ToArray();
    var hasBandsLast = _HasBandsLast(file, variable, names);
    this._columnAxis = hasBandsLast ? 1 : ids.Count - 1;
    this._rowAxis = hasBandsLast ? 0 : ids.Count - 2;
    var (width, height) = (this._lengths[this._columnAxis], this._lengths[this._rowAxis]);
    this.IsTransposed = !hasBandsLast && file.Attribute("Conventions")?.Text is { } conventions && conventions.StartsWith("CF", StringComparison.OrdinalIgnoreCase)
      && NetCdfAxis.IsHorizontal(file, names[this._rowAxis]) && NetCdfAxis.IsVertical(file, names[this._columnAxis]);

    this._steps = new long[this._lengths.Length];
    var step = 1L;
    for (var i = this._steps.Length - 1; i >= 0; --i) {
      this._steps[i] = step;
      step = checked(step * this._lengths[i]);
    }

    this.Width = checked((int)width);
    this.Height = checked((int)height);
    this.Bands = width == 0 || height == 0 ? 0 : checked((int)(step / width / height));

    // The type and what lies outside the valid range lean on each other: 0 to 255 says a byte has no sign.
    var range = _StatedRange(variable);
    var mapping = NetCdfPlace.MappingOf(file, this);
    this.Mapping = mapping;
    this.IsUnsigned = variable.Type switch {
      NetCdfType.Byte => range switch {
        (0, 255) => true,
        (-128, 127) => false,
        null when variable.Attribute("_Unsigned") is { } sign => sign.Text is { } text && text.Equals("true", StringComparison.OrdinalIgnoreCase),
        _ => NetCdfPlace.IsFromGdal(file, mapping),
      },
      NetCdfType.Short or NetCdfType.Int or NetCdfType.Int64 => variable.Says("_Unsigned", "true"),
      var type => type == NetCdfType.Char || NetCdfNumbers.NeedsVersion5(type) && type != NetCdfType.Int64,
    };

    if (range is var (lowest, highest)) {
      (lowest, highest) = (this._WithoutSign(lowest), this._WithoutSign(highest));

      // Fractions for whole numbers are the range of what they stand for, not of what is stored.
      var isMeant = NetCdfNumbers.IsFloatingPoint(variable.Type) || _IsAlmostWhole(lowest) && _IsAlmostWhole(highest);
      this._validRange = isMeant && lowest <= highest ? (lowest, highest) : null;
    }

    this.NoData = _StatedMarker(variable) is { } marker ? this._WithoutSign(marker)
      : variable.IsNeverFilled || variable.Type is NetCdfType.Byte or NetCdfType.Char or NetCdfType.UByte ? null
      : this._WithoutSign(NetCdfNumbers.FillValue(variable.Type));
    this._isTopDown = this.IsTransposed || !(NetCdfPlace.IsAscending(file, this) ?? !NetCdfPlace.IsFromOldGdal(file, mapping));
  }

  /// <summary>The variable.</summary>
  public NetCdfVariable Variable { get; }

  /// <summary>How many columns there are.</summary>
  public int Width { get; }

  /// <summary>How many rows there are.</summary>
  public int Height { get; }

  /// <summary>How many bands the further dimensions make, the last of them varying fastest.</summary>
  public int Bands { get; }

  /// <summary>Whether whole numbers are without a sign, by their type or by what is said about them.</summary>
  public bool IsUnsigned { get; }

  /// <summary>Whether the longitudes run along the rows. The raster is handed out as it is stored then.</summary>
  public bool IsTransposed { get; }

  /// <summary>The value that stands for no data: the one stated, or else what values nobody wrote have; bytes have none of the latter.</summary>
  public double? NoData { get; }

  /// <summary>What a value is multiplied by to get what it stands for.</summary>
  public double ScaleFactor => this.Variable.Attribute("scale_factor")?.Number ?? 1;

  /// <summary>What is added after that.</summary>
  public double AddOffset => this.Variable.Attribute("add_offset")?.Number ?? 0;

  /// <summary>Where the raster lies as GDAL's six terms, or <c>null</c> where nothing says so.</summary>
  /// <remarks>
  /// A pixel's upper left corner is at x = [0] + column · [1] + row · [2] and y = [3] + column · [4] + row · [5].
  /// </remarks>
  public double[]? GeoTransform => NetCdfPlace.Find(this._file, this);

  /// <summary>The variable whose attributes describe the coordinate system, or <c>null</c>.</summary>
  public NetCdfVariable? Mapping { get; }

  /// <summary>The coordinate system as well-known text, where the file has it so.</summary>
  public string? CoordinateSystem => NetCdfPlace.SystemOf(this.Mapping);

  /// <summary>The names of the dimensions of the columns and the rows.</summary>
  internal (string Column, string Row) AxisNames
    => (this._file.Dimensions[this.Variable.DimensionIds[this._columnAxis]].Name, this._file.Dimensions[this.Variable.DimensionIds[this._rowAxis]].Name);

  /// <summary>The names of the dimensions that make the bands.</summary>
  internal IEnumerable<string> BandNames => this.Variable.DimensionIds.Where((_, i) => i != this._columnAxis && i != this._rowAxis).Select(id => this._file.Dimensions[id].Name);

  /// <summary>Whether a value holds no data: by the marker, by the valid range, or because it is no number.</summary>
  public bool IsNoData(double value) {
    if (double.IsNaN(value))
      return true;

    var isSingle = this.Variable.Type == NetCdfType.Float;
    return this.NoData is { } marker && (value == marker || isSingle && (float)value == (float)marker)
      || this._validRange is var (lowest, highest) && (value < (isSingle ? (float)lowest : lowest) || value > (isSingle ? (float)highest : highest));
  }

  /// <summary>What a stored value stands for.</summary>
  public double Unpack(double value) => value * this.ScaleFactor + this.AddOffset;

  /// <summary>Reads the numbers of a band as they are stored, top row first.</summary>
  /// <param name="band">The band, counted from 0.</param>
  public double[] ReadBand(int band) {
    if (band < 0 || band >= this.Bands)
      throw new ArgumentOutOfRangeException(nameof(band), band, $"The variable {this.Variable.Name} has {this.Bands} band(s).");

    var start = 0L;
    var rest = (long)band;
    for (var axis = this._lengths.Length - 1; axis >= 0; --axis)
      if (axis != this._columnAxis && axis != this._rowAxis) {
        (rest, var index) = Math.DivRem(rest, this._lengths[axis]);
        start += index * this._steps[axis];
      }

    var type = this.Variable.Type;
    var size = NetCdfNumbers.SizeOf(type);
    var data = this.Variable.Data;
    var columnStep = this._steps[this._columnAxis] * size;
    var result = new double[checked(this.Width * this.Height)];
    for (int row = 0, to = 0; row < this.Height; ++row) {
      var at = (start + (this._isTopDown ? row : this.Height - 1 - row) * this._steps[this._rowAxis]) * size;
      for (var column = 0; column < this.Width; ++column, at += columnStep)
        result[to++] = NetCdfNumbers.Read(data.AsSpan((int)at), type, this.IsUnsigned);
    }

    return result;
  }

  private double _WithoutSign(double value)
    => value < 0 && this.IsUnsigned && !NetCdfNumbers.IsFloatingPoint(this.Variable.Type) ? value + Math.Pow(2, NetCdfNumbers.SizeOf(this.Variable.Type) * 8) : value;

  private static bool _IsAlmostWhole(double value) => Math.Abs(Math.Round(value) - value) <= 1e-5;

  private static double? _StatedMarker(NetCdfVariable variable) => (variable.Attribute("_FillValue") ?? variable.Attribute("missing_value"))?.Number;

  private static (double, double)? _StatedRange(NetCdfVariable variable)
    => variable.Attribute("valid_range")?.Numbers is [var lowest, var highest] ? (lowest, highest)
      : variable.Attribute("valid_min")?.Number is { } least && variable.Attribute("valid_max")?.Number is { } most ? (least, most)
      : null;

  /// <summary>Whether the dimensions are rows, columns, bands, as those of some satellites' files are.</summary>
  private static bool _HasBandsLast(NetCdfFile file, NetCdfVariable variable, string[] names) {
    if (names.Length != 3)
      return false;
    if (names is ["number_of_lines", "pixels_per_line", _] or [_, _, "bands" or "band"])
      return true;

    // Longitudes and latitudes for every pixel show which two dimensions the pixels have.
    return Tokens(variable.TextOf("coordinates")) is { Length: 2 } coordinates
      && coordinates.Any(name => (NetCdfAxis.IsLongitude(file, name) || NetCdfAxis.IsLatitude(file, name))
        && file.Variable(name) is { DimensionIds: [var first, var second] } && first == variable.DimensionIds[0] && second == variable.DimensionIds[1]);
  }

  internal static string[] Tokens(string? text) => text?.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries) ?? [];

  /// <summary>Whether a variable can be seen as a raster at all.</summary>
  internal static bool IsRaster(NetCdfFile file, NetCdfVariable variable) {
    var ids = variable.DimensionIds;
    if (ids.Count < 2 || ids.Any(id => file.Dimensions[id].Length is 0))
      return false;

    // The number of records is only as good as the header while the values have not been looked at.
    var count = 1L;
    foreach (var id in ids) {
      var length = file.Dimensions[id].Length;
      if (length > int.MaxValue / count)
        return false;

      count *= length;
    }

    // Characters are words in rows, not pictures, unless their dimensions are places.
    return variable.Type != NetCdfType.Char
      || NetCdfAxis.IsHorizontal(file, file.Dimensions[ids[^1]].Name) || NetCdfAxis.IsVertical(file, file.Dimensions[ids[^2]].Name);
  }

  /// <summary>The rasters worth showing: without the coordinates and bounds of others, unless there is nothing else.</summary>
  internal static NetCdfRaster[] FindAll(NetCdfFile file) {
    var helpers = file.Variables.SelectMany(static v => Tokens(v.TextOf("coordinates")).Append(v.TextOf("bounds"))).ToHashSet();
    var candidates = file.Variables.Where(v => file.Inherited?.Contains(v) != true && IsRaster(file, v)).ToArray();
    var shown = Array.FindAll(candidates, v => !helpers.Contains(v.Name) && !v.Name.Contains("_node_coordinates") && !v.Name.Contains("_node_count"));
    return [.. (shown.Length > 0 ? shown : candidates).Select(v => new NetCdfRaster(file, v))];
  }
}
