using System;
using System.IO;
using FileFormat.Core;
using FileFormat.TextMode;

namespace FileFormat.BinaryText;

/// <summary>The memory of a VGA text screen (.bin), a character and an attribute for each cell, often with a SAUCE record. See SPEC.md.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public readonly record struct BinaryTextFile :
  IImageFormatReader<BinaryTextFile>, IImageFormatWriter<BinaryTextFile>,
  IImageToRawImage<BinaryTextFile>, IImageFromRawImage<BinaryTextFile>,
  IImageInfoReader<BinaryTextFile> {

  /// <summary>Cells in a row where nothing says otherwise.</summary>
  public const int DefaultColumnCount = 160;

  /// <summary>The most cells in a row that SAUCE can state.</summary>
  public const int MaxColumnCount = byte.MaxValue * 2;

  static string IImageFormatMetadata<BinaryTextFile>.PrimaryExtension => ".bin";
  static string[] IImageFormatMetadata<BinaryTextFile>.FileExtensions => [".bin"];
  static BinaryTextFile IImageFormatReader<BinaryTextFile>.FromSpan(ReadOnlySpan<byte> data) => BinaryTextReader.FromSpan(data);
  static byte[] IImageFormatWriter<BinaryTextFile>.ToBytes(BinaryTextFile file) => BinaryTextWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<BinaryTextFile>.VideoModes => [
    new("Text", [(new IntegerRange(16, MaxColumnCount * 8, 16), new IntegerRange(16, 16 * 4096, 16))], [TextScreenPainter.Colors])
  ];

  static bool? IImageFormatMetadata<BinaryTextFile>.MatchesContent(ReadOnlySpan<byte> data) {
    try {
      BinaryTextReader.FromSpan(data);
      return true;
    } catch (InvalidDataException) {
      return false;
    }
  }

  /// <summary>Cells in a row.</summary>
  public int ColumnCount { get; init; }

  /// <summary>Number of rows.</summary>
  public int RowCount => (this.Cells?.Length ?? 0) / 2 / Math.Max(1, this.ColumnCount);

  /// <summary>Character and attribute of every cell, row by row.</summary>
  public byte[] Cells { get; init; }

  /// <summary>What the SAUCE record behind the picture says about it, or null.</summary>
  public SauceRecord? Sauce { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = BinaryTextReader.FromSpan(header);
      return new(file.ColumnCount * (file.Sauce?.HasNineDots == true ? 9 : 8), file.RowCount * SauceRecord.FontOf(file.Sauce, "Binary Text", VgaTextFont.Text8x16).CellHeight, 4, "Indexed", "None");
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(BinaryTextFile file) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    var font = SauceRecord.FontOf(file.Sauce, "Binary Text", VgaTextFont.Text8x16);
    return TextScreenPainter.Paint(
      file.Cells, file.ColumnCount, font.GlyphData, font.CellHeight, (byte[])TextPalette.DefaultEga.Clone(),
      nonBlink: file.Sauce?.Flags.HasFlag(SauceFlags.NonBlink) == true, nineDots: file.Sauce?.HasNineDots == true, file.Sauce?.ToMetadata());
  }

  public static BinaryTextFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    TextScreenFitter.RequireSize(image, 2, MaxColumnCount, 2, "Binary Text");
    var columns = image.Width / 8;
    return new() {
      ColumnCount = columns,
      Cells = TextScreenFitter.Fit(image, VgaTextFont.Text8x16.GlyphData, TextPalette.DefaultEga),
      Sauce = (SauceRecord.FromMetadata(image.Metadata) ?? new()) with {
        DataType = SauceRecord.BinaryTextDataType,
        FileType = (byte)(columns / 2),
        Flags = SauceFlags.NonBlink | SauceFlags.EightDots,
        FontName = "IBM VGA",
      },
    };
  }
}
