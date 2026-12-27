using System;
using System.IO;
using System.Linq;
using FileFormat.ScientificVolume;

namespace FileFormat.MrTrix;

/// <summary>Reads MRtrix images: <c>.mif</c>, <c>.mif.gz</c>, and <c>.mih</c> with the files its header names.</summary>
public static class MrTrixReader {

  /// <summary>Reads an image by name; a <c>.mih</c> needs the data files beside it.</summary>
  public static MrTrixFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("MRtrix image not found.", file.FullName);

    var data = File.ReadAllBytes(file.FullName);
    var text = VolumeGzip.IsGzip(data) ? VolumeGzip.Unpack(data) : data;
    var header = _Header(text);
    if (header.Files.All(static f => f.Name == "."))
      return _Build(header, text, VolumeGzip.IsGzip(data));

    if (header.Files.Any(static f => f.Name == "."))
      throw new InvalidDataException("The header names this file and other files for the voxels at once.");

    // The voxels lie in the files named, one after the other, each from its offset.
    using var voxels = new MemoryStream();
    var share = header.DataBytes / header.Files.Count;
    if (share * header.Files.Count != header.DataBytes)
      throw new InvalidDataException($"{header.DataBytes} bytes of voxels do not split evenly over {header.Files.Count} files.");

    foreach (var (name, offset) in header.Files) {
      var path = Path.IsPathRooted(name) ? name : Path.Combine(file.DirectoryName ?? ".", name);
      var part = new FileInfo(path);
      if (!part.Exists)
        throw new FileNotFoundException($"The header puts the voxels into \"{name}\", which is not beside it.", path);
      if (part.Length < offset + share)
        throw new InvalidDataException($"\"{name}\" holds {part.Length} bytes, and {share} are wanted from {offset} on.");

      using var stream = part.OpenRead();
      stream.Position = offset;
      var buffer = new byte[share];
      stream.ReadExactly(buffer);
      voxels.Write(buffer);
    }

    return _Create(header, voxels.ToArray(), header.Files.Count == 1 ? header.Files[0].Name : null, false);
  }

  public static MrTrixFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads an image whose voxels are in the same bytes as its header.</summary>
  public static MrTrixFile FromSpan(ReadOnlySpan<byte> data) {
    var isCompressed = VolumeGzip.IsGzip(data);
    var text = isCompressed ? VolumeGzip.Unpack(data) : data;
    var header = _Header(text);
    if (header.Files.Any(static f => f.Name != "."))
      throw new InvalidDataException($"The voxels of this image are in \"{header.Files.First(static f => f.Name != ".").Name}\"; open the header by name with that file beside it.");

    return _Build(header, text, isCompressed);
  }

  private static MrTrixHeader _Header(ReadOnlySpan<byte> data) => MrTrixHeader.TryParse(data, out var header) is { } problem ? throw new InvalidDataException(problem) : header!;

  private static MrTrixFile _Build(MrTrixHeader header, ReadOnlySpan<byte> data, bool isCompressed) {
    if (header.Files.Count != 1)
      throw new InvalidDataException("An image in a single file has one \"file: .\" line.");

    var offset = header.Files[0].Offset;
    if (offset == 0 || offset < header.Length)
      throw new InvalidDataException($"The voxels are said to start at {offset}, inside the header of {header.Length} bytes.");
    if (offset + header.DataBytes > data.Length)
      throw new InvalidDataException($"An image of {string.Join("x", header.Dimensions)} voxels of type {header.DataType} takes {header.DataBytes} bytes from {offset} on, and the file has {data.Length} bytes.");

    return _Create(header, data.Slice((int)offset, (int)header.DataBytes).ToArray(), null, isCompressed);
  }

  private static MrTrixFile _Create(MrTrixHeader header, byte[] data, string? dataFileName, bool isCompressed) => new() {
    Dimensions = header.Dimensions,
    VoxelSizes = header.VoxelSizes,
    Layout = header.Layout,
    DataType = header.DataType,
    Transform = header.Transform,
    Scaling = header.Scaling,
    Properties = header.Properties,
    Data = data,
    DataFileName = dataFileName,
    IsCompressed = isCompressed,
  };
}
