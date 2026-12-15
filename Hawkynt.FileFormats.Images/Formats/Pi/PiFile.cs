using System;
using FileFormat.Core;

namespace FileFormat.Pi;

/// <summary>In-memory representation of a Pi format (NEC PC-88/98) image.</summary>
/// <remarks>
/// The layout read and written here is this library's own: width and height as 32-bit little-endian
/// integers at offsets 0 and 4, zeros up to the header size, then the pixels uncompressed. It is
/// not the PC-98 Pi format: that one opens with the letters <c>Pi</c> and is compressed, which is
/// what RECOIL decodes for .pi. Nothing here decodes it.
/// </remarks>
public readonly record struct PiFile : IImageFormatReader<PiFile>, IImageToRawImage<PiFile>, IImageFromRawImage<PiFile>, IImageFormatWriter<PiFile> {

  internal const int HeaderSize = 18;

  static string IImageFormatMetadata<PiFile>.PrimaryExtension => ".pi";
  static string[] IImageFormatMetadata<PiFile>.FileExtensions => [".pi"];
  static PiFile IImageFormatReader<PiFile>.FromSpan(ReadOnlySpan<byte> data) => PiReader.FromSpan(data);
  static VideoMode[] IImageFormatMetadata<PiFile>.VideoModes => [new("Default", [(IntegerRange.Any, IntegerRange.Any)], [new IntegerRange(2, 256)])];
  static byte[] IImageFormatWriter<PiFile>.ToBytes(PiFile file) => PiWriter.ToBytes(file);

  public int Width { get; init; }
  public int Height { get; init; }
  public byte[] PixelData { get; init; }

  private static readonly byte[] _DefaultPalette = _MakeGrayRamp(256);

  private static byte[] _MakeGrayRamp(int entries) {
    var p = new byte[entries * 3];
    for (var i = 0; i < entries; ++i) {
      var v = entries == 1 ? (byte)128 : (byte)(i * 255 / (entries - 1));
      p[i * 3] = v; p[i * 3 + 1] = v; p[i * 3 + 2] = v;
    }
    return p;
  }

  public static RawImage ToRawImage(PiFile file) {
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Indexed8,
      PixelData = file.PixelData[..],
      Palette = _DefaultPalette[..],
      PaletteCount = 256,
    };
  }

  public static PiFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureIndexed(PixelFormat.Indexed8, _DefaultPalette);
    return new() {
      Width = image.Width,
      Height = image.Height,
      PixelData = image.PixelData[..],
    };
  }
}
