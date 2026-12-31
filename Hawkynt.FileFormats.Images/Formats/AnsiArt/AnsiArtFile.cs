using System;
using System.Linq;
using FileFormat.Core;
using FileFormat.TextMode;

namespace FileFormat.AnsiArt;

/// <summary>
/// ANSI art file (.ans): CP437 text mixed with CSI escape sequences for colour and cursor positioning.
/// An optional SAUCE record behind it says how wide it is, how it is to be shown and who made it. See SPEC.md.
/// </summary>
[FormatMimeType("text/x-ansi")]
[VerifiedBy(ConformanceOracle.AnsiLove)]
public readonly record struct AnsiArtFile : IImageFormatReader<AnsiArtFile>, IImageFormatWriter<AnsiArtFile>, IImageToRawImage<AnsiArtFile>, IImageFromRawImage<AnsiArtFile> {

  internal const string Name = "ANSI art";

  /// <summary>The file type of these files in a SAUCE record for text with codes in it.</summary>
  internal const byte SauceFileType = 1;

  static string IImageFormatMetadata<AnsiArtFile>.PrimaryExtension => ".ans";
  static string[] IImageFormatMetadata<AnsiArtFile>.FileExtensions => [".ans", ".ansi"];
  static AnsiArtFile IImageFormatReader<AnsiArtFile>.FromSpan(ReadOnlySpan<byte> data) => AnsiArtReader.FromSpan(data);
  static byte[] IImageFormatWriter<AnsiArtFile>.ToBytes(AnsiArtFile file) => AnsiArtWriter.ToBytes(file);

  /// <summary>
  /// A picture here is a grid of characters, so only whole cells of the font can be expressed.
  /// </summary>
  /// <remarks>
  /// Declaring nothing left callers to find that out by having the write throw, and a caller that
  /// asks what sizes are allowed and is told "any" has been answered wrongly rather than not at all.
  /// The step is the font's cell, so it follows a font swap instead of hard-coding 8 by 16.
  /// </remarks>
  static VideoMode[] IImageFormatMetadata<AnsiArtFile>.VideoModes => [
    new("Text", [TextModeGrid.Dimensions], [TextPalette.ColorCount])
  ];

  public int ColumnCount { get; init; }
  public int RowCount { get; init; }

  /// <summary>Character, two of 16 colours and blinking of every cell, row by row. A file has either blinking letters or bright grounds.</summary>
  public TextCell[] Cells { get; init; }

  /// <summary>The colours of 24 bits that cells have instead of those of 16, or null where the file has none.</summary>
  public AnsiArtColors[]? TrueColors { get; init; }

  /// <summary>What the SAUCE record behind the text says about it, or null.</summary>
  public SauceRecord? Sauce { get; init; }

  public static RawImage ToRawImage(AnsiArtFile file) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    var font = SauceRecord.FontOfText(file.Sauce, Name, canSubstitute: true);
    var nineDots = file.Sauce?.HasNineDots == true;
    var metadata = file.Sauce?.ToMetadata();
    if (file.TrueColors is not { } colors)
      return TextScreenPainter.Paint(
        [.. file.Cells.SelectMany(static c => new[] { c.CodePoint, (byte)(c.Background << 4 | c.Foreground & 0x0F) })],
        file.ColumnCount, font.GlyphData, font.CellHeight, (byte[])TextPalette.DefaultEga.Clone(), nineDots: nineDots, metadata: metadata);

    return TextScreenPainter.Paint(
      (TrueColorCell[])[.. file.Cells.Zip(colors, static (c, own) => new TrueColorCell(c.CodePoint, own.Letter ?? _Ega(c.Foreground), own.Ground ?? _Ega(c.Background)))],
      file.ColumnCount, font, nineDots, metadata);
  }

  private static CellColor _Ega(byte color) => TextPalette.DefaultEga.AsSpan((color & 0x0F) * 3, 3) is [var r, var g, var b] ? new(r, g, b) : default;

  public static AnsiArtFile FromRawImage(RawImage image) {
    var screen = Fit(image, "ANSI");
    return new() {
      ColumnCount = screen.ColumnCount,
      RowCount = screen.RowCount,
      Cells = screen.Cells,
      Sauce = (SauceRecord.FromMetadata(image.Metadata) ?? new()) with {
        DataType = SauceRecord.CharacterDataType,
        FileType = SauceFileType,
        TInfo1 = (ushort)screen.ColumnCount,
        TInfo2 = (ushort)Math.Min(screen.RowCount, ushort.MaxValue),
        Flags = SauceFlags.NonBlink | SauceFlags.EightDots,
        FontName = SauceRecord.NameOf(screen.Font),
      },
    };
  }

  /// <summary>Draws a picture with characters that text with codes in it can have.</summary>
  /// <param name="image">The picture, whole cells of the font.</param>
  /// <param name="format">Name of the format, for messages.</param>
  /// <param name="palette">16 colours, or null for those of the EGA.</param>
  /// <param name="groundColors">How many of them, from the first, a ground can have.</param>
  internal static TextScreen Fit(RawImage image, string format, byte[]? palette = null, int groundColors = TextPalette.ColorCount) {
    ArgumentNullException.ThrowIfNull(image);

    // The font that stands for none chosen has made-up shapes; a file without a font is shown with that of the VGA.
    var font = ReferenceEquals(BitmapFont.Default, BitmapFont.DefaultVga8x16) ? BitmapFontEmbedded.IbmVga8x16 : BitmapFont.Default;
    if (image.Width % font.CellWidth != 0 || image.Height % font.CellHeight != 0)
      throw new ArgumentException($"{format} requires the source image to align to the {font.CellWidth}×{font.CellHeight} text-cell grid.", nameof(image));
    var cols = image.Width / font.CellWidth;
    var rows = image.Height / font.CellHeight;
    if (cols > SauceRecord.MaxColumns || (long)cols * rows > TextScreenPainter.MaxCells)
      throw new ArgumentException($"{format} has at most {SauceRecord.MaxColumns} columns and {TextScreenPainter.MaxCells} cells, not {cols}×{rows}.", nameof(image));

    image = image.EnsureFormat(PixelFormat.Rgb24);
    return TextScreenQuantizer.FromRgb24(
      image.PixelData, image.Width, image.Height, cols, rows, font, palette, groundColors,
      missing: [.. AnsiArtWriter.NotCharacters, AnsiArtReader.Escape], reluctant: VgaTextFont.DifferentElsewhere);
  }
}

/// <summary>Colours of 24 bits of a cell.</summary>
/// <param name="Letter">Colour of the letter, or null for one of the 16.</param>
/// <param name="Ground">Colour behind it, or null for one of the 16.</param>
public readonly record struct AnsiArtColors(CellColor? Letter, CellColor? Ground);
