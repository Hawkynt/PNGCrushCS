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
      return new(file.ColumnCount * (_HasNineDots(file.Sauce) ? 9 : 8), file.RowCount * _FontOf(file.Sauce).CellHeight, 4, "Indexed", "None");
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(BinaryTextFile file) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    var font = _FontOf(file.Sauce);
    return TextScreenPainter.Paint(
      file.Cells, file.ColumnCount, font.GlyphData, font.CellHeight, (byte[])TextPalette.DefaultEga.Clone(),
      nonBlink: file.Sauce?.Flags.HasFlag(SauceFlags.NonBlink) == true, nineDots: _HasNineDots(file.Sauce), file.Sauce?.ToMetadata());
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

  private static bool _HasNineDots(SauceRecord? sauce)
    => sauce != null && (sauce.Flags & (SauceFlags.EightDots | SauceFlags.NineDots)) == SauceFlags.NineDots;

  /// <summary>The font SAUCE names. Old records may have anything in that field, so only names of its list count.</summary>
  private static BitmapFont _FontOf(SauceRecord? sauce) {
    var name = sauce?.FontName ?? "";
    var family = name.EndsWith(" 437", StringComparison.Ordinal) ? name[..^4] : name;
    return family switch {
      "IBM VGA" => VgaTextFont.Text8x16,
      "IBM VGA50" or "IBM EGA43" => BitmapFontEmbedded.IbmCga8x8,
      "IBM EGA" => BitmapFontEmbedded.IbmEga8x14,
      _ when family.StartsWith("IBM ", StringComparison.Ordinal) || family.StartsWith("Amiga ", StringComparison.Ordinal)
          || family.StartsWith("C64 ", StringComparison.Ordinal) || family.StartsWith("Atari ", StringComparison.Ordinal)
        => throw new InvalidDataException($"Binary Text: the font \"{name}\" is not available."),
      _ => VgaTextFont.Text8x16,
    };
  }
}
