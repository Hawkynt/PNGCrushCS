using System;
using FileFormat.Core;

namespace FileFormat.Emf;

/// <summary>In-memory representation of an EMF (Enhanced Metafile) image.</summary>
/// <remarks>
/// Drawings are played, both those of plain records and those of EMF+ ones, and come out on a
/// transparent ground. A picture that has transparent places is written with EMF+ records and, for
/// programs that know none, a second time without them on white.
/// </remarks>
[VerifiedBy(ConformanceOracle.LibreOffice)]
public readonly record struct EmfFile : IImageFormatReader<EmfFile>, IImageToRawImage<EmfFile>, IImageFromRawImage<EmfFile>, IImageFormatWriter<EmfFile> {

  static string IImageFormatMetadata<EmfFile>.PrimaryExtension => ".emf";
  static string[] IImageFormatMetadata<EmfFile>.FileExtensions => [".emf"];
  static EmfFile IImageFormatReader<EmfFile>.FromSpan(ReadOnlySpan<byte> data) => EmfReader.FromSpan(data);
  static byte[] IImageFormatWriter<EmfFile>.ToBytes(EmfFile file) => EmfWriter.ToBytes(file);

  static bool? IImageFormatMetadata<EmfFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 44 && header[0] == 0x01 && header[1] == 0x00 && header[2] == 0x00 && header[3] == 0x00
      && header[40] == 0x20 && header[41] == 0x45 && header[42] == 0x4D && header[43] == 0x46
      ? true : null;

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Whether <see cref="PixelData"/> has a fourth byte for each pixel, its opacity.</summary>
  public bool HasAlpha { get; init; }

  /// <summary>The pixels from the top down without padding, RGB24 or RGBA32 depending on <see cref="HasAlpha"/>.</summary>
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(EmfFile file) {
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = file.HasAlpha ? PixelFormat.Rgba32 : PixelFormat.Rgb24,
      PixelData = file.PixelData[..],
    };
  }

  public static EmfFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var file = Wrap(image);
    return ReferenceEquals(file.PixelData, image.PixelData) ? file with { PixelData = image.PixelData[..] } : file;
  }

  /// <summary>Makes a file of a picture without copying pixels that can stay as they are.</summary>
  internal static EmfFile Wrap(RawImage image) {
    if (image.Format != PixelFormat.Rgb24) {
      var pixels = image.Format == PixelFormat.Rgba32 ? image : PixelConverter.Convert(image, PixelFormat.Rgba32);
      if (_HasClearPixels(pixels.PixelData))
        return new() { Width = image.Width, Height = image.Height, HasAlpha = true, PixelData = pixels.PixelData };

      image = PixelConverter.Convert(pixels, PixelFormat.Rgb24);
    }

    return new() {
      Width = image.Width,
      Height = image.Height,
      PixelData = image.PixelData,
    };
  }

  private static bool _HasClearPixels(byte[] pixels) {
    for (var i = 3; i < pixels.Length; i += 4)
      if (pixels[i] != 255)
        return true;

    return false;
  }
}
