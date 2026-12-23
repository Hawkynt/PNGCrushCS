using System;
using FileFormat.Core;

namespace FileFormat.Zpng;

/// <summary>A Zpng image: an 8-byte header and one Zstandard frame of filtered pixels.</summary>
/// <remarks>
/// Christopher Taylor's experimental lossless format. The pixels are kept here unfiltered, in the
/// interleaved order the reference library hands its callers: one to four channels (grey,
/// grey+alpha, RGB, RGBA) of one or two bytes, two-byte samples little-endian. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0xF8, 0xFB])]
public readonly record struct ZpngFile : IImageFormatReader<ZpngFile>, IImageToRawImage<ZpngFile>, IImageFromRawImage<ZpngFile>,
  IImageFormatWriter<ZpngFile>, IImageInfoReader<ZpngFile> {

  static string IImageFormatMetadata<ZpngFile>.PrimaryExtension => ".zpng";
  static string[] IImageFormatMetadata<ZpngFile>.FileExtensions => [".zpng"];
  static ZpngFile IImageFormatReader<ZpngFile>.FromSpan(ReadOnlySpan<byte> data) => ZpngReader.FromSpan(data);
  static byte[] IImageFormatWriter<ZpngFile>.ToBytes(ZpngFile file) => ZpngWriter.ToBytes(file);
  static bool? IImageFormatMetadata<ZpngFile>.MatchesSignature(ReadOnlySpan<byte> header) => ZpngReader.MatchesHeader(header);
  static ImageInfo? IImageInfoReader<ZpngFile>.ReadImageInfo(ReadOnlySpan<byte> header) => ZpngReader.ReadImageInfo(header);

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>1 grey, 2 grey and alpha, 3 RGB, 4 RGBA.</summary>
  public int Channels { get; init; }

  /// <summary>1 or 2.</summary>
  public int BytesPerChannel { get; init; }

  /// <summary>Interleaved samples, row by row; two-byte samples little-endian.</summary>
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(ZpngFile file) {
    var count = file.Width * file.Height * file.Channels;
    var source = file.PixelData;
    if (file.BytesPerChannel == 1)
      return new() {
        Width = file.Width, Height = file.Height, PixelData = source[..],
        Format = file.Channels switch { 1 => PixelFormat.Gray8, 2 => PixelFormat.GrayAlpha16, 3 => PixelFormat.Rgb24, _ => PixelFormat.Rgba32 },
      };

    // The raw-image 16-bit formats are big-endian.
    var swapped = new byte[count * 2];
    for (var i = 0; i < count; ++i) {
      swapped[i * 2] = source[i * 2 + 1];
      swapped[i * 2 + 1] = source[i * 2];
    }

    return new() {
      Width = file.Width, Height = file.Height, PixelData = swapped,
      Format = file.Channels switch { 1 => PixelFormat.Gray16, 2 => PixelFormat.GrayAlpha32, 3 => PixelFormat.Rgb48, _ => PixelFormat.Rgba64 },
    };
  }

  /// <summary>Keeps grey, grey+alpha, RGB and RGBA at 8 or 16 bits; anything else becomes RGBA.</summary>
  public static ZpngFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > 0xFFFF || image.Height is <= 0 or > 0xFFFF)
      throw new ArgumentException($"A Zpng image of {image.Width}x{image.Height} cannot be stored: each side is a 16-bit field.", nameof(image));

    var (channels, bytes) = image.Format switch {
      PixelFormat.Gray8 => (1, 1),
      PixelFormat.GrayAlpha16 => (2, 1),
      PixelFormat.Rgb24 => (3, 1),
      PixelFormat.Rgba32 => (4, 1),
      PixelFormat.Gray16 => (1, 2),
      PixelFormat.GrayAlpha32 => (2, 2),
      PixelFormat.Rgb48 => (3, 2),
      PixelFormat.Rgba64 => (4, 2),
      _ => (4, 1),
    };

    var source = channels == 4 && bytes == 1 ? image.ToRgba32() : image.PixelData;
    var length = image.Width * image.Height * channels * bytes;
    var pixels = source.AsSpan(0, length).ToArray();
    if (bytes == 2)
      for (var i = 0; i < length; i += 2)
        (pixels[i], pixels[i + 1]) = (pixels[i + 1], pixels[i]);

    return new() { Width = image.Width, Height = image.Height, Channels = channels, BytesPerChannel = bytes, PixelData = pixels };
  }
}
