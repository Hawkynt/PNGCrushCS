using System;
using System.Globalization;
using System.Linq;

namespace FileFormat.NetCdf;

/// <summary>Finds out where a raster lies, as GDAL's netCDF driver does.</summary>
internal static class NetCdfPlace {

  /// <summary>The variable that describes the coordinate system of a raster, or <c>null</c>.</summary>
  public static NetCdfVariable? MappingOf(NetCdfFile file, NetCdfRaster raster) {
    var name = raster.Variable.TextOf("grid_mapping");
    if (name == null)
      return null;

    // Several systems may be named with their coordinates: "osgb: x y wgs84: lat lon".
    var tokens = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (name.Contains(':') && tokens.Length >= 3 && tokens.Length % 3 == 0)
      for (var i = 0; i < tokens.Length; i += 3)
        if (file.Dimensions.Any(d => d.Name == tokens[i + 1]) && file.Dimensions.Any(d => d.Name == tokens[i + 2])) {
          name = tokens[i].TrimEnd(':');
          break;
        }

    return file.Variable(name);
  }

  public static string? SystemOf(NetCdfVariable? mapping) => mapping?.TextOf("spatial_ref") ?? mapping?.TextOf("crs_wkt");

  /// <summary>The terms GDAL writes as text; they count only beside a coordinate system.</summary>
  private static string? _TermsOf(NetCdfVariable? mapping) => SystemOf(mapping) != null ? mapping!.TextOf("GeoTransform") : null;

  /// <summary>Whether GDAL wrote the file, whose bytes are without a sign then.</summary>
  public static bool IsFromGdal(NetCdfFile file, NetCdfVariable? mapping) => _IsFromNewGdal(file) || IsFromOldGdal(file, mapping);

  /// <summary>Whether GDAL wrote the file before version 1.9, when it still put the top row first.</summary>
  public static bool IsFromOldGdal(NetCdfFile file, NetCdfVariable? mapping) => !_IsFromNewGdal(file) && _TermsOf(mapping) != null;

  private static bool _IsFromNewGdal(NetCdfFile file)
    => file.Attribute("GDAL")?.Text is { } text && text.StartsWith("GDAL ", StringComparison.Ordinal)
      && Version.TryParse(new string([.. text.AsSpan(5).ToArray().TakeWhile(static c => char.IsAsciiDigit(c) || c == '.')]).TrimEnd('.'), out var version) && version >= new Version(1, 9);

  /// <summary>The variables with the coordinates of the columns and of the rows, where there are such.</summary>
  private static (NetCdfVariable? Columns, NetCdfVariable? Rows) _Coordinates(NetCdfFile file, NetCdfRaster raster) {
    var (column, row) = raster.AxisNames;
    var isLenient = raster.Variable.Attribute("res") != null && raster.Variable.Attribute("transform") != null || file.Attribute("GMT_version") != null;
    NetCdfVariable? Find(string name, params string[] names)
      => file.Variable(name) is { DimensionIds: [var id], Type: not NetCdfType.Char } variable && file.Dimensions[id].Name == name
        && (isLenient || NetCdfAxis.IsAny(variable) || names.Contains(name, StringComparer.OrdinalIgnoreCase)) ? variable : null;

    return (Find(column, "lon", "longitude"), Find(row, "lat", "latitude"));
  }

  /// <summary>Whether the coordinates of the rows grow from the first to the last, or <c>null</c> where there are none.</summary>
  /// <remarks>Before the values are read this is <c>null</c> too.</remarks>
  public static bool? IsAscending(NetCdfFile file, NetCdfRaster raster)
    => _Coordinates(file, raster).Rows is { } rows && rows.ReadNumbers() is { Length: > 1 } values && !double.IsNaN(values[0] - values[^1])
      ? _Unpacked(rows, values[0]) <= _Unpacked(rows, values[^1])
      : null;

  /// <summary>The six terms, or <c>null</c>.</summary>
  /// <remarks>What GDAL noted down counts more than what the coordinates give.</remarks>
  public static double[]? Find(NetCdfFile file, NetCdfRaster raster) => _Parse(_TermsOf(raster.Mapping)) ?? _OfCorners(raster) ?? _OfCoordinates(file, raster);

  private static double[]? _Parse(string? text) {
    var tokens = text?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
    var result = new double[6];
    if (tokens.Length != 6)
      return null;

    for (var i = 0; i < 6; ++i)
      if (!double.TryParse(tokens[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]))
        return null;

    return result;
  }

  private static double[]? _OfCorners(NetCdfRaster raster) {
    double? Corner(string name) => raster.Mapping?.Attribute(name)?.Number;
    return raster is { Width: > 1, Height: > 1 } && Corner("Northernmost_Northing") is { } north && Corner("Southernmost_Northing") is { } south
      && Corner("Easternmost_Easting") is { } east && Corner("Westernmost_Easting") is { } west
        ? _OfCenters(west, east, raster.Width, north, south, raster.Height)
        : null;
  }

  private static double[] _OfCenters(double left, double right, int width, double top, double bottom, int height) {
    var (x, y) = ((right - left) / (width - 1), (bottom - top) / (height - 1));
    return [left - x / 2, x, 0, top - y / 2, 0, y];
  }

  private static double[]? _OfCoordinates(NetCdfFile file, NetCdfRaster raster) {
    if (raster.Width < 2 || raster.Height < 2 || _Coordinates(file, raster) is not ({ } columns, { } rows))
      return null;

    var (x, y) = (columns.ReadNumbers(), rows.ReadNumbers());
    if (x.Length != raster.Width || y.Length != raster.Height)
      return null;

    var system = SystemOf(raster.Mapping);
    var projection = raster.Mapping?.TextOf("grid_mapping_name");
    var hasSystem = system != null || projection != null || raster.Variable.Attribute("crs") != null;
    if (!raster.IsTransposed) {
      // With a longitude and a latitude for each pixel those are what counts, unless the system is known.
      if (!hasSystem && _HasOtherCoordinates(file, raster, columns, rows))
        return null;
      if (NetCdfAxis.IsLongitude(columns))
        _CenterLongitudes(x);
    }

    if (!_IsEven(x, columns.Type) || !_IsEven(y, rows.Type) && (projection is not (null or "latitude_longitude") || !_IsNearlyEven(y)))
      return null;

    // GMT states the range itself, and whether it runs between the pixels' edges or their middles.
    var offset = file.Attribute("node_offset")?.Number;
    var isEdge = offset == 1;
    var (left, right) = _Range(columns, x, offset != null, ref isEdge);
    var (first, last) = _Range(rows, y, offset != null, ref isEdge);
    var (width, height) = (raster.Width - (isEdge ? 0 : 1), raster.Height - (isEdge ? 0 : 1));
    if (system == null) {
      var (toX, toY) = (_UnitOf(raster, columns), _UnitOf(raster, rows));
      (left, right, first, last) = (left * toX, right * toX, first * toY, last * toY);
    }

    var (top, bottom) = raster.IsTransposed || first > last ? (first, last) : (last, first);
    var (stepX, stepY) = ((right - left) / width, (bottom - top) / height);
    var half = isEdge ? 0 : 0.5;
    return [left - stepX * half, stepX, 0, top - stepY * half, 0, stepY];
  }

  private static bool _HasOtherCoordinates(NetCdfFile file, NetCdfRaster raster, NetCdfVariable columns, NetCdfVariable rows) {
    var names = raster.Variable.TextOf("coordinates") is { } text ? NetCdfRaster.Tokens(text)
      : file.Variable("lon") is { DimensionIds: [_, _] } lon && file.Variable("lat") is { DimensionIds: [_, _] } lat
        && lon.DimensionIds.SequenceEqual(lat.DimensionIds) && raster.Variable.DimensionIds.TakeLast(2).SequenceEqual(lon.DimensionIds) ? ["lon", "lat"]
      : [];
    var longitude = names.LastOrDefault(n => file.Variable(n) is { } v && NetCdfAxis.IsLongitude(v));
    var latitude = names.LastOrDefault(n => file.Variable(n) is { } v && !NetCdfAxis.IsLongitude(v) && NetCdfAxis.IsLatitude(v));
    return longitude != null && latitude != null && (longitude != columns.Name || latitude != rows.Name);
  }

  /// <summary>Brings longitudes from 180 to 540 down by a turn, and joins those that wrap around once.</summary>
  private static void _CenterLongitudes(double[] x) {
    if (Math.Min(x[0], x[^1]) > 180 && Math.Max(x[0], x[^1]) <= 540)
      for (var i = 0; i < x.Length; ++i)
        x[i] -= 360;

    if (x.Length == 2 || x[0] < x[^1] || x.Skip(1).Where((v, i) => v < x[i]).Count() != 1)
      return;

    var last = x[^1];
    for (var i = 0; i < x.Length; ++i)
      if (x[i] > last)
        x[i] -= 360;
  }

  private static (double Begin, double Middle, double End) _Steps(double[] values) {
    var middle = Math.Min(values.Length / 2, values.Length - 2);
    return (values[1] - values[0], values[middle + 1] - values[middle], values[^1] - values[^2]);
  }

  /// <summary>Whether the coordinates are as far apart at the start as in the middle and at the end.</summary>
  private static bool _IsEven(double[] values, NetCdfType type) {
    if (values.Length == 2)
      return true;

    var (begin, middle, end) = _Steps(values);
    var tolerance = (type == NetCdfType.Float ? 0.002 : 0.0005) * Math.Max(Math.Abs(begin), Math.Max(Math.Abs(middle), Math.Abs(end)));
    return Math.Abs(begin - end) <= tolerance && Math.Abs(begin - middle) <= tolerance && Math.Abs(middle - end) <= tolerance;
  }

  /// <summary>Whether latitudes are even to a tenth of a degree, as those of Gaussian grids are.</summary>
  private static bool _IsNearlyEven(double[] values) {
    var (begin, middle, end) = _Steps(values);
    return Math.Abs(begin - end) <= 0.1 && Math.Abs(begin - middle) <= 0.1 && Math.Abs(middle - end) <= 0.1;
  }

  private static double _Unpacked(NetCdfVariable variable, double value)
    => variable.Attribute("add_offset")?.Number is { } offset && variable.Attribute("scale_factor")?.Number is { } factor ? offset + value * factor : value;

  private static (double First, double Last) _Range(NetCdfVariable variable, double[] values, bool isStated, ref bool isEdge) {
    var (first, last) = (values[0], values[^1]);
    if (isStated && variable.Attribute("actual_range")?.Numbers is [var least, var most])
      (first, last) = (least - most) * (first - last) < 0 ? (most, least) : (least, most);
    else {
      isEdge = false;
      if (variable.Type == NetCdfType.Float)
        (first, last) = _Rounded(first, last, values.Length - 1);
    }

    return (_Unpacked(variable, first), _Unpacked(variable, last));
  }

  /// <summary>Takes back what single precision did to coordinates that are fractions like 0.01 apart.</summary>
  private static (double First, double Last) _Rounded(double first, double last, int intervals) {
    static bool IsAlmostWhole(double value) => Math.Abs(value - Math.Round(value, MidpointRounding.AwayFromZero)) <= 1e-3;

    var step = (last - first) / intervals;
    if (!(step > 0) || !IsAlmostWhole(1 / step))
      return (first, last);

    step = 1 / Math.Round(1 / step, MidpointRounding.AwayFromZero);
    if (!IsAlmostWhole(first / step) || !IsAlmostWhole(last / step))
      return (first, last);

    var (begin, end) = (Math.Round(first / step, MidpointRounding.AwayFromZero) * step, Math.Round(last / step, MidpointRounding.AwayFromZero) * step);
    return (float)begin == (float)first && (float)end == (float)last ? (begin, end) : (first, last);
  }

  /// <summary>What a coordinate is multiplied by to be in metres, where the projection is described by attributes only.</summary>
  private static double _UnitOf(NetCdfRaster raster, NetCdfVariable coordinates) {
    var units = coordinates.TextOf("units")?.ToLowerInvariant();
    return raster.Mapping?.TextOf("grid_mapping_name") switch {
      null or "latitude_longitude" => 1,
      "geostationary" when raster.Mapping.Attribute("perspective_point_height")?.Number is { } height => units switch {
        "microradian" => height * 0.000001,
        "rad" or "radian" => height,
        _ => _Metres(units),
      },
      _ => _Metres(units),
    };
  }

  private static double _Metres(string? units) => units is "km" or "kilometer" or "kilometre" or "kilometers" or "kilometres" ? 1000 : 1;
}
