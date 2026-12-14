using System;
using FileFormat.Core;

namespace FileFormat.SifImage;

/// <summary>In-memory representation of a SIF image.</summary>
public readonly record struct SifImageFile : IImageFormatReader<SifImageFile>, IImageToRawImage<SifImageFile>, IImageFromRawImage<SifImageFile>, IImageFormatWriter<SifImageFile> {

  static string IImageFormatMetadata<SifImageFile>.PrimaryExtension => ".sif";
  static string[] IImageFormatMetadata<SifImageFile>.FileExtensions => [".sif"];

  /// <summary>"SIF\0", then a little-endian bit depth of 24 in bytes eight and nine; the Atari SIF puts an ANTIC mode there.</summary>
  static bool? IImageFormatMetadata<SifImageFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= HeaderSize && header[..4].SequenceEqual(Magic) && header[8] == 24 && header[9] == 0;

  static SifImageFile IImageFormatReader<SifImageFile>.FromSpan(ReadOnlySpan<byte> data) => SifImageReader.FromSpan(data);
  static byte[] IImageFormatWriter<SifImageFile>.ToBytes(SifImageFile file) => SifImageWriter.ToBytes(file);

  /// <summary>Magic bytes: "SIF\0" (0x53 0x49 0x46 0x00).</summary>
  internal static readonly byte[] Magic = [0x53, 0x49, 0x46, 0x00];

  /// <summary>Header size: magic(4) + width(2) + height(2) + bpp(2) = 10 bytes.</summary>
  internal const int HeaderSize = 10;

  /// <summary>Minimum valid file size.</summary>
  public const int MinFileSize = HeaderSize;

  /// <summary>The largest either dimension goes, which is what the header's words hold.</summary>
  public const int MaxDimension = 65535;

  /// <summary>Image width in pixels.</summary>
  public int Width { get; init; }

  /// <summary>Image height in pixels.</summary>
  public int Height { get; init; }

  /// <summary>Bits per pixel.</summary>
  public ushort Bpp { get; init; }

  /// <summary>Raw pixel data.</summary>
  public byte[] PixelData { get; init; }

  /// <summary>Converts this SIF image to a platform-independent <see cref="RawImage"/> in Rgb24 format.</summary>
  public static RawImage ToRawImage(SifImageFile file) {
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Rgb24,
      PixelData = file.PixelData[..],
    };
  }

  /// <summary>Creates a SIF image from a platform-independent <see cref="RawImage"/>.</summary>
  /// <remarks>
  /// The header carries the dimensions, so any size fits; the pixels follow it as three bytes each,
  /// which is what the reader hands straight out.
  /// </remarks>
  public static SifImageFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);

    // The header states the size as words; a bigger picture would be written with its dimensions
    // wrapped and read back as a different one rather than as a broken one.
    if (image.Width is < 1 or > MaxDimension || image.Height is < 1 or > MaxDimension)
      throw new ArgumentException(
        $"A SIF image is at most {MaxDimension}x{MaxDimension}; got {image.Width}x{image.Height}.", nameof(image));

    var source = image.EnsureFormat(PixelFormat.Rgb24);

    return new() {
      Width = source.Width,
      Height = source.Height,
      Bpp = 24,
      PixelData = source.PixelData[..(source.Width * source.Height * 3)],
    };
  }

}
