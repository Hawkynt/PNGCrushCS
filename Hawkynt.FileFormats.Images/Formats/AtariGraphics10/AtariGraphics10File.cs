using System;
using FileFormat.Core;

namespace FileFormat.AtariGraphics10;

/// <summary>In-memory representation of an Atari Graphics 10 (GTIA 9-color) image. 80x192.</summary>
public sealed class AtariGraphics10File : IImageFormatReader<AtariGraphics10File>, IImageToRawImage<AtariGraphics10File>, IImageFromRawImage<AtariGraphics10File>, IImageFormatWriter<AtariGraphics10File> {

  /// <summary>Image width in pixels.</summary>
  internal const int PixelWidth = 80;

  /// <summary>Image height in pixels.</summary>
  internal const int PixelHeight = 192;

  /// <summary>Bytes per scanline (40 bytes = 80 pixels / 2 pixels per byte).</summary>
  internal const int BytesPerLine = 40;

  /// <summary>Exact file size in bytes (40 bytes/line x 192 lines).</summary>
  internal const int FileSize = BytesPerLine * PixelHeight;

  /// <summary>Number of colors in the GTIA 9-color mode (4 playfield + 4 player/missile + 1 background).</summary>
  internal const int PaletteColors = 9;

  static string IImageFormatMetadata<AtariGraphics10File>.PrimaryExtension => ".gr10";
  static string[] IImageFormatMetadata<AtariGraphics10File>.FileExtensions => [".gr10", ".g10"];
  static AtariGraphics10File IImageFormatReader<AtariGraphics10File>.FromSpan(ReadOnlySpan<byte> data) => AtariGraphics10Reader.FromSpan(data);

  static VideoMode[] IImageFormatMetadata<AtariGraphics10File>.VideoModes => [
    new("Default", [(IntegerRange.Any, IntegerRange.Any)], [9])
  ];
  static RawImage IImageToRawImage<AtariGraphics10File>.ToRawImage(AtariGraphics10File file) => ToRawImage(file);
  static AtariGraphics10File IImageFromRawImage<AtariGraphics10File>.FromRawImage(RawImage image) => FromRawImage(image);
  static byte[] IImageFormatWriter<AtariGraphics10File>.ToBytes(AtariGraphics10File file) => AtariGraphics10Writer.ToBytes(file);

  /// <summary>Always 80.</summary>
  public int Width => PixelWidth;

  /// <summary>Always 192.</summary>
  public int Height => PixelHeight;

  /// <summary>Raw screen data (7680 bytes). Each byte contains 2 pixels in nybbles (upper=left, lower=right), values 0-8.</summary>
  public byte[] PixelData { get; init; } = [];

  /// <summary>
  /// The nine colour registers the picture was drawn with, or null where the file carried none.
  /// </summary>
  /// <remarks>
  /// A register holds the machine's own hue and luminance rather than a colour, so it means nothing
  /// without the GTIA palette to look it up in — and its lowest bit never reaches the screen.
  /// </remarks>
  public byte[]? Registers { get; init; }

  /// <summary>Default 9-color palette: 4 playfield registers, 4 player/missile registers, 1 background.</summary>
  private static readonly byte[] _DefaultPalette = [
    0x00, 0x00, 0x00, // 0: Background (black)
    0x1C, 0x4B, 0xA0, // 1: PF0 (blue)
    0x6A, 0xA2, 0x32, // 2: PF1 (green)
    0xC8, 0x5C, 0x24, // 3: PF2 (orange)
    0xE8, 0xE8, 0xE8, // 4: PF3 (white)
    0xA8, 0x2A, 0x2A, // 5: PM0 (red)
    0x80, 0x40, 0xC0, // 6: PM1 (purple)
    0x48, 0xA0, 0xA0, // 7: PM2 (cyan)
    0xC0, 0xC0, 0x40, // 8: PM3 (yellow)
  ];

  /// <summary>
  /// The nine colours this picture states, or the stock ones where it states none.
  /// </summary>
  /// <remarks>
  /// The registers are indices into the machine's palette, not colours, so each is looked up rather
  /// than used as it stands.
  /// </remarks>
  private static byte[] _PaletteFor(AtariGraphics10File file) {
    if (file.Registers == null)
      return _DefaultPalette[..];

    var palette = new byte[PaletteColors * 3];
    var gtia = Atari8BitGraphics.Palette;

    for (var i = 0; i < PaletteColors; ++i) {
      // The low bit of a colour register does not reach the screen.
      var entry = (file.Registers[i] & 0xFE) * 3;
      palette[i * 3] = gtia[entry];
      palette[i * 3 + 1] = gtia[entry + 1];
      palette[i * 3 + 2] = gtia[entry + 2];
    }

    return palette;
  }

  /// <summary>Converts the Graphics 10 image to an Indexed8 raw image (80x192) in the nine colours it states, or the stock ones where it states none.</summary>
  public static RawImage ToRawImage(AtariGraphics10File file) {
    ArgumentNullException.ThrowIfNull(file);

    var indexed = new byte[PixelWidth * PixelHeight];

    for (var y = 0; y < PixelHeight; ++y)
      for (var x = 0; x < BytesPerLine; ++x) {
        var srcIndex = y * BytesPerLine + x;
        var b = srcIndex < file.PixelData.Length ? file.PixelData[srcIndex] : (byte)0;

        var leftPixel = (b >> 4) & 0x0F;
        var rightPixel = b & 0x0F;

        // Clamp to valid palette range 0-8
        if (leftPixel > 8) leftPixel = 0;
        if (rightPixel > 8) rightPixel = 0;

        var dstIndex = y * PixelWidth + x * 2;
        indexed[dstIndex] = (byte)leftPixel;
        indexed[dstIndex + 1] = (byte)rightPixel;
      }

    return new() {
      Width = PixelWidth,
      Height = PixelHeight,
      Format = PixelFormat.Indexed8,
      PixelData = indexed,
      Palette = _PaletteFor(file),
      PaletteCount = PaletteColors,
    };
  }

  /// <summary>Builds a Graphics 10 screen from any picture, sampling it to 80x192 and naming the nine stock registers.</summary>
  /// <remarks>
  /// A nibble names a colour register rather than a colour, and the writer stores the screen alone —
  /// it has nowhere to put registers of its own — so what comes back is drawn with the stock nine.
  /// Those are therefore what the indices must address; a quantiser choosing its own would leave
  /// every pixel naming a different register than the one it was measured against.
  /// <para/>
  /// Only nine of the sixteen values a nibble can hold are registers; the decoder reads anything
  /// above eight as the background, which is why the palette given to the mapper stops at nine.
  /// </remarks>
  public static AtariGraphics10File FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);

    var indexed = image.SampleTo(PixelWidth, PixelHeight)
      .EnsureIndexed(PixelFormat.Indexed8, _DefaultPalette[..(PaletteColors * 3)]);
    var pixelData = new byte[FileSize];

    for (var y = 0; y < PixelHeight; ++y)
    for (var x = 0; x < BytesPerLine; ++x) {
      var at = y * PixelWidth + x * 2;
      pixelData[y * BytesPerLine + x] = (byte)(((indexed.PixelData[at] & 15) << 4) | (indexed.PixelData[at + 1] & 15));
    }

    return new() { PixelData = pixelData };
  }
}
