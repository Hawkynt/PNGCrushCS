using System;
using FileFormat.Core;

namespace FileFormat.Qoir;

/// <summary>A QOIR image (Nigel Tao's "Quite OK Image Format, Revised"): tiled QOI-like ops with optional LZ4.</summary>
/// <remarks>
/// Pixels are held as the file stores them after decoding — B, G, R, A, premultiplied when the
/// pixel format says so, with the lossiness look-up already applied. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x51, 0x4F, 0x49, 0x52])]
public readonly record struct QoirFile : IImageFormatReader<QoirFile>, IImageToRawImage<QoirFile>, IImageFromRawImage<QoirFile>,
  IImageFormatWriter<QoirFile>, IImageInfoReader<QoirFile> {

  static string IImageFormatMetadata<QoirFile>.PrimaryExtension => ".qoir";
  static string[] IImageFormatMetadata<QoirFile>.FileExtensions => [".qoir"];
  static QoirFile IImageFormatReader<QoirFile>.FromSpan(ReadOnlySpan<byte> data) => QoirReader.FromSpan(data);
  static byte[] IImageFormatWriter<QoirFile>.ToBytes(QoirFile file) => QoirWriter.ToBytes(file);
  static bool? IImageFormatMetadata<QoirFile>.MatchesSignature(ReadOnlySpan<byte> header) => QoirReader.MatchesHeader(header);
  static ImageInfo? IImageInfoReader<QoirFile>.ReadImageInfo(ReadOnlySpan<byte> header) => QoirReader.ReadImageInfo(header);

  /// <summary>The largest width or height the 24-bit fields hold.</summary>
  public const int MaxDimension = 0xFFFFFF;

  public int Width { get; init; }
  public int Height { get; init; }
  public QoirPixelFormat PixelFormat { get; init; }

  /// <summary>0 lossless to 7; the low (8 − lossiness) bits of each stored value are meaningful.</summary>
  public int Lossiness { get; init; }

  /// <summary>Four bytes B, G, R, A (or X) per pixel, row by row, as decoded.</summary>
  public byte[] PixelData { get; init; }

  /// <summary>The CICP chunk payload (PNG cICP layout), or null.</summary>
  public byte[]? Cicp { get; init; }

  /// <summary>The ICCP chunk payload: an ICC profile, or null.</summary>
  public byte[]? IccProfile { get; init; }

  /// <summary>The EXIF chunk payload (a TIFF stream, as in WebP), or null.</summary>
  public byte[]? Exif { get; init; }

  /// <summary>The "XMP " chunk payload, or null.</summary>
  public byte[]? Xmp { get; init; }

  /// <summary>Un-premultiplies as qoir.h's <c>swizzle__bgrn__rgbp</c> does, so the colours match its RGBA output.</summary>
  public static RawImage ToRawImage(QoirFile file) {
    var source = file.PixelData;
    var rgba = new byte[source.Length];
    for (var i = 0; i < source.Length; i += 4) {
      int b = source[i], g = source[i + 1], r = source[i + 2], a = source[i + 3];
      switch (file.PixelFormat) {
        case QoirPixelFormat.Bgrx:
          a = 0xFF;
          break;
        case QoirPixelFormat.BgraPremultiplied when a == 0:
          b = g = r = 0;
          break;
        case QoirPixelFormat.BgraPremultiplied when a != 0xFF:
          const uint ffff101 = 0xFFFFu * 0x101;
          var alpha101 = (uint)a * 0x101;
          b = (byte)(((uint)b * ffff101 / alpha101) >> 8);
          g = (byte)(((uint)g * ffff101 / alpha101) >> 8);
          r = (byte)(((uint)r * ffff101 / alpha101) >> 8);
          break;
      }

      rgba[i] = (byte)r;
      rgba[i + 1] = (byte)g;
      rgba[i + 2] = (byte)b;
      rgba[i + 3] = (byte)a;
    }

    var metadata = file.IccProfile != null || file.Exif != null || file.Xmp != null
      ? new ImageMetadata {
        IccProfile = file.IccProfile,
        Exif = file.Exif is { Length: > 0 } exif ? ExifCodec.TryParse(exif) : null,
        XmpPacket = file.Xmp,
      }
      : null;

    return new() { Width = file.Width, Height = file.Height, Format = Core.PixelFormat.Rgba32, PixelData = rgba, Metadata = metadata };
  }

  /// <summary>Writes losslessly: BGRX when every pixel is opaque, non-premultiplied BGRA otherwise; ICC, EXIF and XMP are kept.</summary>
  public static QoirFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 0 or > MaxDimension || image.Height is < 0 or > MaxDimension)
      throw new ArgumentException($"A QOIR image of {image.Width}x{image.Height} cannot be stored: each side is a 24-bit field.", nameof(image));

    var rgba = image.ToRgba32();
    var bgra = new byte[image.Width * image.Height * 4];
    var opaque = true;
    for (var i = 0; i < bgra.Length; i += 4) {
      bgra[i] = rgba[i + 2];
      bgra[i + 1] = rgba[i + 1];
      bgra[i + 2] = rgba[i];
      bgra[i + 3] = rgba[i + 3];
      opaque &= rgba[i + 3] == 0xFF;
    }

    var metadata = image.Metadata;
    return new() {
      Width = image.Width,
      Height = image.Height,
      PixelFormat = opaque ? QoirPixelFormat.Bgrx : QoirPixelFormat.BgraNonPremultiplied,
      PixelData = bgra,
      IccProfile = metadata?.IccProfile,
      Exif = metadata?.Exif is { } exif ? ExifCodec.Write(exif) : null,
      Xmp = metadata?.XmpPacket,
    };
  }
}
