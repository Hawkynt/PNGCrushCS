using System;
using System.IO;
using FileFormat.Core;
using FileFormat.TextMode;

namespace FileFormat.Tundra;

/// <summary>A text screen of TUNDRA Draw (.tnd), whose cells have two colours of 24 bits. See SPEC.md.</summary>
[FormatMagicBytes([0x18, (byte)'T', (byte)'U', (byte)'N', (byte)'D', (byte)'R', (byte)'A', (byte)'2', (byte)'4'])]
[VerifiedBy(ConformanceOracle.AnsiLove)]
public readonly record struct TundraFile :
  IImageFormatReader<TundraFile>, IImageFormatWriter<TundraFile>,
  IImageToRawImage<TundraFile>, IImageFromRawImage<TundraFile>,
  IImageInfoReader<TundraFile> {

  internal const string Name = "TUNDRA Draw";

  /// <summary>The file type of these files in a SAUCE record for text with codes in it.</summary>
  internal const byte SauceFileType = 8;

  internal static ReadOnlySpan<byte> Signature => "\u0018TUNDRA24"u8;

  static string IImageFormatMetadata<TundraFile>.PrimaryExtension => ".tnd";
  static string[] IImageFormatMetadata<TundraFile>.FileExtensions => [".tnd"];
  static TundraFile IImageFormatReader<TundraFile>.FromSpan(ReadOnlySpan<byte> data) => TundraReader.FromSpan(data);
  static byte[] IImageFormatWriter<TundraFile>.ToBytes(TundraFile file) => TundraWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<TundraFile>.VideoModes => [
    new("Text", [(new IntegerRange(8, 8 * SauceRecord.MaxColumns, 8), new IntegerRange(16, 16 * 4096, 16))], [1 << 24])
  ];

  /// <summary>Cells in a row.</summary>
  public int ColumnCount { get; init; }

  /// <summary>Number of rows.</summary>
  public int RowCount => (this.Cells?.Length ?? 0) / Math.Max(1, this.ColumnCount);

  /// <summary>The cells, row by row.</summary>
  public TrueColorCell[] Cells { get; init; }

  /// <summary>What the SAUCE record behind the screen says about it, or null.</summary>
  public SauceRecord? Sauce { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = TundraReader.FromSpan(header);
      return new(file.ColumnCount * (file.Sauce?.HasNineDots == true ? 9 : 8), file.RowCount * SauceRecord.FontOfText(file.Sauce, Name).CellHeight, 24, "RGB", "None");
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(TundraFile file) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    return TextScreenPainter.Paint(file.Cells, file.ColumnCount, SauceRecord.FontOfText(file.Sauce, Name), file.Sauce?.HasNineDots == true, file.Sauce?.ToMetadata());
  }

  public static TundraFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    TextScreenFitter.RequireSize(image, 1, SauceRecord.MaxColumns, 1, Name, TextScreenPainter.MaxTrueColorCells);
    var columns = image.Width / 8;
    var rows = image.Height / 16;
    return new() {
      ColumnCount = columns,
      Cells = TrueColorFitter.Fit(image, BitmapFontEmbedded.IbmVga8x16.GlyphData, reluctant: [1, 2, 3, 4, 5, 6, .. VgaTextFont.DifferentElsewhere]),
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
