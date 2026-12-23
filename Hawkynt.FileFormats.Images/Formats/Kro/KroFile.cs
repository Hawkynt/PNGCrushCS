using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Kro;

/// <summary>A KOLOR Raw (KRO) version 1 raster: a twenty-byte big-endian header and uncompressed interleaved samples.</summary>
/// <remarks>
/// Layout and limits follow GDAL's MIT-licensed KRO driver; see SPEC.md. The payload is kept in wire order for any
/// positive band count, so reading and writing preserve every sample bit, float payloads included.
/// </remarks>
[FormatMimeType("image/x-kro")]
[VerifiedBy(ConformanceOracle.Gdal)]
public readonly record struct KroFile : IImageFormatReader<KroFile>, IImageToRawImage<KroFile>, IImageFromRawImage<KroFile>, IImageFormatWriter<KroFile>, IImageInfoReader<KroFile> {

  /// <summary>The fixed header size; the samples start here.</summary>
  public const int HeaderSize = 20;

  static string IImageFormatMetadata<KroFile>.PrimaryExtension => ".kro";
  static string[] IImageFormatMetadata<KroFile>.FileExtensions => [".kro"];
  static KroFile IImageFormatReader<KroFile>.FromSpan(ReadOnlySpan<byte> data) => KroReader.FromSpan(data);
  static byte[] IImageFormatWriter<KroFile>.ToBytes(KroFile file) => KroWriter.ToBytes(file);

  /// <summary>Whether a header starts with the KRO magic and version 1; like GDAL, the letters match in either case.</summary>
  public static bool HasSignature(ReadOnlySpan<byte> header)
    => header.Length >= HeaderSize
       && (header[0] | 0x20) == 'k' && (header[1] | 0x20) == 'r' && (header[2] | 0x20) == 'o' && header[3] == 1;

  static bool? IImageFormatMetadata<KroFile>.MatchesSignature(ReadOnlySpan<byte> header) => HasSignature(header);

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Bits per sample: 8 and 16 are unsigned integers, 32 is IEEE 754 binary32.</summary>
  public int Depth { get; init; }

  /// <summary>Samples per pixel, any positive count.</summary>
  public int Channels { get; init; }

  /// <summary>Pixel-interleaved samples in file order: rows top to bottom, multi-byte samples big-endian.</summary>
  public byte[] PixelData { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!HasSignature(header) || !KroReader.TryReadHeader(header, out var width, out var height, out var depth, out var channels, out _))
      return null;

    return new(width, height, checked(depth * channels), _ColorMode(channels), "None");
  }

  public static RawImage ToRawImage(KroFile file) {
    var format = _Format(file.Depth, file.Channels)
      ?? throw new NotSupportedException($"KRO files of {file.Channels} bands have no pixel format of their own; read the bands from the KRO file model.");

    var pixels = file.PixelData[..];
    if (file.Depth == 32)
      _SwapFloats(pixels);

    return new() { Width = file.Width, Height = file.Height, Format = format, PixelData = pixels };
  }

  public static KroFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var native = image.Format switch {
      PixelFormat.Gray8 or PixelFormat.GrayAlpha16 or PixelFormat.Rgb24 or PixelFormat.Rgba32
        or PixelFormat.Gray16 or PixelFormat.GrayAlpha32 or PixelFormat.Rgb48 or PixelFormat.Rgba64
        or PixelFormat.GrayF32 or PixelFormat.GrayAlphaF32 or PixelFormat.RgbF32 or PixelFormat.RgbaF32 => image,
      _ => image.EnsureFormat(_Nearest(image.Format)),
    };

    var (depth, channels) = _Layout(native.Format);
    var pixels = native.PixelData[..];
    if (depth == 32)
      _SwapFloats(pixels);

    return new() { Width = native.Width, Height = native.Height, Depth = depth, Channels = channels, PixelData = pixels };
  }

  internal static PixelFormat? _Format(int depth, int channels) => (depth, channels) switch {
    (8, 1) => PixelFormat.Gray8,
    (8, 2) => PixelFormat.GrayAlpha16,
    (8, 3) => PixelFormat.Rgb24,
    (8, 4) => PixelFormat.Rgba32,
    (16, 1) => PixelFormat.Gray16,
    (16, 2) => PixelFormat.GrayAlpha32,
    (16, 3) => PixelFormat.Rgb48,
    (16, 4) => PixelFormat.Rgba64,
    (32, 1) => PixelFormat.GrayF32,
    (32, 2) => PixelFormat.GrayAlphaF32,
    (32, 3) => PixelFormat.RgbF32,
    (32, 4) => PixelFormat.RgbaF32,
    _ => null,
  };

  private static (int Depth, int Channels) _Layout(PixelFormat format) => format switch {
    PixelFormat.Gray8 => (8, 1),
    PixelFormat.GrayAlpha16 => (8, 2),
    PixelFormat.Rgb24 => (8, 3),
    PixelFormat.Rgba32 => (8, 4),
    PixelFormat.Gray16 => (16, 1),
    PixelFormat.GrayAlpha32 => (16, 2),
    PixelFormat.Rgb48 => (16, 3),
    PixelFormat.Rgba64 => (16, 4),
    PixelFormat.GrayF32 => (32, 1),
    PixelFormat.GrayAlphaF32 => (32, 2),
    PixelFormat.RgbF32 => (32, 3),
    PixelFormat.RgbaF32 => (32, 4),
    _ => throw new InvalidDataException($"No KRO layout for {format}."),
  };

  /// <summary>The native layout closest to a format KRO cannot hold as it is: floats stay floats, deep integers stay sixteen bits.</summary>
  private static PixelFormat _Nearest(PixelFormat format) {
    var traits = RawPixelFormats.Get(format);
    var alpha = traits.CanRepresentAlpha;
    if (traits.IsFloatingPoint)
      return format switch {
        PixelFormat.GrayF16 => PixelFormat.GrayF32,
        PixelFormat.GrayAlphaF16 => PixelFormat.GrayAlphaF32,
        PixelFormat.RgbF16 => PixelFormat.RgbF32,
        _ => alpha ? PixelFormat.RgbaF32 : PixelFormat.RgbF32,
      };

    if (format is PixelFormat.Gray10)
      return PixelFormat.Gray16;

    var deep = !traits.IsIndexed && traits.ComponentBitDepth > 8;
    return (deep, alpha) switch {
      (true, true) => PixelFormat.Rgba64,
      (true, false) => PixelFormat.Rgb48,
      (false, true) => PixelFormat.Rgba32,
      _ => PixelFormat.Rgb24,
    };
  }

  private static string _ColorMode(int channels) => channels switch {
    1 => "Grayscale",
    2 => "Grayscale+Alpha",
    3 => "RGB",
    4 => "RGBA",
    _ => $"{channels} bands",
  };

  /// <summary>Reverses each four-byte group in place, between KRO's big-endian floats and the generic model's little-endian ones.</summary>
  private static void _SwapFloats(Span<byte> data) {
    for (var i = 0; i + 3 < data.Length; i += 4) {
      (data[i], data[i + 3]) = (data[i + 3], data[i]);
      (data[i + 1], data[i + 2]) = (data[i + 2], data[i + 1]);
    }
  }
}
