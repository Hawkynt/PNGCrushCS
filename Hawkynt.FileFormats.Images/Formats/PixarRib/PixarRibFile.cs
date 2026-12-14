using System;
using FileFormat.Core;

namespace FileFormat.PixarRib;

/// <summary>In-memory representation of a Pixar RIB texture image.</summary>
/// <remarks>
/// The layout read and written here is this library's own: width and height as 32-bit little-endian
/// integers at offsets 0 and 4, zeros up to the header size, then the pixels uncompressed.
/// RenderMan RIB is a text scene description, not a raster, and no raster Pixar format with this
/// layout was found; a file another program wrote is not expected to open.
/// </remarks>
public readonly record struct PixarRibFile : IImageFormatReader<PixarRibFile>, IImageToRawImage<PixarRibFile>, IImageFromRawImage<PixarRibFile>, IImageFormatWriter<PixarRibFile> {

  internal const int HeaderSize = 512;

  static string IImageFormatMetadata<PixarRibFile>.PrimaryExtension => ".pxr";
  static string[] IImageFormatMetadata<PixarRibFile>.FileExtensions => [".pxr", ".pixar", ".picio"];
  static PixarRibFile IImageFormatReader<PixarRibFile>.FromSpan(ReadOnlySpan<byte> data) => PixarRibReader.FromSpan(data);
  static byte[] IImageFormatWriter<PixarRibFile>.ToBytes(PixarRibFile file) => PixarRibWriter.ToBytes(file);

  public int Width { get; init; }
  public int Height { get; init; }
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(PixarRibFile file) {
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Rgb24,
      PixelData = file.PixelData[..],
    };
  }

  public static PixarRibFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureFormat(PixelFormat.Rgb24);
    return new() {
      Width = image.Width,
      Height = image.Height,
      PixelData = image.PixelData[..],
    };
  }
}
