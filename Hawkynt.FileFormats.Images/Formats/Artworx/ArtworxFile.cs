using System;
using System.IO;
using FileFormat.Core;
using FileFormat.TextMode;

namespace FileFormat.Artworx;

/// <summary>A text screen of the Artworx ANSI editor (.adf): 80 cells a row, with the font and the 64 colours of the VGA. See SPEC.md.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg, ConformanceOracle.AnsiLove)]
public readonly record struct ArtworxFile :
  IImageFormatReader<ArtworxFile>, IImageFormatWriter<ArtworxFile>,
  IImageToRawImage<ArtworxFile>, IImageFromRawImage<ArtworxFile>,
  IImageInfoReader<ArtworxFile> {

  /// <summary>Cells in a row.</summary>
  public const int ColumnCount = 80;

  internal const int PaletteSize = 64 * 3;
  internal const int FontSize = 256 * GlyphHeight;
  internal const int GlyphHeight = 16;
  internal const int CellsOffset = 1 + PaletteSize + FontSize;

  /// <summary>The entries of the 64 that no text colour uses, up to where a short look into the file ends.</summary>
  private const int _FirstUnused = 8;
  private const int _LastUnused = 19;

  static string IImageFormatMetadata<ArtworxFile>.PrimaryExtension => ".adf";
  static string[] IImageFormatMetadata<ArtworxFile>.FileExtensions => [".adf"];
  static ArtworxFile IImageFormatReader<ArtworxFile>.FromSpan(ReadOnlySpan<byte> data) => ArtworxReader.FromSpan(data);
  static byte[] IImageFormatWriter<ArtworxFile>.ToBytes(ArtworxFile file) => ArtworxWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<ArtworxFile>.VideoModes => [
    new("Text, 80 columns", [(ColumnCount * 8, new IntegerRange(GlyphHeight, GlyphHeight * 4096, GlyphHeight))], [TextScreenPainter.Colors])
  ];

  /// <summary>The 1 at the start says little, but the editor leaves the colours text does not use as the VGA has them.</summary>
  static bool? IImageFormatMetadata<ArtworxFile>.MatchesSignature(ReadOnlySpan<byte> header) {
    const int start = 1 + _FirstUnused * 3;
    const int end = 1 + (_LastUnused + 1) * 3;
    return header.Length >= end && header[0] == 1 && header[start..end].SequenceEqual(DefaultPalette.AsSpan(start - 1, end - start)) ? true : null;
  }

  /// <summary>The 64 colours a VGA starts with, 6 bits a channel.</summary>
  internal static byte[] DefaultPalette { get; } = _DefaultPalette();

  /// <summary>Which of the 64 entries each of the 16 text colours shows.</summary>
  internal static ReadOnlySpan<byte> Registers => [0, 1, 2, 3, 4, 5, 20, 7, 56, 57, 58, 59, 60, 61, 62, 63];

  /// <summary>Number of rows.</summary>
  public int RowCount => (this.Cells?.Length ?? 0) / (ColumnCount * 2);

  /// <summary>64 colours, red, green and blue from 0 to 63.</summary>
  public byte[] Palette { get; init; }

  /// <summary>256 characters of 16 rows, highest bit left.</summary>
  public byte[] Font { get; init; }

  /// <summary>Character and attribute of every cell, row by row.</summary>
  public byte[] Cells { get; init; }

  /// <summary>What a SAUCE record behind the picture says about it, or null.</summary>
  public SauceRecord? Sauce { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = ArtworxReader.FromSpan(header);
      return new(ColumnCount * 8, file.RowCount * GlyphHeight, 4, "Indexed", "None");
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(ArtworxFile file) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    var levels = new byte[TextScreenPainter.Colors * 3];
    for (var i = 0; i < TextScreenPainter.Colors; ++i)
      file.Palette.AsSpan(Registers[i] * 3, 3).CopyTo(levels.AsSpan(i * 3));

    return TextScreenPainter.Paint(
      file.Cells, ColumnCount, file.Font, GlyphHeight, TextScreenPainter.Widen(levels, "Artworx"), metadata: file.Sauce?.ToMetadata());
  }

  public static ArtworxFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    TextScreenFitter.RequireSize(image, ColumnCount, ColumnCount, 1, "Artworx");
    var screen = TextScreenFitter.Fit(image);
    var palette = (byte[])DefaultPalette.Clone();
    for (var i = 0; i < TextScreenPainter.Colors; ++i)
      screen.Levels.AsSpan(i * 3, 3).CopyTo(palette.AsSpan(Registers[i] * 3));

    // Colour 6 is entry 20, but there are readers that look at entry 6.
    palette.AsSpan(20 * 3, 3).CopyTo(palette.AsSpan(6 * 3));
    return new() { Palette = palette, Font = screen.Font, Cells = screen.Cells, Sauce = SauceRecord.FromMetadata(image.Metadata) };
  }

  private static byte[] _DefaultPalette() {
    var result = new byte[PaletteSize];
    for (var i = 0; i < result.Length; ++i) {
      var (color, channel) = Math.DivRem(i, 3);
      result[i] = (byte)((color >> (2 - channel) & 1) * 42 + (color >> (5 - channel) & 1) * 21);
    }

    return result;
  }
}
