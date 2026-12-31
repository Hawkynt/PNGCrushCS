using System;
using System.Linq;
using FileFormat.AnsiArt;
using FileFormat.Core;
using FileFormat.TextMode;

namespace FileFormat.Nfo;

/// <summary>
/// NFO/DIZ "info file": lines of CP437 text, traditionally hand-laid with box-drawing characters. Some have the codes of ANSI art
/// for colours, and a SAUCE record. See SPEC.md.
/// </summary>
[FormatMimeType("text/x-nfo")]
[VerifiedBy(ConformanceOracle.AnsiLove)]
public readonly record struct NfoFile : IImageFormatReader<NfoFile>, IImageFormatWriter<NfoFile>, IImageToRawImage<NfoFile>, IImageFromRawImage<NfoFile> {

  internal const string Name = "NFO";

  /// <summary>The file type of these files in a SAUCE record: text without codes.</summary>
  internal const byte SauceFileType = 0;

  /// <summary>The one colour of letters.</summary>
  internal const byte LetterColor = 7;

  static string IImageFormatMetadata<NfoFile>.PrimaryExtension => ".nfo";
  static string[] IImageFormatMetadata<NfoFile>.FileExtensions => [".nfo", ".diz"];
  static NfoFile IImageFormatReader<NfoFile>.FromSpan(ReadOnlySpan<byte> data) => NfoReader.FromSpan(data);
  static byte[] IImageFormatWriter<NfoFile>.ToBytes(NfoFile file) => NfoWriter.ToBytes(file);

  /// <summary>
  /// Whole cells of the font, in two colours.
  /// </summary>
  /// <remarks>
  /// Two, not the sixteen its neighbours take: a picture is stored as plain text, which has no colours,
  /// so every cell is drawn light grey on black. ANSI art is the format for more.
  /// </remarks>
  static VideoMode[] IImageFormatMetadata<NfoFile>.VideoModes => [
    new("Text", [TextModeGrid.Dimensions], [2])
  ];

  /// <summary>Fewest columns of a file that does not state its width (classic 80-column scene NFO).</summary>
  public const int DefaultColumnCount = 80;

  /// <summary>The characters with their colours, and what SAUCE says about them. Plain text has letter 7 on ground 0 everywhere.</summary>
  public AnsiArtFile Screen { get; init; }

  /// <summary>Cells in a row.</summary>
  public int ColumnCount => this.Screen.ColumnCount;

  /// <summary>Rows of cells.</summary>
  public int RowCount => this.Screen.RowCount;

  public static RawImage ToRawImage(NfoFile file) {
    ArgumentNullException.ThrowIfNull(file.Screen.Cells);
    return file.Screen.Cells.Length == 0
      ? new() { Width = 0, Height = 0, Format = PixelFormat.Rgb24, PixelData = [] }
      : AnsiArtFile.ToRawImage(file.Screen);
  }

  /// <summary>The one ground and the one letter colour there are, the latter in every other place of the palette.</summary>
  private static readonly byte[] _LightOnBlack = [.. new byte[3], .. Enumerable.Repeat((byte)0xAA, 45)];

  public static NfoFile FromRawImage(RawImage image) {
    var screen = AnsiArtFile.Fit(image, Name, _LightOnBlack, groundColors: 1);
    var fontName = screen.Font?.CellHeight == 16 ? "" : SauceRecord.NameOf(screen.Font);
    var sauce = SauceRecord.FromMetadata(image.Metadata) ?? (fontName.Length > 0 ? new() : null);
    return new() {
      Screen = new() {
        ColumnCount = screen.ColumnCount,
        RowCount = screen.RowCount,
        Cells = [.. screen.Cells.Select(static c => new TextCell(c.CodePoint, LetterColor, 0))],
        Sauce = sauce == null ? null : sauce with {
          DataType = SauceRecord.CharacterDataType,
          FileType = SauceFileType,
          TInfo1 = (ushort)screen.ColumnCount,
          TInfo2 = (ushort)Math.Min(screen.RowCount, ushort.MaxValue),
          Flags = SauceFlags.EightDots,
          FontName = fontName,
        },
      },
    };
  }
}
