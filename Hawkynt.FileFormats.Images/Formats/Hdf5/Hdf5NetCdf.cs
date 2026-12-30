using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.NetCdf;

namespace FileFormat.Hdf5;

/// <summary>Sees netCDF-4 files, which are HDF5 files by certain rules, as what they are.</summary>
/// <remarks>
/// From Unidata's <em>NetCDF-4 Format Specification</em>. Dimensions are dimension scales, and a dataset names its own
/// in <c>DIMENSION_LIST</c>. A group sees the dimensions and variables of the groups around it.
/// </remarks>
internal static class Hdf5NetCdf {

  /// <summary>How the name of a dimension begins that has no coordinates.</summary>
  private const string _NO_VARIABLE = "This is a netCDF dimension but not a netCDF variable";

  /// <summary>What precedes the name of a variable that is called like a dimension and is not its coordinates.</summary>
  private const string _NO_COORDINATES = "_nc4_non_coord_";

  private static readonly HashSet<string> _reserved = ["CLASS", "NAME", "REFERENCE_LIST", "DIMENSION_LIST", "DIMENSION_LABELS", "_Netcdf4Dimid", "_Netcdf4Coordinates", "_nc3_strict", "_NCProperties"];

  /// <summary>Makes a netCDF file of every group that has something to show.</summary>
  /// <returns>Nothing where the file is no netCDF-4 file.</returns>
  public static NetCdfFile[] ReadAll(Hdf5Group root) {
    var datasets = root.Descend().OfType<Hdf5Dataset>().ToArray();
    return root.Attribute("_NCProperties") != null || Array.Exists(datasets, static d => d.Attribute("_Netcdf4Dimid") != null || d.Attribute("_Netcdf4Coordinates") != null || _HasNoVariable(d))
      ? [.. _Convert(root, [], [], datasets.ToDictionary(static d => d.Id)).Where(static f => f.Rasters.Count > 0)]
      : [];
  }

  private static bool _HasNoVariable(Hdf5Dataset dataset) => dataset.TextOf("NAME")?.StartsWith(_NO_VARIABLE, StringComparison.Ordinal) == true;

  private static IEnumerable<NetCdfFile> _Convert(Hdf5Group group, IReadOnlyList<NetCdfAttribute> outerAttributes, IReadOnlyList<NetCdfVariable> outerVariables, Dictionary<ulong, Hdf5Dataset> datasets) {
    var stack = new Stack<(Hdf5Group, IReadOnlyList<NetCdfAttribute>, IReadOnlyList<NetCdfVariable>, List<NetCdfDimension>)>([(group, outerAttributes, outerVariables, [])]);
    var seen = new HashSet<Hdf5Group>();
    while (stack.TryPop(out var next)) {
      var (at, inheritedAttributes, inherited, outerDimensions) = next;
      if (!seen.Add(at))
        continue;

      var dimensions = new List<NetCdfDimension>(outerDimensions);
      var own = at.Links.Select(static l => l.Target).OfType<Hdf5Dataset>().Distinct()
        .Where(static d => !_HasNoVariable(d)).Select(d => _Variable(d, dimensions, datasets)).OfType<NetCdfVariable>().ToArray();
      var ownAttributes = _Attributes(at);
      NetCdfAttribute[] attributes = [.. ownAttributes, .. inheritedAttributes.Where(a => !Array.Exists(ownAttributes, o => o.Name == a.Name))];

      // What is nearest is found first.
      NetCdfVariable[] variables = [.. own, .. inherited];
      yield return new() { Version = 5, Dimensions = dimensions, Attributes = attributes, Variables = variables, Inherited = inherited.ToHashSet() };
      foreach (var inner in at.Links.Select(static l => l.Target).OfType<Hdf5Group>().Reverse())
        stack.Push((inner, attributes, variables, dimensions));
    }
  }

  private static NetCdfVariable? _Variable(Hdf5Dataset dataset, List<NetCdfDimension> dimensions, Dictionary<ulong, Hdf5Dataset> datasets) {
    if (dataset.Dimensions is not { } lengths || _TypeOf(dataset.Type) is not { } type)
      return null;

    var ids = new int[lengths.Count];
    var names = _DimensionNames(dataset, datasets);
    for (var i = 0; i < ids.Length; ++i) {
      var length = lengths[i];

      // A dimension can have grown since a variable was written, which has fewer values then.
      var name = names[i] ?? $"phony_dim_{length}";
      ids[i] = dimensions.FindIndex(d => d.Name == name && d.Length == length);
      if (ids[i] >= 0)
        continue;

      ids[i] = dimensions.Count;
      dimensions.Add(new(name, length, dataset.MaximumDimensions?[i] == -1));
    }

    var title = dataset.Name;
    return new() {
      Name = title.StartsWith(_NO_COORDINATES, StringComparison.Ordinal) ? title[_NO_COORDINATES.Length..] : title,
      Type = type,
      DimensionIds = ids,
      Attributes = _Attributes(dataset),
      IsNeverFilled = dataset.IsNeverFilled,
      Source = () => _Turned(dataset),
    };
  }

  private static string?[] _DimensionNames(Hdf5Dataset dataset, Dictionary<ulong, Hdf5Dataset> datasets) {
    var result = new string?[dataset.Dimensions!.Count];
    if (dataset.Attribute("DIMENSION_LIST")?.FirstReferences is { } references && references.Length == result.Length)
      for (var i = 0; i < result.Length; ++i)
        result[i] = references[i] is { } id ? datasets.GetValueOrDefault(id)?.Name : null;
    else if (dataset.Attribute("_Netcdf4Coordinates")?.Numbers is { } numbers && numbers.Length == result.Length)
      for (var i = 0; i < result.Length; ++i)
        result[i] = datasets.Values.FirstOrDefault(d => d.Attribute("_Netcdf4Dimid")?.Number == numbers[i])?.Name;
    else if (dataset.Says("CLASS", "DIMENSION_SCALE") && result.Length > 0)
      result[0] = dataset.Name;

    return result;
  }

  private static NetCdfAttribute[] _Attributes(Hdf5Object from) => [.. from.Attributes.Where(static a => !_reserved.Contains(a.Name)).Select(_Attribute).OfType<NetCdfAttribute>()];

  private static NetCdfAttribute? _Attribute(Hdf5Attribute attribute) {
    if (attribute.Type.IsText)
      return NetCdfAttribute.Of(attribute.Name, attribute.Text ?? "");

    return _TypeOf(attribute.Type) is { } type ? new(attribute.Name, type, _Turned(attribute.Type, attribute.Data)) : null;
  }

  private static NetCdfType? _TypeOf(Hdf5DataType type) => type switch {
    { Class: Hdf5TypeClass.Text, Size: 1 } => NetCdfType.Char,
    { IsPlain: false } => null,
    { IsFraction: true } => type.Size switch {
      4 => NetCdfType.Float,
      8 => NetCdfType.Double,
      _ => null,
    },
    _ => (type.Size, type.IsSigned) switch {
      (1, true) => NetCdfType.Byte,
      (1, false) => NetCdfType.UByte,
      (2, true) => NetCdfType.Short,
      (2, false) => NetCdfType.UShort,
      (4, true) => NetCdfType.Int,
      (4, false) => NetCdfType.UInt,
      (8, true) => NetCdfType.Int64,
      (8, false) => NetCdfType.UInt64,
      _ => null,
    },
  };

  private static byte[] _Turned(Hdf5Dataset dataset) => _Turned(dataset.Type, dataset.ReadData());

  /// <summary>Puts the high byte first, as netCDF has it.</summary>
  private static byte[] _Turned(Hdf5DataType type, byte[] data) {
    if (type.Size == 1 || (type.Base ?? type).IsBigEndian)
      return data;

    var result = (byte[])data.Clone();
    for (var at = 0; at + type.Size <= result.Length; at += type.Size)
      result.AsSpan(at, type.Size).Reverse();

    return result;
  }
}
