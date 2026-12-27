using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using FileFormat.ScientificVolume;

namespace FileFormat.MrTrix;

/// <summary>The text header of an MRtrix image, taken apart.</summary>
/// <param name="Dimensions">The size along every axis.</param>
/// <param name="VoxelSizes">The voxel size along every axis given.</param>
/// <param name="Layout">The <c>layout:</c> entries as MRtrix counts strides: ±(rank + 1), so <c>-0</c> is -1.</param>
/// <param name="DataType">What the voxels are stored as.</param>
/// <param name="Transform">The first three rows of the transform, or <c>null</c> where there is none.</param>
/// <param name="Scaling">The offset and the scale applied to every stored number, or <c>null</c>.</param>
/// <param name="Properties">Every other line in order, its key as written.</param>
/// <param name="Files">The <c>file:</c> entries: a name (<c>.</c> for this file) and a byte offset.</param>
/// <param name="Length">How many bytes the header takes up to and including its <c>END</c> line.</param>
public sealed record MrTrixHeader(
  int[] Dimensions, double[] VoxelSizes, int[] Layout, MrTrixDataType DataType, double[,]? Transform, (double Offset, double Scale)? Scaling,
  IReadOnlyList<KeyValuePair<string, string>> Properties, IReadOnlyList<(string Name, long Offset)> Files, int Length) {

  /// <summary>The first line of every MRtrix image.</summary>
  public const string Magic = "mrtrix image";

  /// <summary>The longest header read; real ones are a few kilobytes, the largest gradient tables some hundred.</summary>
  public const int LargestLength = 16 << 20;

  /// <summary>The most axes an image may have here.</summary>
  public const int MostAxes = 16;

  /// <summary>How many voxels there are in all.</summary>
  public long VoxelCount => this.Dimensions.Aggregate(1L, static (a, b) => a * b);

  /// <summary>How many bytes the voxels take.</summary>
  public long DataBytes => VolumeSamples.BytesFor(this.DataType.Type, this.VoxelCount);

  /// <summary>Whether the bytes open with the first line of an MRtrix image.</summary>
  public static bool StartsWithMagic(ReadOnlySpan<byte> data)
    => data.Length > Magic.Length && data.StartsWith("mrtrix image"u8) && data[Magic.Length] is (byte)'\n' or (byte)'\r' or (byte)' ' or (byte)'\t';

  /// <summary>Reads a header, or says what is wrong with it.</summary>
  /// <returns><c>null</c> where it is one, otherwise why not.</returns>
  public static string? TryParse(ReadOnlySpan<byte> data, out MrTrixHeader? header) {
    header = null;
    if (!StartsWithMagic(data))
      return $"An MRtrix image starts with the line \"{Magic}\".";

    int[]? dimensions = null;
    double[]? voxelSizes = null;
    string? layoutText = null, dataTypeText = null;
    double[]? scaling = null;
    var transform = new List<double[]>();
    var properties = new List<KeyValuePair<string, string>>();
    var files = new List<(string, long)>();

    var at = data.IndexOf((byte)'\n') + 1;
    var length = -1;
    while (at < data.Length && at <= LargestLength) {
      var end = data[at..].IndexOf((byte)'\n');
      var raw = end < 0 ? data[at..] : data.Slice(at, end);
      at = end < 0 ? data.Length : at + end + 1;

      var line = Encoding.UTF8.GetString(raw);
      var hash = line.IndexOf('#');
      if (hash >= 0)
        line = line[..hash];

      line = line.Trim();
      if (line == "END") {
        length = at;
        break;
      }

      var colon = line.IndexOf(':');
      if (colon <= 0)
        continue;

      var key = line[..colon].Trim();
      var value = line[(colon + 1)..].Trim();
      if (value.Length == 0)
        continue;

      switch (key.ToLowerInvariant()) {
        case "dim":
          dimensions = _Integers(value);
          if (dimensions == null)
            return $"\"dim: {value}\" is no list of sizes.";
          break;
        case "vox":
          voxelSizes = _Numbers(value);
          if (voxelSizes == null)
            return $"\"vox: {value}\" is no list of voxel sizes.";
          break;
        case "layout":
          layoutText = value;
          break;
        case "datatype":
          dataTypeText = value;
          break;
        case "scaling":
          scaling = _Numbers(value);
          if (scaling is not { Length: 2 })
            return $"\"scaling: {value}\" is not an offset and a scale.";
          break;
        case "transform":
          if (_Numbers(value) is not { } row)
            return $"\"transform: {value}\" is no row of numbers.";
          transform.Add(row);
          break;
        case "file":
          var parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
          var offset = 0L;
          if (parts.Length > 1 && !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out offset))
            return $"\"file: {value}\" has no byte offset.";
          files.Add((parts[0], offset));
          break;
        default:
          properties.Add(new(key, value));
          break;
      }
    }

    if (at > LargestLength && length < 0)
      return $"No END line within the first {LargestLength >> 20} MiB.";
    if (length < 0)
      length = data.Length;

    if (dimensions is not { Length: > 0 and <= MostAxes })
      return dimensions == null ? "The header has no \"dim:\" line." : $"An MRtrix image here has 1 to {MostAxes} axes, not {dimensions.Length}.";
    if (dimensions.Any(static d => d < 1))
      return $"Every size has to be at least 1, and \"dim\" gives {string.Join(",", dimensions)}.";
    if (voxelSizes == null)
      return "The header has no \"vox:\" line.";
    if (voxelSizes.Length < Math.Min(3, dimensions.Length) || voxelSizes.Any(static v => v < 0))
      return $"\"vox\" gives {voxelSizes.Length} voxel sizes for {dimensions.Length} axes, or one below zero.";
    if (dataTypeText == null)
      return "The header has no \"datatype:\" line.";
    if (MrTrixDataType.Parse(dataTypeText) is not { } dataType)
      return $"\"{dataTypeText}\" is no MRtrix data type.";
    if (layoutText == null)
      return "The header has no \"layout:\" line.";
    if (_Layout(layoutText, dimensions.Length) is not { } layout)
      return $"\"layout: {layoutText}\" does not give every axis a rank of its own.";
    if (files.Count == 0)
      return "The header has no \"file:\" line, which says where the voxels are.";

    double[,]? matrix = null;
    if (transform.Count > 0) {
      if (transform.Count < 3 || transform.Any(static row => row.Length != 4))
        return "A transform is three rows of four numbers.";

      matrix = new double[3, 4];
      for (var row = 0; row < 3; ++row)
        for (var column = 0; column < 4; ++column)
          matrix[row, column] = transform[row][column];
    }

    header = new(dimensions, voxelSizes, layout, dataType, matrix, scaling == null ? null : (scaling[0], scaling[1]), properties, files, length);
    var bytes = (Int128)header.VoxelCount * Math.Max(VolumeSamples.BytesPer(dataType.Type), 1);
    if (dimensions.Aggregate((Int128)1, static (a, b) => a * b) > int.MaxValue || bytes > int.MaxValue - 64)
      return $"An image of {string.Join("x", dimensions)} voxels is more than this reader holds.";

    return null;
  }

  /// <summary>Takes <c>+0,-1,+2</c> apart; every rank from 0 to the last axis has to appear once.</summary>
  private static int[]? _Layout(string text, int axes) {
    var parts = text.Split(',');
    if (parts.Length != axes)
      return null;

    var result = new int[axes];
    for (var i = 0; i < axes; ++i) {
      var part = parts[i].Trim();
      var isNegative = part.StartsWith('-');
      if (part.StartsWith('+') || isNegative)
        part = part[1..];
      if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var rank) || rank >= axes)
        return null;

      result[i] = isNegative ? -(rank + 1) : rank + 1;
    }

    return result.Select(Math.Abs).Distinct().Count() == axes ? result : null;
  }

  private static int[]? _Integers(string text) {
    var parts = text.Split(',');
    var result = new int[parts.Length];
    for (var i = 0; i < parts.Length; ++i)
      if (!int.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out result[i]))
        return null;

    return result;
  }

  private static double[]? _Numbers(string text) {
    var parts = text.Split(',');
    var result = new double[parts.Length];
    for (var i = 0; i < parts.Length; ++i)
      if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]))
        return null;

    return result;
  }

  /// <summary>
  /// Where every axis steps through the voxels, in voxels, and where voxel 0 is: the smallest rank steps by 1, the
  /// next by the size of the first, and so on; a negative axis runs backwards from its far end.
  /// </summary>
  public static (long[] Strides, long Start) StridesOf(int[] dimensions, int[] layout) {
    var strides = new long[dimensions.Length];
    var step = 1L;
    foreach (var axis in Enumerable.Range(0, dimensions.Length).OrderBy(a => Math.Abs(layout[a]))) {
      strides[axis] = layout[axis] < 0 ? -step : step;
      step *= dimensions[axis];
    }

    var start = 0L;
    for (var axis = 0; axis < dimensions.Length; ++axis)
      if (strides[axis] < 0)
        start -= strides[axis] * (dimensions[axis] - 1);

    return (strides, start);
  }
}
