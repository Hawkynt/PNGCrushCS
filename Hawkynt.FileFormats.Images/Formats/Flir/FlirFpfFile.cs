using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Flir;

/// <summary>What an FPF image's values measure, by the header's image type code.</summary>
public enum FlirFpfImageType { Temperature = 0, TemperatureDifference = 1, ObjectSignal = 2, ObjectSignalDifference = 3 }

/// <summary>How an FPF image stores each value.</summary>
public enum FlirFpfPixelFormat { UInt16 = 0, UInt32 = 1, Float32 = 2, Float64 = 3 }

/// <summary>A FLIR Public Format image: an already converted image (temperatures or object signal) behind an 892-byte
/// header of camera and object parameters.</summary>
/// <remarks>Field offsets from ExifTool's FPF table and tkimg's FPF reader. The values are exposed as stored; the
/// image is a projection: sixteen-bit grey for UInt16 data, 32-bit float grey for the others (UInt32 and Float64 values
/// may lose precision there, never in <see cref="Values"/>). The image type code is kept as a number, because vendor
/// headers name its codes differently. Read-only.</remarks>
[FormatMagicBytes([
  (byte)'F', (byte)'P', (byte)'F', (byte)' ', (byte)'P', (byte)'u', (byte)'b', (byte)'l', (byte)'i', (byte)'c', (byte)' ',
  (byte)'I', (byte)'m', (byte)'a', (byte)'g', (byte)'e', (byte)' ', (byte)'F', (byte)'o', (byte)'r', (byte)'m', (byte)'a', (byte)'t', 0x00
])]
[VerifiedBy(ConformanceOracle.None)] // Reader only; no writer oracle.
public sealed class FlirFpfFile : IImageFormatReader<FlirFpfFile>, IImageToRawImage<FlirFpfFile>, IImageInfoReader<FlirFpfFile> {

  public const int HeaderSize = 892;
  private const long _MaxPixels = 64L << 20;

  static string IImageFormatMetadata<FlirFpfFile>.PrimaryExtension => ".fpf";
  static string[] IImageFormatMetadata<FlirFpfFile>.FileExtensions => [".fpf"];
  static FlirFpfFile IImageFormatReader<FlirFpfFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);

  public int Version { get; init; }
  public int ImageType { get; init; }
  public FlirFpfPixelFormat PixelFormat { get; init; }
  public int Width { get; init; }
  public int Height { get; init; }
  public int ImageDataOffset { get; init; }
  public float Emissivity { get; init; }
  public float ObjectDistance { get; init; }
  public float ReflectedApparentTemperature { get; init; }
  public float AtmosphericTemperature { get; init; }
  public float RelativeHumidity { get; init; }
  public string CameraModel { get; init; } = string.Empty;
  /// <summary>Every stored value, row by row, at full precision.</summary>
  public double[] Values { get; init; } = [];
  /// <summary>The header bytes, up to the image data.</summary>
  public byte[] Header { get; init; } = [];

  private static bool _Little(ReadOnlySpan<byte> data) => (BinaryPrimitives.ReadUInt32LittleEndian(data[0x20..]) & 0xFFFF) != 0;

  public static FlirFpfFile FromSpan(ReadOnlySpan<byte> data) {
    var (little, version, offset, type, format, width, height) = _Header(data);
    var size = format switch { FlirFpfPixelFormat.UInt16 => 2, FlirFpfPixelFormat.UInt32 or FlirFpfPixelFormat.Float32 => 4, _ => 8 };
    var count = width * height;
    if (offset + (long)count * size > data.Length)
      throw new InvalidDataException($"FPF image data needs {(long)count * size} bytes at {offset}; the file holds {data.Length}.");
    var values = new double[count];
    var body = data[offset..];
    for (var i = 0; i < count; ++i) {
      var at = body[(i * size)..];
      values[i] = format switch {
        FlirFpfPixelFormat.UInt16 => little ? BinaryPrimitives.ReadUInt16LittleEndian(at) : BinaryPrimitives.ReadUInt16BigEndian(at),
        FlirFpfPixelFormat.UInt32 => little ? BinaryPrimitives.ReadUInt32LittleEndian(at) : BinaryPrimitives.ReadUInt32BigEndian(at),
        FlirFpfPixelFormat.Float32 => little ? BinaryPrimitives.ReadSingleLittleEndian(at) : BinaryPrimitives.ReadSingleBigEndian(at),
        _ => little ? BinaryPrimitives.ReadDoubleLittleEndian(at) : BinaryPrimitives.ReadDoubleBigEndian(at),
      };
    }

    var head = data[..HeaderSize].ToArray();
    float F(int at) => little ? BinaryPrimitives.ReadSingleLittleEndian(head.AsSpan(at)) : BinaryPrimitives.ReadSingleBigEndian(head.AsSpan(at));
    var model = head.AsSpan(0x78, 32);
    var nul = model.IndexOf((byte)0);
    return new() {
      Version = version,
      ImageType = type,
      PixelFormat = format,
      Width = width,
      Height = height,
      ImageDataOffset = offset,
      Emissivity = F(0x1E0),
      ObjectDistance = F(0x1E4),
      ReflectedApparentTemperature = F(0x1E8),
      AtmosphericTemperature = F(0x1EC),
      RelativeHumidity = F(0x1F0),
      CameraModel = Encoding.Latin1.GetString(nul < 0 ? model : model[..nul]).Trim(),
      Values = values,
      Header = data[..offset].ToArray(),
    };
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (_, _, _, _, format, width, height) = _Header(header);
      return new(width, height, format == FlirFpfPixelFormat.UInt16 ? 16 : 32, "Gray", format.ToString());
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static (bool Little, int Version, int Offset, int Type, FlirFpfPixelFormat Format, int Width, int Height) _Header(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || !data[..24].SequenceEqual("FPF Public Image Format\0"u8))
      throw new InvalidDataException("Not an FPF file, or its header is cut short.");
    var little = _Little(data);
    var head = data[..HeaderSize].ToArray();
    uint U32(int at) => little ? BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(at));
    int U16(int at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(at));
    var version = (int)U32(0x20);
    var offset = U32(0x24);
    var type = U16(0x28);
    var format = U16(0x2A);
    int width = U16(0x2C), height = U16(0x2E);
    if (format > 3)
      throw new InvalidDataException($"FPF pixel format {format} is not one of 0–3.");
    if (offset < 0x30 || offset > int.MaxValue)
      throw new InvalidDataException($"FPF image data offset {offset} is not plausible.");
    if (width < 1 || height < 1 || (long)width * height > _MaxPixels)
      throw new InvalidDataException($"FPF geometry {width}×{height} is not plausible.");
    return (little, version, (int)offset, type, (FlirFpfPixelFormat)format, width, height);
  }

  public static RawImage ToRawImage(FlirFpfFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.PixelFormat == FlirFpfPixelFormat.UInt16) {
      var grey = new byte[file.Values.Length * 2];
      for (var i = 0; i < file.Values.Length; ++i)
        BinaryPrimitives.WriteUInt16BigEndian(grey.AsSpan(i * 2), (ushort)file.Values[i]);
      return new() { Width = file.Width, Height = file.Height, Format = Core.PixelFormat.Gray16, PixelData = grey };
    }

    var floats = new byte[file.Values.Length * 4];
    for (var i = 0; i < file.Values.Length; ++i)
      BinaryPrimitives.WriteSingleLittleEndian(floats.AsSpan(i * 4), (float)file.Values[i]);
    return new() { Width = file.Width, Height = file.Height, Format = Core.PixelFormat.GrayF32, PixelData = floats };
  }
}
