using System;
using System.Buffers.Binary;
using FileFormat.ScientificVolume;

namespace FileFormat.Gipl;

/// <summary>The 256-byte header of a GIPL volume, as ITK's <c>itkGiplImageIO.cxx</c> lays it out.</summary>
/// <remarks>
/// <code>
///   0   u16[4]  sizes along x, y, z, t
///   8   u16     image type
///  10   f32[4]  voxel sizes in mm
///  26   char[80] patient / text
/// 106   f32[20] matrix
/// 186   u8      orientation flag
/// 187   u8      flag 2
/// 188   f64     minimum
/// 196   f64     maximum
/// 204   f64[4]  origin
/// 236   f32     pixel value offset
/// 240   f32     pixel value calibration
/// 244   f32     inter-slice gap
/// 248   f32     user defined
/// 252   u32     magic: 0xEFFFE9B0 or 0x2AE389B8
/// </code>
/// All big-endian.
/// </remarks>
public readonly record struct GiplHeader(int Width, int Height, int Depth, int Frames, GiplImageType ImageType) {

  /// <summary>The size of the header.</summary>
  public const int Size = 256;

  /// <summary>The magic number ITK writes.</summary>
  public const uint Magic = 0xEFFFE9B0;

  /// <summary>The other magic number ITK and IRTK accept.</summary>
  public const uint Magic2 = 0x2AE389B8;

  /// <summary>Where the magic number is.</summary>
  public const int MagicOffset = 252;

  /// <summary>The magic number IRTK names for an extended header nobody describes.</summary>
  private const uint _MAGIC_EXTENDED = 815;

  /// <summary>How many voxels there are in all.</summary>
  public long VoxelCount => (long)this.Width * this.Height * this.Depth * this.Frames;

  /// <summary>How many bytes the voxels take.</summary>
  public long VoxelBytes => VolumeSamples.BytesFor(SampleTypeOf(this.ImageType), this.VoxelCount);

  /// <summary>Reads the header, or says what is wrong with it.</summary>
  /// <returns><c>null</c> where it is a header, otherwise why not.</returns>
  public static string? TryParse(ReadOnlySpan<byte> data, out GiplHeader header) {
    header = default;
    if (data.Length < Size)
      return $"A GIPL header has {Size} bytes, and here are {data.Length}.";

    var magic = BinaryPrimitives.ReadUInt32BigEndian(data[MagicOffset..]);
    if (magic == _MAGIC_EXTENDED)
      return "This GIPL volume has the extended header (magic 815), whose layout is not described anywhere.";
    if (magic is not (Magic or Magic2))
      return $"A GIPL header ends in 0x{Magic:X8} or 0x{Magic2:X8}, and this one in 0x{magic:X8}.";

    var code = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
    if (!Enum.IsDefined((GiplImageType)code))
      return code is 66 or 67 or 68 or 69 or 144 or 160 or 192 or 193
        ? $"GIPL image type {code} (a complex number or a 3-D vector) has no described layout; ITK refuses it too."
        : $"GIPL image type {code} is not one ITK or IRTK knows.";

    // A size of 0 is a missing axis, as ITK counts them.
    static int Axis(ReadOnlySpan<byte> data, int index) => Math.Max((int)BinaryPrimitives.ReadUInt16BigEndian(data[(index * 2)..]), 1);

    header = new(Axis(data, 0), Axis(data, 1), Axis(data, 2), Axis(data, 3), (GiplImageType)code);
    var bytes = (Int128)header.Width * header.Height * header.Depth * header.Frames * Math.Max(VolumeSamples.BytesPer(SampleTypeOf(header.ImageType)), 1);
    if (bytes > int.MaxValue - Size)
      return $"A volume of {header.Width}x{header.Height}x{header.Depth}x{header.Frames} voxels is more than this reader holds.";

    return null;
  }

  /// <summary>How a type is stored; a mask a byte a voxel.</summary>
  public static VolumeSampleType SampleTypeOf(GiplImageType type) => type switch {
    GiplImageType.Binary or GiplImageType.UChar => VolumeSampleType.UInt8,
    GiplImageType.Char => VolumeSampleType.Int8,
    GiplImageType.Short => VolumeSampleType.Int16,
    GiplImageType.UShort => VolumeSampleType.UInt16,
    GiplImageType.Int => VolumeSampleType.Int32,
    GiplImageType.UInt => VolumeSampleType.UInt32,
    GiplImageType.Float => VolumeSampleType.Float32,
    GiplImageType.Double => VolumeSampleType.Float64,
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
  };

  /// <summary>The image type for numbers of a type; what GIPL cannot hold becomes double precision.</summary>
  public static GiplImageType ImageTypeOf(VolumeSampleType type) => type switch {
    VolumeSampleType.Bit => GiplImageType.Binary,
    VolumeSampleType.UInt8 => GiplImageType.UChar,
    VolumeSampleType.Int8 => GiplImageType.Char,
    VolumeSampleType.Int16 => GiplImageType.Short,
    VolumeSampleType.UInt16 => GiplImageType.UShort,
    VolumeSampleType.Int32 => GiplImageType.Int,
    VolumeSampleType.UInt32 => GiplImageType.UInt,
    VolumeSampleType.Float32 => GiplImageType.Float,
    _ => GiplImageType.Double,
  };
}
