using System;
using System.IO;
using FileFormat.Core;
using FileFormat.TextMode;

namespace FileFormat.PcBoard;

/// <summary>A display file of the PCBoard bulletin board (.pcb), text with @-codes for colours. See SPEC.md.</summary>
[VerifiedBy(ConformanceOracle.AnsiLove)]
public readonly record struct PcBoardFile :
  IImageFormatReader<PcBoardFile>, IImageFormatWriter<PcBoardFile>,
  IImageToRawImage<PcBoardFile>, IImageFromRawImage<PcBoardFile>,
  IImageInfoReader<PcBoardFile> {

  internal const string Name = "PCBoard";

  /// <summary>The file type of these files in a SAUCE record for text with codes in it.</summary>
  internal const byte SauceFileType = 4;

  static string IImageFormatMetadata<PcBoardFile>.PrimaryExtension => ".pcb";
  static string[] IImageFormatMetadata<PcBoardFile>.FileExtensions => [".pcb"];
  static PcBoardFile IImageFormatReader<PcBoardFile>.FromSpan(ReadOnlySpan<byte> data) => PcBoardReader.FromSpan(data);
  static byte[] IImageFormatWriter<PcBoardFile>.ToBytes(PcBoardFile file) => PcBoardWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<PcBoardFile>.VideoModes => [
    new("Text, 80 columns", [(SauceRecord.DefaultColumns * 8, new IntegerRange(16, 16 * 4096, 16))], [TextScreenPainter.Colors])
  ];

  static bool? IImageFormatMetadata<PcBoardFile>.MatchesContent(ReadOnlySpan<byte> data) {
    SauceRecord.Detach(data, out var content);
    return PcBoardReader.IsPcBoard(content);
  }

  /// <summary>Cells in a row.</summary>
  public int ColumnCount { get; init; }

  /// <summary>Number of rows.</summary>
  public int RowCount => (this.Cells?.Length ?? 0) / 2 / Math.Max(1, this.ColumnCount);

  /// <summary>Character and attribute of every cell, row by row.</summary>
  public byte[] Cells { get; init; }

  /// <summary>What the SAUCE record behind the text says about it, or null.</summary>
  public SauceRecord? Sauce { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = PcBoardReader.FromSpan(header);
      return new(file.ColumnCount * (file.Sauce?.HasNineDots == true ? 9 : 8), file.RowCount * SauceRecord.FontOfText(file.Sauce, Name).CellHeight, 4, "Indexed", "None");
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(PcBoardFile file) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    var font = SauceRecord.FontOfText(file.Sauce, Name);
    return TextScreenPainter.Paint(
      file.Cells, file.ColumnCount, font.GlyphData, font.CellHeight, (byte[])TextPalette.DefaultEga.Clone(),
      nonBlink: file.Sauce?.Flags.HasFlag(SauceFlags.NonBlink) == true, nineDots: file.Sauce?.HasNineDots == true, file.Sauce?.ToMetadata());
  }

  public static PcBoardFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    TextScreenFitter.RequireSize(image, 1, SauceRecord.MaxColumns, 1, Name);
    var columns = image.Width / 8;
    var rows = image.Height / 16;
    return new() {
      ColumnCount = columns,
      Cells = TextScreenFitter.Fit(
        image, BitmapFontEmbedded.IbmVga8x16.GlyphData, TextPalette.DefaultEga,
        missing: [.. PcBoardWriter.NotCharacters, PcBoardReader.Escape], reluctant: [PcBoardReader.At, .. VgaTextFont.DifferentElsewhere]),
      Sauce = (SauceRecord.FromMetadata(image.Metadata) ?? new()) with {
        DataType = SauceRecord.CharacterDataType,
        FileType = SauceFileType,
        TInfo1 = (ushort)columns,
        TInfo2 = (ushort)Math.Min(rows, ushort.MaxValue),
        Flags = SauceFlags.NonBlink | SauceFlags.EightDots,
        FontName = "IBM VGA",
      },
    };
  }
}
