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
public readonly record struct CasioBayFile : IImageFormatReader<CasioBayFile>, IImageToRawImage<CasioBayFile>,
  IImageInfoReader<CasioBayFile>, IImageFromRawImage<CasioBayFile>, IImageFormatWriter<CasioBayFile> {

  static string IImageFormatMetadata<CasioBayFile>.PrimaryExtension => ".bay";
  static string[] IImageFormatMetadata<CasioBayFile>.FileExtensions => [".bay"];
  static VideoMode[] IImageFormatMetadata<CasioBayFile>.VideoModes => _Modes;
  static byte[] IImageFormatWriter<CasioBayFile>.ToBytes(CasioBayFile file) => file.ToBytes();

  /// <summary>Camera model inferred from file length.</summary>
  public string Model { get; init; }

  /// <summary>The full stored mosaic, including the masked margins.</summary>
  public CameraRawSensor Sensor { get; init; }

  private byte[]? _UnusedBits { get; init; }
  private int _OriginalSize { get; init; }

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
    public int ActiveWidth => this.Width - this.Left - this.Right;
    public int ActiveHeight => this.Height - this.Top - this.Bottom;
    public int NominalWhite => (1 << this.Bits) - (1 << this.MaxExponent);
    public int SampleBytes => this.Width * this.StoredBits / 8;
    public int UnusedBytesPerRow => this.Shift > 0 ? this.Width : this.Stride - this.SampleBytes;
    public ReadOnlySpan<byte> Cfa => this.Filter == 0x16 ? [2, 1, 1, 0] : [0, 1, 1, 2];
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

  private static readonly VideoMode[] _Modes = Array.ConvertAll(_Layouts,
    static layout => new VideoMode(layout.Model, [(layout.ActiveWidth, layout.ActiveHeight)]));

  private static Layout? _BySize(int size) {
    foreach (var layout in _Layouts)
      if (layout.Size == size)
        return layout;

    return null;
  }

  private static Layout? _Identify(ReadOnlySpan<byte> data) {
    if (_BySize(data.Length) is not { } layout)
      return null;

    ReadOnlySpan<byte> jpeg = [0xFF, 0xD8, 0xFF];
    ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    return data.StartsWith(jpeg) || data.StartsWith(png) || data.StartsWith("BM"u8) ? null : layout;
  }

  /// <summary>Only a complete input at a known byte count can be recognized.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => _Identify(header) != null;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _Identify(header) is { } layout
      ? new(layout.ActiveWidth, layout.ActiveHeight,
        24, "RGB (Bayer)", layout.Codec)
      : null;

  /// <summary>Unpacks every photosite at its native precision, without scaling or demosaicing.</summary>
  public static CasioBayFile FromSpan(ReadOnlySpan<byte> data)
    => _Unpack(data, _Identify(data) ?? throw new InvalidDataException($"Unsupported Casio BAY data or byte count ({data.Length})."));

  /// <summary>Reads an explicitly identified Bayer dump, including any sample values that resemble a file signature.</summary>
  public static CasioBayFile FromSensorBytes(ReadOnlySpan<byte> data)
    => _Unpack(data, _BySize(data.Length) ?? throw new InvalidDataException($"Unsupported Casio BAY byte count ({data.Length})."));

  private static CasioBayFile _Unpack(ReadOnlySpan<byte> data, Layout layout) {
    var samples = new ushort[checked(layout.Width * layout.Height)];
    var unused = layout.UnusedBytesPerRow == 0 ? null : new byte[layout.UnusedBytesPerRow * layout.Height];
    for (var y = 0; y < layout.Height; ++y) {
      var row = data.Slice(y * layout.Stride, layout.Stride);
      var target = samples.AsSpan(y * layout.Width, layout.Width);
      var reserved = unused.AsSpan(y * layout.UnusedBytesPerRow, layout.UnusedBytesPerRow);
      switch (layout.StoredBits) {
        case 8:
          for (var x = 0; x < target.Length; ++x)
            target[x] = row[x];
          break;
        case 16:
          for (var x = 0; x < target.Length; ++x) {
            var word = BinaryPrimitives.ReadUInt16BigEndian(row[(2 * x)..]);
            target[x] = (ushort)(word >> layout.Shift);
            reserved[x] = (byte)(word & ((1 << layout.Shift) - 1));
          }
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
          row[layout.SampleBytes..].CopyTo(reserved);
          break;
        default:
          throw new InvalidDataException($"Unsupported Casio BAY packing ({layout.StoredBits} bits).");
      }
    }

    return new() {
      Model = layout.Model, Sensor = _CreateSensor(layout, samples),
      _UnusedBits = unused, _OriginalSize = layout.Size,
    };
  }

  private static CameraRawSensor _CreateSensor(Layout layout, ushort[] samples) => new() {
    Width = layout.Width, Height = layout.Height, Samples = samples, BitsPerSample = layout.Bits,
    CfaWidth = 2, CfaHeight = 2, CfaPattern = layout.Cfa.ToArray(), WhiteLevel = layout.NominalWhite,
    CropLeft = layout.Left, CropTop = layout.Top, CropWidth = layout.ActiveWidth, CropHeight = layout.ActiveHeight,
    Codec = layout.Codec,
  };

  /// <summary>Builds a sensor mosaic for the Casio model with this active image size.</summary>
  public static CasioBayFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var layout = Array.Find(_Layouts, layout => layout.ActiveWidth == image.Width && layout.ActiveHeight == image.Height);
    if (layout.Size == 0)
      throw new ArgumentOutOfRangeException(nameof(image), $"No Casio BAY model has an active size of {image.Width}×{image.Height}.");

    image = image.EnsureFormat(PixelFormat.Rgb24);
    var scale = new ushort[256];
    for (var i = 0; i < scale.Length; ++i) {
      var value = i / 255.0;
      var linear = value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
      scale[i] = (ushort)Math.Round(linear * layout.NominalWhite);
    }

    var samples = new ushort[layout.Width * layout.Height];
    var cfa = layout.Cfa;
    for (var y = 0; y < image.Height; ++y) {
      var sy = y + layout.Top;
      for (var x = 0; x < image.Width; ++x) {
        var sx = x + layout.Left;
        var color = cfa[(sy & 1) * 2 + (sx & 1)];
        samples[sy * layout.Width + sx] = scale[image.PixelData[(y * image.Width + x) * 3 + color]];
      }
    }

    return new() { Model = layout.Model, Sensor = _CreateSensor(layout, samples) };
  }

  /// <summary>Packs the complete native mosaic and retains reserved bits from a decoded file.</summary>
  public byte[] ToBytes() {
    var model = this.Model;
    var layout = Array.Find(_Layouts, layout => string.Equals(layout.Model, model, StringComparison.OrdinalIgnoreCase));
    if (layout.Size == 0)
      throw new InvalidDataException($"Unsupported Casio BAY camera model '{model}'.");

    var sensor = this.Sensor;
    if (sensor == null || sensor.Width != layout.Width || sensor.Height != layout.Height || sensor.Channels != 1
        || sensor.BitsPerSample != layout.Bits || sensor.Samples.Length != layout.Width * layout.Height
        || sensor.CfaWidth != 2 || sensor.CfaHeight != 2 || !sensor.CfaPattern.AsSpan().SequenceEqual(layout.Cfa))
      throw new InvalidDataException($"The sensor layout does not match Casio {layout.Model}.");

    var maxSample = (1 << layout.Bits) - 1;
    foreach (var sample in sensor.Samples)
      if (sample > maxSample)
        throw new InvalidDataException($"A Casio BAY {layout.Bits}-bit sample cannot exceed {maxSample}.");

    var output = new byte[layout.Size];
    var unused = this._OriginalSize == layout.Size ? this._UnusedBits : null;
    for (var y = 0; y < layout.Height; ++y) {
      var source = sensor.Samples.AsSpan(y * layout.Width, layout.Width);
      var row = output.AsSpan(y * layout.Stride, layout.Stride);
      ReadOnlySpan<byte> reserved = unused == null ? [] : unused.AsSpan(y * layout.UnusedBytesPerRow, layout.UnusedBytesPerRow);
      switch (layout.StoredBits) {
        case 8:
          for (var x = 0; x < source.Length; ++x)
            row[x] = (byte)source[x];
          break;
        case 16:
          for (var x = 0; x < source.Length; ++x) {
            var low = reserved.IsEmpty ? 0 : reserved[x];
            BinaryPrimitives.WriteUInt16BigEndian(row[(2 * x)..], (ushort)((source[x] << layout.Shift) | low));
          }
          break;
        case 12 when (layout.Flags & 64) != 0:
          for (var x = 0; x < source.Length; x += 2) {
            var at = x / 2 * 3;
            var word = source[x] | (source[x + 1] << 12);
            row[at] = (byte)word;
            row[at + 1] = (byte)(word >> 8);
            row[at + 2] = (byte)(word >> 16);
          }
          break;
        default:
          reserved.CopyTo(row[layout.SampleBytes..]);
          _PackRow(source, row, layout.StoredBits);
          break;
      }
    }

    return output;
  }

  private static void _PackRow(ReadOnlySpan<ushort> source, Span<byte> row, int bits) {
    var buffer = 0u;
    var available = 0;
    var offset = 0;
    foreach (var sample in source) {
      buffer = (buffer << bits) | sample;
      available += bits;
      while (available >= 8) {
        available -= 8;
        row[offset++] = (byte)(buffer >> available);
      }
    }

    if (available == 0)
      return;

    var padding = 8 - available;
    var mask = (1u << padding) - 1;
    row[offset] = (byte)((row[offset] & mask) | (buffer << padding));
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
