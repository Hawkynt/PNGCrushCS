using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.ScientificVolume;

namespace FileFormat.MrTrix;

/// <summary>Writes MRtrix images the way <c>mrconvert</c> lays them out.</summary>
public static class MrTrixWriter {

  /// <summary>The main file: header and voxels for a <c>.mif</c>, under gzip where asked; the header alone for a <c>.mih</c>.</summary>
  /// <remarks>
  /// As MRtrix does, the voxels of a <c>.mif</c> start at the first multiple of four at least 18 bytes past
  /// <c>file: </c>, which leaves room for the offset and the <c>END</c> line.
  /// </remarks>
  public static byte[] ToBytes(MrTrixFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _Check(file);

    var text = new StringBuilder("mrtrix image\n");
    text.Append("dim: ").AppendJoin(',', file.Dimensions).Append('\n');
    text.Append("vox: ").AppendJoin(',', file.VoxelSizes.Select(_Number)).Append('\n');
    text.Append("layout: ").AppendJoin(',', file.Layout.Select(static l => (l < 0 ? "-" : "+") + (Math.Abs(l) - 1).ToString(CultureInfo.InvariantCulture))).Append('\n');
    text.Append("datatype: ").Append(file.DataType).Append('\n');
    if (file.Transform is { } transform)
      for (var row = 0; row < 3; ++row)
        text.Append("transform: ").AppendJoin(", ", Enumerable.Range(0, 4).Select(c => _Number(transform[row, c]))).Append('\n');
    if (file.Scaling is var (offset, scale) && (offset, scale) != (0, 1))
      text.Append("scaling: ").Append(_Number(offset)).Append(',').Append(_Number(scale)).Append('\n');
    foreach (var (key, value) in file.Properties)
      text.Append(key).Append(": ").Append(value).Append('\n');

    text.Append("file: ");
    if (file.DataFileName != null)
      return Encoding.UTF8.GetBytes(text.Append(file.DataFileName).Append('\n').ToString());

    var start = Encoding.UTF8.GetByteCount(text.ToString()) + 18;
    start += (4 - start % 4) % 4;
    text.Append(". ").Append(start.ToString(CultureInfo.InvariantCulture)).Append("\nEND\n");

    var header = Encoding.UTF8.GetBytes(text.ToString());
    var result = new byte[start + file.Data.Length];
    header.CopyTo(result, 0);
    file.Data.CopyTo(result, start);
    return file.IsCompressed ? VolumeGzip.Pack(result) : result;
  }

  /// <summary>Writes the voxels of a <c>.mih</c> into the file its header names, beside it.</summary>
  public static void WriteCompanions(MrTrixFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    if (file.DataFileName is { } name)
      File.WriteAllBytes(Path.Combine(target.DirectoryName ?? ".", name), file.Data);
  }

  private static void _Check(MrTrixFile file) {
    var axes = file.Dimensions.Length;
    if (axes is < 1 or > MrTrixHeader.MostAxes || file.Dimensions.Any(static d => d < 1))
      throw new ArgumentException($"An MRtrix image has 1 to {MrTrixHeader.MostAxes} axes of at least one voxel each.");
    if (file.VoxelSizes.Length != axes || file.Layout.Length != axes)
      throw new ArgumentException($"{axes} axes need as many voxel sizes and layout entries, and there are {file.VoxelSizes.Length} and {file.Layout.Length}.");
    if (file.Layout.Select(Math.Abs).Distinct().Count() != axes || file.Layout.Any(l => l == 0 || Math.Abs(l) > axes))
      throw new ArgumentException("The layout has to give every axis a rank of its own.");
    if (file.Data.Length != VolumeSamples.BytesFor(file.DataType.Type, file.VoxelCount))
      throw new ArgumentException($"An image of {string.Join("x", file.Dimensions)} voxels of type {file.DataType} takes {VolumeSamples.BytesFor(file.DataType.Type, file.VoxelCount)} bytes, and {file.Data.Length} were given.");
    if (file.DataFileName is { } name && (name.Length == 0 || name.Any(char.IsWhiteSpace) || name == "."))
      throw new ArgumentException($"\"{name}\" cannot name the data file of a header.");
    foreach (var (key, value) in file.Properties)
      if (key.Length == 0 || key.Contains(':') || key.Contains('\n') || key.Contains('#') || value.Contains('\n') || value.Contains('#') || value.Trim().Length == 0
          || key.Trim() != key || value.Trim() != value || _reserved.Contains(key.ToLowerInvariant()) || key == "END")
        throw new ArgumentException($"\"{key}: {value}\" cannot be a line of the header.");
  }

  /// <summary>The keys the header itself is made of, which a property cannot take.</summary>
  private static readonly string[] _reserved = ["dim", "vox", "layout", "datatype", "transform", "scaling", "file"];

  private static string _Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
