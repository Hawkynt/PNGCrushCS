using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.BdfFont;
using FileFormat.Core;
using FileFormat.PcScreenFont;

namespace FileFormat.UnifontHex;

/// <summary>A font of GNU Unifont (.hex), drawn as a sheet of its glyphs. See SPEC.md.</summary>
[VerifiedBy(ConformanceOracle.None)] // Deark draws a chart by code point and monobit a font, neither this sheet; UnifontHexTests asks Deark.
[FormatDetectionPriority(900)]
public sealed record UnifontHexFile
  : IImageFormatReader<UnifontHexFile>, IImageToRawImage<UnifontHexFile>,
    IImageFromRawImage<UnifontHexFile>, IImageFormatWriter<UnifontHexFile>,
    IImageInfoReader<UnifontHexFile> {

  /// <summary>How many rows the glyphs of Unifont have.</summary>
  public const int UnifontHeight = 16;

  private const int _Columns = PcScreenFontFile.SheetColumns;

  private static readonly int[] _Widths = [8, 16, 24, 32];

  static string IImageFormatMetadata<UnifontHexFile>.PrimaryExtension => ".hex";
  static string[] IImageFormatMetadata<UnifontHexFile>.FileExtensions => [".hex"];
  static UnifontHexFile IImageFormatReader<UnifontHexFile>.FromSpan(ReadOnlySpan<byte> data) => UnifontHexReader.FromSpan(data);
  static byte[] IImageFormatWriter<UnifontHexFile>.ToBytes(UnifontHexFile file) => UnifontHexWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<UnifontHexFile>.VideoModes => [
    new("Glyph sheet", [.. _Widths.Select(static width => ((IntegerRange)(width * _Columns), new IntegerRange(UnifontHeight, int.MaxValue / UnifontHeight * UnifontHeight, UnifontHeight)))], [2]),
    new("One row of glyphs", [.. _Widths.Select(static width => (new IntegerRange(width, width * _Columns, width), (IntegerRange)UnifontHeight))], [2]),
  ];

  /// <summary>Whether the first line that is no comment is a glyph.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => UnifontHexReader.MatchesSignature(header);

  /// <summary>The glyphs in the order of the file, all of one height.</summary>
  public IReadOnlyList<UnifontHexGlyph> Glyphs { get; init; } = [];

  /// <summary>The comments and empty lines behind the last glyph.</summary>
  public IReadOnlyList<string> Notes { get; init; } = [];

  /// <remarks>Counts the glyphs in the bytes it is given.</remarks>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var glyphs = UnifontHexReader.FromSpan(header).Glyphs;
      var (width, height) = PcScreenFontHeader.Sheet(glyphs.Max(static glyph => glyph.Width), glyphs[0].Height, glyphs.Count);
      return new(width, height, 1, "Indexed", "None");
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Draws the glyph sheet, sixteen to a row, white on black.</summary>
  public static RawImage ToRawImage(UnifontHexFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return BdfFontFile.ToRawImage(new() {
      Glyphs = [.. file.Glyphs.Select(static glyph => new BdfFontGlyph { Box = new(glyph.Width, glyph.Height, 0, 0), Bitmap = glyph.Bitmap })],
    });
  }

  /// <summary>Cuts a font out of a glyph sheet with cells 16 rows high.</summary>
  public static UnifontHexFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var cell = Array.Find(_Widths, width => image.Width % width == 0
      && (image.Height == UnifontHeight ? image.Width <= width * _Columns : image.Width == width * _Columns));
    if (cell == 0 || image.Width < 1 || image.Height < 1 || image.Height % UnifontHeight != 0)
      throw new ArgumentException($"A sheet of Unifont is 128, 256, 384 or 512 pixels wide and a multiple of 16 high, not {image.Width}x{image.Height}.", nameof(image));

    var columns = image.Width / cell;
    var count = checked(image.Height / UnifontHeight * columns);
    var pixels = GlyphSheet.Sample(image, image.Width, image.Height);
    var glyphs = new UnifontHexGlyph[count];
    var isCellNeeded = false;
    for (var i = 0; i < count; ++i) {
      var left = (i / columns * UnifontHeight * image.Width) + i % columns * cell;
      var bitmap = _Cut(pixels, left, image.Width, cell);
      var width = _InkedWidth(bitmap, cell);
      isCellNeeded |= width == cell;
      glyphs[i] = new() { CodePoint = UnicodeNumbering.CodePointOf(i), Width = width, Bitmap = _Narrow(bitmap, cell, width) };
    }

    if (!isCellNeeded)
      glyphs[0] = glyphs[0] with { Width = cell, Bitmap = _Cut(pixels, 0, image.Width, cell) };

    return new() { Glyphs = glyphs };
  }

  private static byte[] _Cut(bool[] pixels, int start, int sheetWidth, int width) {
    var stride = width / 8;
    var bitmap = new byte[stride * UnifontHeight];
    for (var y = 0; y < UnifontHeight; ++y)
      for (var x = 0; x < width; ++x)
        if (pixels[start + y * sheetWidth + x])
          bitmap[y * stride + (x >> 3)] |= (byte)(0x80 >> (x & 7));

    return bitmap;
  }

  /// <summary>The smallest width a glyph may have without losing ink.</summary>
  private static int _InkedWidth(byte[] bitmap, int width) {
    var stride = width / 8;
    for (var column = stride - 1; column > 0; --column)
      for (var y = 0; y < UnifontHeight; ++y)
        if (bitmap[y * stride + column] != 0)
          return (column + 1) * 8;

    return 8;
  }

  private static byte[] _Narrow(byte[] bitmap, int from, int to) {
    if (from == to)
      return bitmap;

    var narrow = new byte[to / 8 * UnifontHeight];
    for (var y = 0; y < UnifontHeight; ++y)
      bitmap.AsSpan(y * from / 8, to / 8).CopyTo(narrow.AsSpan(y * to / 8));

    return narrow;
  }
}
