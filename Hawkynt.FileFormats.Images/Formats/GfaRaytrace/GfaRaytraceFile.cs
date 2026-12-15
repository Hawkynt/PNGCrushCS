using System;
using FileFormat.Core;

namespace FileFormat.GfaRaytrace;

/// <summary>In-memory representation of a GfA Raytrace image image.</summary>
/// <remarks>
/// The layout read and written here is this library's own: width and height as 32-bit little-endian
/// integers at offsets 0 and 4, zeros up to the header size, then the pixels uncompressed. RECOIL
/// 6.4.5 knows GfA Raytrace pictures by .suh and decodes them as a Degas screen; .sul it does not
/// read, and no specification or sample was found to check this layout against. A file the Atari ST
/// program wrote is not expected to open.
/// </remarks>
public readonly record struct GfaRaytraceFile : IImageFormatReader<GfaRaytraceFile>, IImageToRawImage<GfaRaytraceFile>, IImageFromRawImage<GfaRaytraceFile>, IImageFormatWriter<GfaRaytraceFile> {

  internal const int HeaderSize = 8;

  static string IImageFormatMetadata<GfaRaytraceFile>.PrimaryExtension => ".sul";
  static string[] IImageFormatMetadata<GfaRaytraceFile>.FileExtensions => [".sul"];
  static GfaRaytraceFile IImageFormatReader<GfaRaytraceFile>.FromSpan(ReadOnlySpan<byte> data) => GfaRaytraceReader.FromSpan(data);
  static byte[] IImageFormatWriter<GfaRaytraceFile>.ToBytes(GfaRaytraceFile file) => GfaRaytraceWriter.ToBytes(file);

  public int Width { get; init; }
  public int Height { get; init; }
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(GfaRaytraceFile file) {
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Rgb24,
      PixelData = file.PixelData[..],
    };
  }

  public static GfaRaytraceFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureFormat(PixelFormat.Rgb24);
    return new() {
      Width = image.Width,
      Height = image.Height,
      PixelData = image.PixelData[..],
    };
  }
}
