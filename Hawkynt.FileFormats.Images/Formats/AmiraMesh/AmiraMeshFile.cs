using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.AmiraMesh;

/// <summary>A uniform lattice from an Amira/Avizo AmiraMesh <c>.am</c> file: a 2-D image or a 3-D volume.</summary>
/// <remarks>
/// <para>
/// The exact samples of the lattice are on <see cref="PixelData"/>, little-endian whatever the file
/// stored, x fastest, then y, then z, with the components of a voxel interleaved. Each z-slice is one
/// page of the multi-image contract, the way the other volume formats expose their planes.
/// </para>
/// <para>
/// A page is grey for one component, RGB for three and RGBA for four; any other component count shows
/// its first component as grey. <c>byte</c> comes out at eight bits, <c>short</c> and <c>ushort</c> at
/// sixteen (<c>short</c> offset by 32768), and <c>int</c>, <c>uint</c>, <c>float</c> and <c>double</c>
/// as 32-bit float with their values kept. A <c>byte</c> lattice with a <c>Materials</c> table is
/// indexed, coloured by the materials.
/// </para>
/// </remarks>
[FormatMagicBytes([0x23, 0x20, 0x41, 0x6D, 0x69, 0x72, 0x61, 0x4D, 0x65, 0x73, 0x68])]
[FormatMagicBytes([0x23, 0x20, 0x41, 0x76, 0x69, 0x7A, 0x6F])]
[FormatMimeType("application/x-amiramesh")]
public sealed class AmiraMeshFile :
  IImageFormatReader<AmiraMeshFile>, IImageToRawImage<AmiraMeshFile>,
  IImageFromRawImage<AmiraMeshFile>, IImageFormatWriter<AmiraMeshFile>,
  IImageInfoReader<AmiraMeshFile>, IMultiImageFileFormat<AmiraMeshFile> {

  static string IImageFormatMetadata<AmiraMeshFile>.PrimaryExtension => ".am";

  /// <remarks>
  /// Amira also saves lattices as <c>.grey</c>, which is claimed by the headerless raw greyscale
  /// format; such files are still recognised by their <c># AmiraMesh</c> signature.
  /// </remarks>
  static string[] IImageFormatMetadata<AmiraMeshFile>.FileExtensions => [".am", ".amiramesh", ".labels"];

  static FormatCapability IImageFormatMetadata<AmiraMeshFile>.Capabilities => FormatCapability.MultiImage;

  static bool? IImageFormatMetadata<AmiraMeshFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => AmiraMeshHeader.HasSignature(header) ? true : null;

  static AmiraMeshFile IImageFormatReader<AmiraMeshFile>.FromSpan(ReadOnlySpan<byte> data) => AmiraMeshReader.FromSpan(data);
  static byte[] IImageFormatWriter<AmiraMeshFile>.ToBytes(AmiraMeshFile file) => AmiraMeshWriter.ToBytes(file);

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Number of z-slices; 1 for a 2-D lattice.</summary>
  public int Depth { get; init; } = 1;

  public AmiraMeshDataType DataType { get; init; } = AmiraMeshDataType.Byte;

  /// <summary>Components per voxel: the <c>N</c> of <c>float[N]</c>.</summary>
  public int Components { get; init; } = 1;

  public AmiraMeshEncoding Encoding { get; init; } = AmiraMeshEncoding.BinaryLittleEndian;
  public AmiraMeshCompression Compression { get; init; } = AmiraMeshCompression.None;

  /// <summary>The name of the lattice's data field, e.g. <c>Data</c> or <c>Labels</c>.</summary>
  public string FieldName { get; init; } = "Data";

  /// <summary><c>BoundingBox xmin xmax ymin ymax zmin zmax</c>, or <see langword="null"/> when the file had none.</summary>
  public double[]? BoundingBox { get; init; }

  /// <summary>The <c>Materials</c> table of a label lattice.</summary>
  public IReadOnlyList<AmiraMeshMaterial> Materials { get; init; } = [];

  /// <summary>The samples, little-endian, x fastest, then y, then z, components interleaved.</summary>
  public byte[] PixelData { get; init; } = [];

  internal static int SizeOf(AmiraMeshDataType type) => type switch {
    AmiraMeshDataType.Byte => 1,
    AmiraMeshDataType.Short or AmiraMeshDataType.UShort => 2,
    AmiraMeshDataType.Double => 8,
    _ => 4,
  };

  internal static string NameOf(AmiraMeshDataType type) => type switch {
    AmiraMeshDataType.Byte => "byte",
    AmiraMeshDataType.Short => "short",
    AmiraMeshDataType.UShort => "ushort",
    AmiraMeshDataType.Int => "int",
    AmiraMeshDataType.UInt => "uint",
    AmiraMeshDataType.Float => "float",
    _ => "double",
  };

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var parsed = AmiraMeshHeader.Parse(header);
      var (field, width, height, depth, type) = AmiraMeshReader.Describe(parsed);
      var (format, _) = _PageFormat(type, field.Components, hasMaterials: false);
      return new(
        width,
        height,
        _BitsPerPixel(format),
        $"{NameOf(type)}{(field.Components > 1 ? $"[{field.Components}]" : "")}",
        field.CompressionName ?? (parsed.Encoding == AmiraMeshEncoding.Ascii ? "ASCII" : "none"),
        depth);
    } catch (Exception exception) when (exception is System.IO.InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static int ImageCount(AmiraMeshFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Depth;
  }

  public static RawImage ToRawImage(AmiraMeshFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(AmiraMeshFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (index < 0 || index >= file.Depth)
      throw new ArgumentOutOfRangeException(nameof(index), index, $"AmiraMesh lattice has {file.Depth} slices.");

    var size = SizeOf(file.DataType);
    var pixels = checked(file.Width * file.Height);
    var sliceBytes = checked((long)pixels * file.Components * size);
    var offset = index * sliceBytes;
    if (offset + sliceBytes > file.PixelData.LongLength)
      throw new System.IO.InvalidDataException("AmiraMesh lattice holds fewer samples than its dimensions require.");

    var slice = file.PixelData.AsSpan(checked((int)offset), checked((int)sliceBytes));
    var hasMaterials = file.Materials.Count > 0;
    var (format, channels) = _PageFormat(file.DataType, file.Components, hasMaterials);
    var output = new byte[checked(pixels * _BitsPerPixel(format) / 8)];
    var outSize = _BitsPerPixel(format) / 8 / channels;
    for (var p = 0; p < pixels; ++p)
      for (var c = 0; c < channels; ++c) {
        var sample = slice.Slice((p * file.Components + c) * size, size);
        var target = output.AsSpan((p * channels + c) * outSize, outSize);
        _Convert(file.DataType, sample, target);
      }

    if (format != PixelFormat.Indexed8)
      return new() { Width = file.Width, Height = file.Height, Format = format, PixelData = output };

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Indexed8,
      PixelData = output,
      Palette = _MaterialPalette(file.Materials),
      PaletteCount = 256,
    };
  }

  /// <summary>The page format for a sample type and component count, and how many components it shows.</summary>
  private static (PixelFormat Format, int Channels) _PageFormat(AmiraMeshDataType type, int components, bool hasMaterials) {
    var channels = components is 3 or 4 ? components : 1;
    var format = (type, channels) switch {
      (AmiraMeshDataType.Byte, 1) => hasMaterials ? PixelFormat.Indexed8 : PixelFormat.Gray8,
      (AmiraMeshDataType.Byte, 3) => PixelFormat.Rgb24,
      (AmiraMeshDataType.Byte, _) => PixelFormat.Rgba32,
      (AmiraMeshDataType.Short or AmiraMeshDataType.UShort, 1) => PixelFormat.Gray16,
      (AmiraMeshDataType.Short or AmiraMeshDataType.UShort, 3) => PixelFormat.Rgb48,
      (AmiraMeshDataType.Short or AmiraMeshDataType.UShort, _) => PixelFormat.Rgba64,
      (_, 1) => PixelFormat.GrayF32,
      (_, 3) => PixelFormat.RgbF32,
      _ => PixelFormat.RgbaF32,
    };
    return (format, channels);
  }

  private static int _BitsPerPixel(PixelFormat format) => format switch {
    PixelFormat.Gray8 or PixelFormat.Indexed8 => 8,
    PixelFormat.Gray16 => 16,
    PixelFormat.Rgb24 => 24,
    PixelFormat.Rgba32 or PixelFormat.GrayF32 => 32,
    PixelFormat.Rgb48 => 48,
    PixelFormat.Rgba64 => 64,
    PixelFormat.RgbF32 => 96,
    _ => 128,
  };

  /// <summary>One little-endian sample into one page sample: bytes as is, 16-bit big-endian, everything wider as float.</summary>
  private static void _Convert(AmiraMeshDataType type, ReadOnlySpan<byte> sample, Span<byte> target) {
    switch (type) {
      case AmiraMeshDataType.Byte:
        target[0] = sample[0];
        break;
      case AmiraMeshDataType.Short:
        BinaryPrimitives.WriteUInt16BigEndian(target, (ushort)(BinaryPrimitives.ReadInt16LittleEndian(sample) + 32768));
        break;
      case AmiraMeshDataType.UShort:
        BinaryPrimitives.WriteUInt16BigEndian(target, BinaryPrimitives.ReadUInt16LittleEndian(sample));
        break;
      case AmiraMeshDataType.Int:
        BinaryPrimitives.WriteSingleLittleEndian(target, BinaryPrimitives.ReadInt32LittleEndian(sample));
        break;
      case AmiraMeshDataType.UInt:
        BinaryPrimitives.WriteSingleLittleEndian(target, BinaryPrimitives.ReadUInt32LittleEndian(sample));
        break;
      case AmiraMeshDataType.Float:
        sample.CopyTo(target);
        break;
      default:
        BinaryPrimitives.WriteSingleLittleEndian(target, (float)BinaryPrimitives.ReadDoubleLittleEndian(sample));
        break;
    }
  }

  /// <summary>A grey ramp with each material's label value recoloured by its <c>Color</c>.</summary>
  private static byte[] _MaterialPalette(IReadOnlyList<AmiraMeshMaterial> materials) {
    var palette = new byte[256 * 3];
    for (var i = 0; i < 256; ++i)
      palette[i * 3] = palette[i * 3 + 1] = palette[i * 3 + 2] = (byte)i;

    foreach (var material in materials) {
      if (!material.HasColor || material.Id is < 0 or > 255)
        continue;

      palette[material.Id * 3] = _Channel(material.Red!.Value);
      palette[material.Id * 3 + 1] = _Channel(material.Green!.Value);
      palette[material.Id * 3 + 2] = _Channel(material.Blue!.Value);
    }

    return palette;
  }

  private static byte _Channel(float value) => (byte)Math.Clamp(MathF.Round(value * 255f), 0f, 255f);

  /// <summary>Writes a picture as a one-slice lattice, keeping its precision and its channels.</summary>
  /// <remarks>
  /// Grey stays grey at eight or sixteen bits, colour keeps three or four components, float pictures
  /// stay float. Anything else (indexed, packed, YUV) is written as eight-bit RGB or RGBA.
  /// </remarks>
  public static AmiraMeshFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var pixels = checked(image.Width * image.Height);

    var (type, components, source) = image.Format switch {
      PixelFormat.Gray8 => (AmiraMeshDataType.Byte, 1, image.PixelData),
      PixelFormat.Gray16 or PixelFormat.Gray10 => (AmiraMeshDataType.UShort, 1, image.EnsureFormat(PixelFormat.Gray16).PixelData),
      PixelFormat.Rgb48 => (AmiraMeshDataType.UShort, 3, image.PixelData),
      PixelFormat.Rgba64 => (AmiraMeshDataType.UShort, 4, image.PixelData),
      PixelFormat.GrayF32 => (AmiraMeshDataType.Float, 1, image.PixelData),
      PixelFormat.RgbF32 => (AmiraMeshDataType.Float, 3, image.PixelData),
      PixelFormat.RgbaF32 => (AmiraMeshDataType.Float, 4, image.PixelData),
      PixelFormat.Rgba32 or PixelFormat.Bgra32 or PixelFormat.Argb32 or PixelFormat.GrayAlpha16
        => (AmiraMeshDataType.Byte, 4, image.EnsureFormat(PixelFormat.Rgba32).PixelData),
      _ => (AmiraMeshDataType.Byte, 3, image.EnsureFormat(PixelFormat.Rgb24).PixelData),
    };

    var length = pixels * components * SizeOf(type);
    var samples = source.AsSpan(0, length).ToArray();

    // The deep PixelFormat buffers are big-endian; the lattice holds little-endian samples.
    if (type == AmiraMeshDataType.UShort)
      for (var i = 0; i < samples.Length; i += 2)
        (samples[i], samples[i + 1]) = (samples[i + 1], samples[i]);

    return new() {
      Width = image.Width,
      Height = image.Height,
      Depth = 1,
      DataType = type,
      Components = components,
      PixelData = samples,
    };
  }
}
