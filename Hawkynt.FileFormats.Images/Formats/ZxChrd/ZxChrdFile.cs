using System;
using FileFormat.Core;

namespace FileFormat.ZxChrd;

/// <summary>In-memory representation of a ZX Spectrum character set file (2048 bytes: 256 characters x 8 bytes each, 1bpp 8x8 per character).</summary>
public readonly record struct ZxChrdFile
  : IImageFormatReader<ZxChrdFile>, IImageToRawImage<ZxChrdFile>,
    IImageFromRawImage<ZxChrdFile>, IImageFormatWriter<ZxChrdFile> {

  static string IImageFormatMetadata<ZxChrdFile>.PrimaryExtension => ".chr";
  static string[] IImageFormatMetadata<ZxChrdFile>.FileExtensions => [".chr", ".chrd"];

  /// <summary>Exactly 256 characters of eight bytes: the size is what tells a Spectrum character set from a NES pattern table under <c>.chr</c>.</summary>
  static bool? IImageFormatMetadata<ZxChrdFile>.MatchesContent(ReadOnlySpan<byte> data)
    => data.Length == ZxChrdReader.FileSize;

  static ZxChrdFile IImageFormatReader<ZxChrdFile>.FromSpan(ReadOnlySpan<byte> data) => ZxChrdReader.FromSpan(data);
  static VideoMode[] IImageFormatMetadata<ZxChrdFile>.VideoModes => [new("Default", [(128, 128)], [2])];
  static byte[] IImageFormatWriter<ZxChrdFile>.ToBytes(ZxChrdFile file) => ZxChrdWriter.ToBytes(file);

  /// <summary>Number of characters in the font.</summary>
  public const int CharCount = 256;

  /// <summary>Bytes per character (8 rows of 1 byte each).</summary>
  public const int BytesPerChar = 8;

  /// <summary>Characters per row when rendered as a grid.</summary>
  public const int CharsPerRow = 16;

  /// <summary>Number of character rows in the grid.</summary>
  public const int CharRows = 16;

  /// <summary>Output image width: 16 chars x 8 pixels = 128.</summary>
  public int Width => 128;

  /// <summary>Output image height: 16 rows x 8 pixels = 128.</summary>
  public int Height => 128;

  /// <summary>2048 bytes of character data (256 characters x 8 bytes).</summary>
  public byte[] CharacterData { get; init; }

  /// <summary>Converts this character set to Indexed1 rendered as a 128x128 grid (16x16 characters).</summary>
  public static RawImage ToRawImage(ZxChrdFile file) {

    const int width = 128;
    const int height = 128;
    var bytesPerRow = width / 8; // 16 bytes per row
    var pixelData = new byte[bytesPerRow * height];

    for (var charIndex = 0; charIndex < CharCount; ++charIndex) {
      var gridCol = charIndex % CharsPerRow;
      var gridRow = charIndex / CharsPerRow;

      for (var line = 0; line < 8; ++line) {
        var charByte = file.CharacterData[charIndex * BytesPerChar + line];
        var y = gridRow * 8 + line;
        var byteOffset = y * bytesPerRow + gridCol;
        pixelData[byteOffset] = charByte;
      }
    }

    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Indexed1,
      PixelData = pixelData,
      Palette = [0, 0, 0, 255, 255, 255],
      PaletteCount = 2,
    };
  }

  /// <summary>Builds a character set from a <see cref="RawImage"/> holding the fixed 16x16 grid of 8x8
  /// glyphs this format renders as. Each pixel is thresholded to black or white.</summary>
  public static ZxChrdFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.SampleTo(128, 128);

    var indexed = image.EnsureIndexed(PixelFormat.Indexed1, [0, 0, 0, 255, 255, 255]);
    const int bytesPerRow = 16;
    var data = new byte[CharCount * BytesPerChar];

    for (var charIndex = 0; charIndex < CharCount; ++charIndex) {
      var gridCol = charIndex % CharsPerRow;
      var gridRow = charIndex / CharsPerRow;

      for (var line = 0; line < 8; ++line) {
        var y = gridRow * 8 + line;
        var byteOffset = y * bytesPerRow + gridCol;
        data[charIndex * BytesPerChar + line] = indexed.PixelData[byteOffset];
      }
    }

    return new() { CharacterData = data };
  }

}
