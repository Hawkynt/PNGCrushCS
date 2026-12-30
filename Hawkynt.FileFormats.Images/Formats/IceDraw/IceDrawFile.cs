using System;
using System.IO;
using FileFormat.Core;
using FileFormat.TextMode;

namespace FileFormat.IceDraw;

/// <summary>A text screen of iCE Draw (.idf): packed cells, the font and 16 colours. See SPEC.md.</summary>
[FormatMagicBytes([0x04, (byte)'1', (byte)'.', (byte)'4'])]
[VerifiedBy(ConformanceOracle.AnsiLove)]
public readonly record struct IceDrawFile :
  IImageFormatReader<IceDrawFile>, IImageFormatWriter<IceDrawFile>,
  IImageToRawImage<IceDrawFile>, IImageFromRawImage<IceDrawFile>,
  IImageInfoReader<IceDrawFile> {

  internal const int HeaderSize = 12;
  internal const int GlyphHeight = 16;
  internal const int FontSize = 256 * GlyphHeight;
  internal const int PaletteSize = TextScreenPainter.Colors * 3;

  /// <summary>Cells in a row of the files iCE Draw makes.</summary>
  private const int _Columns = 80;

  static string IImageFormatMetadata<IceDrawFile>.PrimaryExtension => ".idf";
  static string[] IImageFormatMetadata<IceDrawFile>.FileExtensions => [".idf"];
  static IceDrawFile IImageFormatReader<IceDrawFile>.FromSpan(ReadOnlySpan<byte> data) => IceDrawReader.FromSpan(data);
  static byte[] IImageFormatWriter<IceDrawFile>.ToBytes(IceDrawFile file) => IceDrawWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<IceDrawFile>.VideoModes => [
    new("Text, 80 columns", [(_Columns * 8, new IntegerRange(GlyphHeight, GlyphHeight * 4096, GlyphHeight))], [TextScreenPainter.Colors])
  ];

  /// <summary>Left, top, right and bottom of the window, both ends included.</summary>
  public (ushort Left, ushort Top, ushort Right, ushort Bottom) Window { get; init; }

  /// <summary>Cells in a row.</summary>
  public int ColumnCount => this.Window.Right - this.Window.Left + 1;

  /// <summary>Number of rows; the window does not tell it.</summary>
  public int RowCount => (this.Cells?.Length ?? 0) / 2 / Math.Max(1, this.ColumnCount);

  /// <summary>Character and attribute of every cell, row by row.</summary>
  public byte[] Cells { get; init; }

  /// <summary>256 characters of 16 rows, highest bit left.</summary>
  public byte[] Font { get; init; }

  /// <summary>16 colours, red, green and blue from 0 to 63.</summary>
  public byte[] Palette { get; init; }

  /// <summary>What a SAUCE record behind the picture says about it, or null.</summary>
  public SauceRecord? Sauce { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = IceDrawReader.FromSpan(header);
      return new(file.ColumnCount * 8, file.RowCount * GlyphHeight, 4, "Indexed", "RLE");
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(IceDrawFile file) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    return TextScreenPainter.Paint(
      file.Cells, file.ColumnCount, file.Font, GlyphHeight, TextScreenPainter.Widen(file.Palette, "iCE Draw"), metadata: file.Sauce?.ToMetadata());
  }

  public static IceDrawFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    TextScreenFitter.RequireSize(image, _Columns, _Columns, 1, "iCE Draw");
    var screen = TextScreenFitter.Fit(image);
    return new() {
      Window = (0, 0, _Columns - 1, 21),
      Cells = screen.Cells,
      Font = screen.Font,
      Palette = screen.Levels,
      Sauce = SauceRecord.FromMetadata(image.Metadata),
    };
  }
}
