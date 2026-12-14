using System;
using FileFormat.Core;

namespace FileFormat.PocketPc2bp;

/// <summary>In-memory representation of a Pocket PC 2bp bitmap image.</summary>
/// <remarks>
/// The layout read and written here is this library's own: width and height as 32-bit little-endian
/// integers at offsets 0 and 4, zeros up to the header size, then the pixels uncompressed. The
/// extension names two bits a pixel, while this stores one; no specification, sample or reader was
/// found to settle the real layout, so a file another program wrote is not expected to open.
/// </remarks>
public readonly record struct PocketPc2bpFile : IImageFormatReader<PocketPc2bpFile>, IImageToRawImage<PocketPc2bpFile>, IImageFromRawImage<PocketPc2bpFile>, IImageFormatWriter<PocketPc2bpFile> {

  internal const int HeaderSize = 8;

  private static readonly byte[] _BlackWhitePalette = [0, 0, 0, 255, 255, 255];

  static string IImageFormatMetadata<PocketPc2bpFile>.PrimaryExtension => ".2bp";
  static string[] IImageFormatMetadata<PocketPc2bpFile>.FileExtensions => [".2bp"];
  static PocketPc2bpFile IImageFormatReader<PocketPc2bpFile>.FromSpan(ReadOnlySpan<byte> data) => PocketPc2bpReader.FromSpan(data);
  static VideoMode[] IImageFormatMetadata<PocketPc2bpFile>.VideoModes => [new("Default", [(IntegerRange.Any, IntegerRange.Any)], [2])];
  static byte[] IImageFormatWriter<PocketPc2bpFile>.ToBytes(PocketPc2bpFile file) => PocketPc2bpWriter.ToBytes(file);

  public int Width { get; init; }
  public int Height { get; init; }
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(PocketPc2bpFile file) {
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Indexed1,
      PixelData = file.PixelData[..],
      Palette = _BlackWhitePalette[..],
      PaletteCount = 2,
    };
  }

  public static PocketPc2bpFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureFormat(PixelFormat.Indexed1);
    return new() {
      Width = image.Width,
      Height = image.Height,
      PixelData = image.PixelData[..],
    };
  }
}
