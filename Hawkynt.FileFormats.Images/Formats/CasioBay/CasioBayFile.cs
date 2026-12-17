using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.CameraRaw;
using FileFormat.Core;

namespace FileFormat.CasioBay;

/// <summary>A headerless Casio Bayer sensor capture, identified by its exact byte count.</summary>
/// <remarks>
/// The size table and unpacking follow LibRaw. There is no signature or metadata in the file
/// itself, so identification is necessarily a heuristic. See SPEC.md for the known layouts.
/// </remarks>
[FormatDetectionPriority(1000)]
[FormatMimeType("image/x-raw-casio")]
public readonly record struct CasioBayFile : IImageFormatReader<CasioBayFile>, IImageToRawImage<CasioBayFile>, IImageInfoReader<CasioBayFile> {

  static string IImageFormatMetadata<CasioBayFile>.PrimaryExtension => ".bay";
  static string[] IImageFormatMetadata<CasioBayFile>.FileExtensions => [".bay"];

  /// <summary>Camera model inferred from file length.</summary>
  public string Model { get; init; }

  /// <summary>The full stored mosaic, including the masked margins.</summary>
  public CameraRawSensor Sensor { get; init; }

  public int Width => this.Sensor.Crop.Width;
  public int Height => this.Sensor.Crop.Height;

  // LibRaw identify.cpp: size, raw width and height, left/top/right/bottom margins,
  // load flags, filter byte, maximum deduction exponent, and model.
  private readonly record struct Layout(int Size, int Width, int Height, int Left, int Top,
    int Right, int Bottom, int Flags, byte Filter, int MaxExponent, string Model) {

    public int StoredBits => (int)((long)this.Size * 8 / (this.Width * this.Height));
    public int Shift => this.StoredBits == 16 ? (this.Flags >> 1) & 7 : 0;
    public int Bits => this.StoredBits - this.Shift;
    public int Stride => this.Size / this.Height;
    public string Codec => this.StoredBits switch {
      8 => "Casio 8-bit",
      16 => "Casio 16-bit aligned",
      _ => $"Casio {this.StoredBits}-bit packed",
    };
  }

  private static readonly Layout[] _Layouts = [
    new(1976352, 1632, 1211, 0, 2, 0, 1, 0, 0x94, 0, "QV-2000UX"),
    new(3217760, 2080, 1547, 0, 0, 10, 1, 0, 0x94, 0, "QV-3*00EX"),
    new(6218368, 2585, 1924, 0, 0, 9, 0, 0, 0x94, 0, "QV-5700"),
    new(7816704, 2867, 2181, 0, 0, 34, 36, 0, 0x16, 0, "EX-Z60"),
    new(2937856, 1621, 1208, 0, 0, 1, 0, 0, 0x94, 7, "EX-S20"),
    new(4948608, 2090, 1578, 0, 0, 32, 34, 0, 0x94, 7, "EX-S100"),
    new(6054400, 2346, 1720, 2, 0, 32, 0, 0, 0x94, 7, "QV-R41"),
    new(7426656, 2568, 1928, 0, 0, 0, 0, 0, 0x94, 0, "EX-P505"),
    new(7530816, 2602, 1929, 0, 0, 22, 0, 0, 0x94, 7, "QV-R51"),
    new(7542528, 2602, 1932, 0, 0, 32, 0, 0, 0x94, 7, "EX-Z50"),
    new(7562048, 2602, 1937, 0, 0, 25, 0, 0, 0x16, 7, "EX-Z500"),
    new(7753344, 2602, 1986, 0, 0, 32, 26, 0, 0x94, 7, "EX-Z55"),
    new(9313536, 2858, 2172, 0, 0, 14, 30, 0, 0x94, 7, "EX-P600"),
    new(10834368, 3114, 2319, 0, 0, 27, 0, 0, 0x94, 0, "EX-Z750"),
    new(10843712, 3114, 2321, 0, 0, 25, 0, 0, 0x94, 0, "EX-Z75"),
    new(10979200, 3114, 2350, 0, 0, 32, 32, 0, 0x94, 7, "EX-P700"),
    new(12310144, 3285, 2498, 0, 0, 6, 30, 0, 0x94, 0, "EX-Z850"),
    new(12489984, 3328, 2502, 0, 0, 47, 35, 0, 0x94, 0, "EX-Z8"),
    new(15499264, 3754, 2752, 0, 0, 82, 0, 0, 0x94, 0, "EX-Z1050"),
    new(18702336, 4096, 3044, 0, 0, 24, 0, 80, 0x94, 7, "EX-ZR100"),
    new(7684000, 2260, 1700, 0, 0, 0, 0, 13, 0x94, 0, "QV-4000"),
  ];

  private static Layout? _Identify(ReadOnlySpan<byte> data) {
    foreach (var layout in _Layouts) {
      if (layout.Size != data.Length)
        continue;

      // Only inspect signatures at recognized lengths, without allocating during ordinary detection.
      ReadOnlySpan<byte> jpeg = [0xFF, 0xD8, 0xFF];
      ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
      if (data.StartsWith(jpeg) || data.StartsWith(png) || data.StartsWith("BM"u8))
        return null;

      return layout;
    }

    return null;
  }

  /// <summary>Only a complete input at a known byte count can be recognized.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => _Identify(header) != null;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _Identify(header) is { } layout
      ? new(layout.Width - layout.Left - layout.Right, layout.Height - layout.Top - layout.Bottom,
        24, "RGB (Bayer)", layout.Codec)
      : null;

  /// <summary>Unpacks every photosite at its native precision, without scaling or demosaicing.</summary>
  public static CasioBayFile FromSpan(ReadOnlySpan<byte> data) {
    var layout = _Identify(data) ?? throw new InvalidDataException($"Unsupported Casio BAY data or byte count ({data.Length}).");
    var samples = new ushort[checked(layout.Width * layout.Height)];
    for (var y = 0; y < layout.Height; ++y) {
      var row = data.Slice(y * layout.Stride, layout.Stride);
      var target = samples.AsSpan(y * layout.Width, layout.Width);
      switch (layout.StoredBits) {
        case 8:
          for (var x = 0; x < target.Length; ++x)
            target[x] = row[x];
          break;
        case 16:
          for (var x = 0; x < target.Length; ++x)
            target[x] = (ushort)(BinaryPrimitives.ReadUInt16BigEndian(row[(2 * x)..]) >> layout.Shift);
          break;
        case 12 when (layout.Flags & 64) != 0:
          // EX-ZR100: each little-endian 24-bit word holds two 12-bit samples, in column order
          // opposite to the generic bit reservoir's extraction order.
          for (var x = 0; x < target.Length; x += 2) {
            var at = x / 2 * 3;
            var word = row[at] | row[at + 1] << 8 | row[at + 2] << 16;
            target[x] = (ushort)(word & 0xFFF);
            target[x + 1] = (ushort)(word >> 12);
          }
          break;
        case 10:
        case 12:
          _UnpackRow(row, target, layout.StoredBits);
          break;
        default:
          throw new InvalidDataException($"Unsupported Casio BAY packing ({layout.StoredBits} bits).");
      }
    }

    return new() {
      Model = layout.Model,
      Sensor = new() {
        Width = layout.Width, Height = layout.Height, Samples = samples, BitsPerSample = layout.Bits,
        CfaWidth = 2, CfaHeight = 2,
        CfaPattern = layout.Filter == 0x16 ? [2, 1, 1, 0] : [0, 1, 1, 2],
        WhiteLevel = (1 << layout.Bits) - (1 << layout.MaxExponent),
        CropLeft = layout.Left, CropTop = layout.Top,
        CropWidth = layout.Width - layout.Left - layout.Right,
        CropHeight = layout.Height - layout.Top - layout.Bottom,
        Codec = layout.Codec,
      },
    };
  }

  private static void _UnpackRow(ReadOnlySpan<byte> source, Span<ushort> target, int bits) {
    var buffer = 0u;
    var available = 0;
    var offset = 0;
    var mask = (1u << bits) - 1;
    for (var x = 0; x < target.Length; ++x) {
      while (available < bits) {
        buffer = (buffer << 8) | source[offset++];
        available += 8;
      }

      available -= bits;
      target[x] = (ushort)((buffer >> available) & mask);
    }
  }

  /// <summary>Develops the active sensor rectangle using the shared Bayer renderer.</summary>
  public static RawImage ToRawImage(CasioBayFile file) {
    var (width, height, rgb) = SensorRenderer.Render(file.Sensor);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }
}
