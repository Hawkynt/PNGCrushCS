using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;
using FileFormat.TextMode;

namespace FileFormat.AnsiArt;

/// <summary>
/// ANSI art file (.ans): CP437 text mixed with CSI escape sequences for colour and cursor positioning.
/// Text that clears the screen or draws over itself is an animation (ANSImation) and has several pictures.
/// An optional SAUCE record behind it says how wide it is, how it is to be shown and who made it. See SPEC.md.
/// </summary>
[FormatMimeType("text/x-ansi")]
[VerifiedBy(ConformanceOracle.AnsiLove)]
public readonly record struct AnsiArtFile : IImageFormatReader<AnsiArtFile>, IImageFormatWriter<AnsiArtFile>, IImageToRawImage<AnsiArtFile>, IImageFromRawImage<AnsiArtFile>, IMultiImageFileFormat<AnsiArtFile> {

  internal const string Name = "ANSI art";

  /// <summary>The file type of these files in a SAUCE record for text with codes in it.</summary>
  internal const byte SauceFileType = 1;

  /// <summary>The file type of animations, whose record states the rows of the screen too.</summary>
  internal const byte SauceAnimationType = 2;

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

  /// <summary>
  /// The pictures of an animation, each as large as the screen and the first one that of <see cref="Cells"/>, or null for a still picture.
  /// How long each is seen is not stored: that was the speed of the line.
  /// </summary>
  public IReadOnlyList<AnsiArtPicture>? Pictures { get; init; }

  /// <summary>What the SAUCE record behind the text says about it, or null.</summary>
  public SauceRecord? Sauce { get; init; }

  public static int ImageCount(AnsiArtFile file) => file.Pictures?.Count ?? 1;

  public static RawImage ToRawImage(AnsiArtFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));
    return file.Pictures is { } pictures
      ? ToRawImage(file with { Cells = pictures[index].Cells, TrueColors = pictures[index].TrueColors })
      : ToRawImage(file);
  }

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
      Sauce = _SauceOf(image, screen, SauceFileType),
    };
  }

  /// <summary>Makes an animation of pictures of one size.</summary>
  /// <param name="images">The pictures in their order, whole cells of the font. Written, one that is black or the same as the one before is left out.</param>
  public static AnsiArtFile FromRawImages(IReadOnlyList<RawImage> images) {
    ArgumentNullException.ThrowIfNull(images);
    if (images.Count == 0)
      throw new ArgumentException("An animation has at least one picture.", nameof(images));

    TextScreen? first = null;
    var pictures = new AnsiArtPicture[images.Count];
    for (var i = 0; i < pictures.Length; ++i) {
      if (images[i].Width != images[0].Width || images[i].Height != images[0].Height)
        throw new ArgumentException($"ANSI animations have pictures of one size, not {images[0].Width}×{images[0].Height} and {images[i].Width}×{images[i].Height}.", nameof(images));

      var screen = Fit(images[i], "ANSI", missing: [.. AnsiArtPlayer.Controls]);
      first ??= screen;
      pictures[i] = new(screen.Cells);
    }

    if (first!.Cells.Length > AnsiArtPlayer.MaxScreenCells)
      throw new ArgumentException($"The screen of an ANSI animation has at most {AnsiArtPlayer.MaxScreenCells} cells, not {first.Cells.Length}.", nameof(images));

    return new() {
      ColumnCount = first.ColumnCount,
      RowCount = first.RowCount,
      Cells = pictures[0].Cells,
      Pictures = pictures,
      Sauce = _SauceOf(images[0], first, SauceAnimationType),
    };
  }

  private static SauceRecord _SauceOf(RawImage image, TextScreen screen, byte fileType) => (SauceRecord.FromMetadata(image.Metadata) ?? new()) with {
    DataType = SauceRecord.CharacterDataType,
    FileType = fileType,
    TInfo1 = (ushort)screen.ColumnCount,
    TInfo2 = (ushort)Math.Min(screen.RowCount, ushort.MaxValue),
    Flags = SauceFlags.NonBlink | SauceFlags.EightDots,
    FontName = SauceRecord.NameOf(screen.Font),
  };

  /// <summary>Draws a picture with characters that text with codes in it can have.</summary>
  /// <param name="image">The picture, whole cells of the font.</param>
  /// <param name="format">Name of the format, for messages.</param>
  /// <param name="palette">16 colours, or null for those of the EGA.</param>
  /// <param name="groundColors">How many of them, from the first, a ground can have.</param>
  /// <param name="missing">Characters that must not be used besides those no text can have.</param>
  internal static TextScreen Fit(RawImage image, string format, byte[]? palette = null, int groundColors = TextPalette.ColorCount, byte[]? missing = null) {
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
      missing: [.. AnsiArtWriter.NotCharacters, AnsiArtReader.Escape, .. missing ?? []], reluctant: VgaTextFont.DifferentElsewhere);
  }
}

/// <summary>Colours of 24 bits of a cell.</summary>
/// <param name="Letter">Colour of the letter, or null for one of the 16.</param>
/// <param name="Ground">Colour behind it, or null for one of the 16.</param>
public readonly record struct AnsiArtColors(CellColor? Letter, CellColor? Ground);
