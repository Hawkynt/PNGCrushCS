using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.ScientificVolume;

namespace FileFormat.Gipl;

/// <summary>Reads GIPL volumes, under gzip or not.</summary>
public static class GiplReader {

  public static GiplFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("GIPL volume not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static GiplFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static GiplFile FromSpan(ReadOnlySpan<byte> data) {
    var isCompressed = VolumeGzip.IsGzip(data);
    if (isCompressed) {
      if (GiplHeader.TryParse(VolumeGzip.Peek(data, GiplHeader.Size), out var peeked) is { } peekProblem)
        throw new InvalidDataException(peekProblem);

      // The header says how much there is; a stream that unpacks to much more is not this volume.
      return _Build(VolumeGzip.Unpack(data, GiplHeader.Size + peeked.VoxelBytes + (16 << 20)), true);
    }

    return _Build(data, false);
  }

  private static GiplFile _Build(ReadOnlySpan<byte> data, bool isCompressed) {
    if (GiplHeader.TryParse(data, out var header) is { } problem)
      throw new InvalidDataException(problem);

    var end = GiplHeader.Size + header.VoxelBytes;
    if (end > data.Length)
      throw new InvalidDataException($"A volume of {header.Width}x{header.Height}x{header.Depth}x{header.Frames} voxels of type {header.ImageType} takes {header.VoxelBytes} bytes, and here are {data.Length - GiplHeader.Size}.");

    var header256 = data[..GiplHeader.Size].ToArray();
    float Float(int at) => BinaryPrimitives.ReadSingleBigEndian(header256.AsSpan(at));
    double Double(int at) => BinaryPrimitives.ReadDoubleBigEndian(header256.AsSpan(at));

    var matrix = new float[20];
    for (var i = 0; i < matrix.Length; ++i)
      matrix[i] = Float(106 + i * 4);

    return new() {
      Width = header.Width,
      Height = header.Height,
      Depth = header.Depth,
      Frames = header.Frames,
      ImageType = header.ImageType,
      Spacing = [Float(10), Float(14), Float(18), Float(22)],
      PatientText = data.Slice(26, 80).ToArray(),
      Matrix = matrix,
      Orientation = data[186],
      Flag2 = data[187],
      Minimum = Double(188),
      Maximum = Double(196),
      Origin = [Double(204), Double(212), Double(220), Double(228)],
      PixelValueOffset = Float(236),
      PixelValueCalibration = Float(240),
      InterSliceGap = Float(244),
      UserDefined = Float(248),
      Magic = BinaryPrimitives.ReadUInt32BigEndian(data[GiplHeader.MagicOffset..]),
      Voxels = data[GiplHeader.Size..(int)end].ToArray(),
      TrailingData = data[(int)end..].ToArray(),
      IsCompressed = isCompressed,
    };
  }
}
