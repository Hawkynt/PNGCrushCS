using System;
using System.Buffers.Binary;
using System.Numerics;

namespace FileFormat.FreeSurferMgh;

/// <summary>The 284 bytes a volume opens with.</summary>
internal readonly record struct FreeSurferMghHeader(
  int Intent, int Width, int Height, int Depth, int Frames, FreeSurferMghDataType DataType, int DegreesOfFreedom, short RasFlag) {

  /// <summary>How long the header is, most of it unused.</summary>
  public const int Size = 284;

  /// <summary>How much of it has to be there to tell what the volume is.</summary>
  public const int EssentialSize = 30;

  /// <summary>Where the geometry begins, and behind it the room left for the future.</summary>
  public const int GeometryOffset = 30;

  /// <summary>How long the geometry is: fifteen numbers.</summary>
  public const int GeometrySize = 15 * sizeof(float);

  private const int _VERSION = 1;

  /// <summary>How many frames there are; a tensor has nine, whatever the file states.</summary>
  public int ActualFrames => FramesOf(this.DataType, this.Frames);

  /// <summary>How many bytes the voxels take.</summary>
  public Int128 VoxelBytes => (Int128)this.Width * this.Height * this.Depth * this.ActualFrames * BytesPerVoxel(this.DataType);

  public static int FramesOf(FreeSurferMghDataType type, int stated) => type == FreeSurferMghDataType.Tensor ? 9 : stated;

  /// <summary>How many bytes a voxel takes, or 0 for a type no volume has.</summary>
  public static int BytesPerVoxel(FreeSurferMghDataType type) => type switch {
    FreeSurferMghDataType.UChar => 1,
    FreeSurferMghDataType.Short or FreeSurferMghDataType.UShort => 2,
    FreeSurferMghDataType.Int or FreeSurferMghDataType.Float or FreeSurferMghDataType.Tensor => 4,
    FreeSurferMghDataType.FloatComplex => 8,
    _ => 0,
  };

  /// <summary>Reads the header, or says what is wrong with it.</summary>
  public static string? TryParse(ReadOnlySpan<byte> data, out FreeSurferMghHeader header) {
    header = default;
    if (data.Length < EssentialSize)
      return $"A FreeSurfer volume has a header of {Size} bytes, and here are {data.Length}.";

    // The version is the lowest byte; the two above it say what the volume is for, and the highest is unused.
    var version = BinaryPrimitives.ReadUInt32BigEndian(data);
    header = new(
      (int)(version >> 8), _Int(data, 4), _Int(data, 8), _Int(data, 12), _Int(data, 16),
      (FreeSurferMghDataType)_Int(data, 20), _Int(data, 24), BinaryPrimitives.ReadInt16BigEndian(data[28..]));

    if ((version & 0xFF) != _VERSION || version >> 24 != 0)
      return $"This is no FreeSurfer volume of version {_VERSION}: it opens with {version:X8}.";
    if (BytesPerVoxel(header.DataType) == 0)
      return $"FreeSurfer volumes with voxels of type {(int)header.DataType} do not exist.";
    if (header.Width < 1 || header.Height < 1 || header.Depth < 1 || header.ActualFrames < 1)
      return $"A volume of {header.Width}x{header.Height}x{header.Depth} voxels in {header.Frames} frames holds nothing.";
    if (header.VoxelBytes > Array.MaxLength)
      return $"A volume of {header.Width}x{header.Height}x{header.Depth} voxels in {header.ActualFrames} frames is larger than can be held.";

    return null;
  }

  private static int _Int(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data[offset..]);

  /// <summary>Writes the numbers in front of the geometry.</summary>
  public void WriteTo(Span<byte> target) {
    ReadOnlySpan<int> fields = [this.Intent << 8 | _VERSION, this.Width, this.Height, this.Depth, this.Frames, (int)this.DataType, this.DegreesOfFreedom];
    for (var i = 0; i < fields.Length; ++i)
      BinaryPrimitives.WriteInt32BigEndian(target[(i * sizeof(int))..], fields[i]);

    BinaryPrimitives.WriteInt16BigEndian(target[28..], this.RasFlag);
  }

  public static FreeSurferMghGeometry ReadGeometry(ReadOnlySpan<byte> data) => new(_Vector(data), _Vector(data[12..]), _Vector(data[24..]), _Vector(data[36..]), _Vector(data[48..]));

  private static Vector3 _Vector(ReadOnlySpan<byte> data)
    => new(BinaryPrimitives.ReadSingleBigEndian(data), BinaryPrimitives.ReadSingleBigEndian(data[4..]), BinaryPrimitives.ReadSingleBigEndian(data[8..]));

  public static void WriteGeometry(Span<byte> target, FreeSurferMghGeometry geometry) {
    ReadOnlySpan<Vector3> vectors = [geometry.Spacing, geometry.Column, geometry.Row, geometry.Slice, geometry.Center];
    for (var i = 0; i < vectors.Length; ++i)
      for (var axis = 0; axis < 3; ++axis)
        BinaryPrimitives.WriteSingleBigEndian(target[((i * 3 + axis) * sizeof(float))..], vectors[i][axis]);
  }
}
