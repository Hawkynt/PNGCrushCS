using System;
using FileFormat.Core;

namespace FileFormat.StelaRaw;

/// <summary>In-memory representation of a Stela/HSI Raw image image.</summary>
/// <remarks>
/// The layout read and written here is this library's own: width and height as 32-bit little-endian
/// integers at offsets 0 and 4, zeros up to the header size, then the pixels uncompressed. No
/// specification, sample or reader of Stela/HSI raw pictures was found to check it against; a file
/// another program wrote is not expected to open.
/// </remarks>
public readonly record struct StelaRawFile : IImageFormatReader<StelaRawFile>, IImageToRawImage<StelaRawFile>, IImageFromRawImage<StelaRawFile>, IImageFormatWriter<StelaRawFile> {

  internal const int HeaderSize = 8;

  static string IImageFormatMetadata<StelaRawFile>.PrimaryExtension => ".hsi";
  static string[] IImageFormatMetadata<StelaRawFile>.FileExtensions => [".hsi"];
  static StelaRawFile IImageFormatReader<StelaRawFile>.FromSpan(ReadOnlySpan<byte> data) => StelaRawReader.FromSpan(data);
  static byte[] IImageFormatWriter<StelaRawFile>.ToBytes(StelaRawFile file) => StelaRawWriter.ToBytes(file);

  public int Width { get; init; }
  public int Height { get; init; }
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(StelaRawFile file) {
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Rgb24,
      PixelData = file.PixelData[..],
    };
  }

  public static StelaRawFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureFormat(PixelFormat.Rgb24);
    return new() {
      Width = image.Width,
      Height = image.Height,
      PixelData = image.PixelData[..],
    };
  }
}
