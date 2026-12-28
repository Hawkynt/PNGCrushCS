using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Isis3;

namespace FileFormat.Hdf5;

/// <summary>What HDF-EOS5 says about a field: the names of its dimensions, and for a grid where it lies.</summary>
/// <param name="Dimensions">The names, in the order of the dataset.</param>
/// <param name="GeoTransform">The six terms GDAL uses, or <c>null</c>.</param>
/// <param name="Projection">How the grid is projected, as names and values of the file.</param>
internal sealed record Hdf5EosField(string[] Dimensions, double[]? GeoTransform, IReadOnlyList<(string Name, string Value)> Projection);

/// <summary>Reads the text in which NASA's Earth Observing System describes the grids and swaths of a file.</summary>
/// <remarks>Follows GDAL's <c>hdf5eosparser.cpp</c> (MIT). The text is written in the same language as an ISIS label.</remarks>
internal static class Hdf5Eos {

  private static readonly string[] _describing = ["Projection", "ProjParams", "ZoneCode", "SphereCode"];

  /// <summary>Finds the fields of a file by the paths of their datasets.</summary>
  /// <returns>Nothing where the file is not HDF-EOS5 or its description cannot be read.</returns>
  public static Dictionary<string, Hdf5EosField> ReadAll(Hdf5Group root) {
    var result = new Dictionary<string, Hdf5EosField>();
    try {
      if (_ReadText(root) is not { Length: > 0 } text)
        return result;

      var structure = Isis3LabelParser.Parse(Encoding.Latin1.GetBytes(text));
      _Add(result, structure.Section("GridStructure"), "GRIDS", "GridName", "Data Fields");
      _Add(result, structure.Section("SwathStructure"), "SWATHS", "SwathName", "Data Fields");
    } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
      // The datasets are as good without their description.
      result.Clear();
    }

    return result;
  }

  /// <summary>Joins the text, which is cut into pieces of 32000 bytes.</summary>
  private static string _ReadText(Hdf5Group root) {
    var result = new StringBuilder();
    for (var i = 0; root.Find($"/HDFEOS INFORMATION/StructMetadata.{i}") is Hdf5Dataset { Type.IsText: true, Count: 1 } piece; ++i)
      result.Append(Hdf5Numbers.ReadText(piece.Layout?.Storage, piece.Type, piece.ReadData()));

    return result.ToString();
  }

  private static void _Add(Dictionary<string, Hdf5EosField> fields, Isis3Section? structures, string kind, string nameKey, string folder) {
    foreach (var structure in structures?.Sections ?? []) {
      var name = structure.Keyword(nameKey)?.Value;
      var place = kind == "GRIDS" ? _PlaceOf(structure) : null;
      var axes = kind == "GRIDS" ? [] : _AxesOf(structure);
      var projection = kind == "GRIDS"
        ? _describing.Select(k => (k, string.Join(' ', structure.Keyword(k)?.Values ?? []))).Where(static p => p.Item2.Length > 0).ToArray()
        : [];
      foreach (var field in structure.Section("DataField")?.Sections ?? [])
        if (field.Keyword("DataFieldName")?.Value is { } title && field.Keyword("DimList") is { } dimensions)
          fields[$"/HDFEOS/{kind}/{name}/{folder}/{title}"] = new([.. dimensions.Values.Select(d => axes.GetValueOrDefault(d, d))], place, projection);
    }
  }

  /// <summary>Finds what plays the part of a grid's rows and columns in a swath: the dimensions its longitudes have.</summary>
  private static Dictionary<string, string> _AxesOf(Isis3Section swath) {
    var result = new Dictionary<string, string>();
    if (swath.Section("GeoField")?.Sections.FirstOrDefault(static f => f.Keyword("GeoFieldName")?.Value == "Longitude")?.Keyword("DimList")?.Values is not [var rows, var columns])
      return result;

    (result[rows], result[columns]) = ("YDim", "XDim");

    // The places may be fewer than the pixels, and have dimensions of their own then.
    foreach (var map in swath.Section("DimensionMap")?.Sections ?? [])
      if (map.Keyword("DataDimension")?.Value is { } data && map.Keyword("GeoDimension")?.Value is { } place)
        if (place == rows)
          result[data] = "YDim";
        else if (place == columns)
          result[data] = "XDim";

    return result;
  }

  private static double[]? _PlaceOf(Isis3Section grid) {
    double[]? Corner(string name) => grid.Keyword(name)?.Values is [var x, var y] && Hdf5Numbers.TryParse(x, out var left) && Hdf5Numbers.TryParse(y, out var top) ? [left, top] : null;

    var projection = grid.Keyword("Projection")?.Value;
    if (projection == null || !projection.StartsWith("HE5_GCTP_", StringComparison.Ordinal) || grid.Keyword("GridOrigin")?.Value is { Length: > 0 } and not "HE5_HDFE_GD_UL")
      return null;
    if (grid.Keyword("XDim")?.Number is not (> 0 and var width) || grid.Keyword("YDim")?.Number is not (> 0 and var height) || Corner("UpperLeftPointMtrs") is not { } first || Corner("LowerRightMtrs") is not { } last)
      return null;

    if (projection == "HE5_GCTP_GEO")
      (first, last) = ([_Degrees(first[0]), _Degrees(first[1])], [_Degrees(last[0]), _Degrees(last[1])]);

    return [first[0], (last[0] - first[0]) / width, 0, first[1], 0, (last[1] - first[1]) / height];
  }

  /// <summary>Takes apart degrees, minutes and seconds written as one number, DDDMMMSSS.SS.</summary>
  private static double _Degrees(double packed) {
    var value = Math.Abs(packed);
    var degrees = Math.Floor(value / 1000000);
    value -= degrees * 1000000;
    var minutes = Math.Floor(value / 1000);
    return Math.CopySign(degrees + minutes / 60 + (value - minutes * 1000) / 3600, packed);
  }

  /// <summary>Writes numbers so that they are read back the same.</summary>
  internal static string Join(IEnumerable<double> numbers) => string.Join(' ', numbers.Select(static n => n.ToString("R", CultureInfo.InvariantCulture)));
}
