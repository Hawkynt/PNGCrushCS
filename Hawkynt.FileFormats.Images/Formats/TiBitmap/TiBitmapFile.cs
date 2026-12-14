using System;
using FileFormat.Core;

namespace FileFormat.TiBitmap;

/// <summary>In-memory representation of a TI Calculator bitmap image.</summary>
/// <remarks>
/// The layout read and written here is this library's own: width and height as 32-bit little-endian
/// integers at offsets 0 and 4, zeros up to the header size, then the pixels uncompressed. It is
/// not the TI-83 Plus picture variable: that one opens with <c>**TI83F*</c>, is a fixed 96x63 and
/// carries a checksum. A file a calculator or TI Connect wrote is not expected to open.
/// </remarks>
public readonly record struct TiBitmapFile : IImageFormatReader<TiBitmapFile>, IImageToRawImage<TiBitmapFile>, IImageFromRawImage<TiBitmapFile>, IImageFormatWriter<TiBitmapFile> {

  internal const int HeaderSize = 8;

  private static readonly byte[] _BlackWhitePalette = [0, 0, 0, 255, 255, 255];

  static string IImageFormatMetadata<TiBitmapFile>.PrimaryExtension => ".8xi";
  static string[] IImageFormatMetadata<TiBitmapFile>.FileExtensions => [".8xi"];
  static TiBitmapFile IImageFormatReader<TiBitmapFile>.FromSpan(ReadOnlySpan<byte> data) => TiBitmapReader.FromSpan(data);
  static VideoMode[] IImageFormatMetadata<TiBitmapFile>.VideoModes => [new("Default", [(IntegerRange.Any, IntegerRange.Any)], [2])];
  static byte[] IImageFormatWriter<TiBitmapFile>.ToBytes(TiBitmapFile file) => TiBitmapWriter.ToBytes(file);

  public int Width { get; init; }
  public int Height { get; init; }
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(TiBitmapFile file) {
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Indexed1,
      PixelData = file.PixelData[..],
      Palette = _BlackWhitePalette[..],
      PaletteCount = 2,
    };
  }

  public static TiBitmapFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureFormat(PixelFormat.Indexed1);
    return new() {
      Width = image.Width,
      Height = image.Height,
      PixelData = image.PixelData[..],
    };
  }
}
