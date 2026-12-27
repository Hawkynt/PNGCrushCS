using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.PcScreenFont;

namespace FileFormat.BdfFont;

/// <summary>A font in Adobe's Glyph Bitmap Distribution Format (.bdf), drawn as a sheet of its glyphs.</summary>
/// <remarks>
/// Built from Adobe's <em>Glyph Bitmap Distribution Format (BDF) Specification</em>, version 2.2, with
/// FreeType's <c>bdflib.c</c> and libXfont's <c>bdfread.c</c> (both under MIT-style licences) for what readers make of files that
/// stray from it.
/// <para/>
/// The file is text, a keyword and its values to a line. It opens with what holds for the whole font, among it
/// <c>FONTBOUNDINGBOX</c>, the box all glyphs fit in. Then come the glyphs, each with a box of its own, placed
/// by its distance from the origin on the baseline, and its rows in hexadecimal. Version 2.2 adds the
/// measures for text that runs down the page and lets a measure be stated once for all glyphs.
/// <para/>
/// What is drawn is the sheet the TrueType and PSF readers draw: sixteen glyphs to a row in the order they
/// are stored, whether or not a character is assigned to them, with nothing between them. A cell is the font's
/// box, and every glyph lies in it where its own box says. Some fonts have glyphs that reach out of the font's
/// box; the cell is then enlarged until all of them fit, so no pixel is lost.
/// <para/>
/// A set bit is the lit pixel, white on black. X11 knows no other depth, but FreeType and the editors xmbdfed
/// and gbdfed keep grey glyphs of two, four or eight bits by a fourth number after <c>SIZE</c>; those are read
/// and written as well.
/// </remarks>
[FormatMagicBytes([0x53, 0x54, 0x41, 0x52, 0x54, 0x46, 0x4F, 0x4E, 0x54, 0x20])]
[FormatMimeType("application/x-font-bdf")]
public sealed record BdfFontFile
  : IImageFormatReader<BdfFontFile>, IImageToRawImage<BdfFontFile>,
    IImageFromRawImage<BdfFontFile>, IImageFormatWriter<BdfFontFile>,
    IImageInfoReader<BdfFontFile> {

  /// <summary>How many glyphs there are to a row of the sheet.</summary>
  public const int SheetColumns = PcScreenFontFile.SheetColumns;

  private static readonly byte[] _Palette = [0, 0, 0, 255, 255, 255];

  static string IImageFormatMetadata<BdfFontFile>.PrimaryExtension => ".bdf";
  static string[] IImageFormatMetadata<BdfFontFile>.FileExtensions => [".bdf"];
  static BdfFontFile IImageFormatReader<BdfFontFile>.FromSpan(ReadOnlySpan<byte> data) => BdfFontReader.FromSpan(data);
  static byte[] IImageFormatWriter<BdfFontFile>.ToBytes(BdfFontFile file) => BdfFontWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<BdfFontFile>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  /// <summary>Which version of the format the file states, such as <c>2.1</c>.</summary>
  public string Version { get; init; } = "2.1";

  /// <summary>The comment lines from anywhere in the file, in order. They are written at its start.</summary>
  public IReadOnlyList<string> Comments { get; init; } = [];

  /// <summary><c>CONTENTVERSION</c>, a number an installer counts up, or <c>null</c>.</summary>
  public int? ContentVersion { get; init; }

  /// <summary>What the font is called, in X11 fonts a name of fourteen parts.</summary>
  public string FontName { get; init; } = "";

  /// <summary>The point size of the glyphs.</summary>
  public double PointSize { get; init; }

  /// <summary>Pixels to the inch across, on the device the font is meant for.</summary>
  public int ResolutionX { get; init; }

  /// <summary>Pixels to the inch down.</summary>
  public int ResolutionY { get; init; }

  /// <summary>Bits to a pixel: 1, or 2, 4 or 8 in a grey font.</summary>
  public int BitsPerPixel { get; init; } = 1;

  /// <summary>The box the file states for the whole font.</summary>
  public BdfFontBox BoundingBox { get; init; }

  /// <summary><c>METRICSSET</c>: 0 for horizontal text, 1 for vertical, 2 for both, or <c>null</c> where the file is silent.</summary>
  public int? MetricsSet { get; init; }

  /// <summary>The measures of every glyph that states none itself.</summary>
  public BdfFontMetrics Metrics { get; init; }

  /// <summary>The property list, or <c>null</c> without one.</summary>
  public IReadOnlyList<BdfFontProperty>? Properties { get; init; }

  /// <summary>The glyphs in stored order.</summary>
  public IReadOnlyList<BdfFontGlyph> Glyphs { get; init; } = [];

  /// <summary>The box of one cell of the sheet: the font's own, enlarged where a glyph reaches out of it.</summary>
  public BdfFontBox Cell {
    get {
      var box = this.BoundingBox;
      foreach (var glyph in this.Glyphs)
        box = Union(box, glyph.Box);

      return box;
    }
  }

  /// <summary>The smallest box around two, of which an empty one counts for nothing.</summary>
  internal static BdfFontBox Union(BdfFontBox a, BdfFontBox b) {
    if (b.IsEmpty)
      return a;
    if (a.IsEmpty)
      return b;

    var x = Math.Min(a.X, b.X);
    var y = Math.Min(a.Y, b.Y);
    return checked(new(Math.Max(a.X + a.Width, b.X + b.Width) - x, Math.Max(a.Y + a.Height, b.Y + b.Height) - y, x, y));
  }

  /// <remarks>
  /// From the start of a longer file the size is the one its font box and number of glyphs give, which only a
  /// glyph further on that reaches out of the box could prove wrong.
  /// </remarks>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!header.StartsWith("STARTFONT "u8))
      return null;

    try {
      var file = BdfFontReader.Parse(header, allowPartial: true, out var count);
      var cell = file.Cell;
      if (cell.IsEmpty)
        return null;

      var (width, height) = PcScreenFontHeader.Sheet(cell.Width, cell.Height, count);
      return file.BitsPerPixel == 1
        ? new ImageInfo(width, height, 1, "Indexed", "None")
        : new ImageInfo(width, height, 8, "Grayscale", "None");
    } catch (Exception failure) when (failure is InvalidDataException or OverflowException) {
      return null;
    }
  }

  /// <summary>Draws the glyph sheet, white on black.</summary>
  public static RawImage ToRawImage(BdfFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var cell = file.Cell;
    if (cell.IsEmpty || file.Glyphs.Count == 0)
      throw new InvalidDataException("A font without a single pixel cannot be drawn.");

    var (width, height) = PcScreenFontHeader.Sheet(cell.Width, cell.Height, file.Glyphs.Count);
    return file.BitsPerPixel == 1 ? _DrawBilevel(file, cell, width, height) : _DrawGrey(file, cell, width, height);
  }

  private static RawImage _DrawBilevel(BdfFontFile file, BdfFontBox cell, int width, int height) {
    var pixels = new byte[((long)width * height + 7) / 8];
    for (var index = 0; index < file.Glyphs.Count; ++index) {
      var glyph = file.Glyphs[index];
      var (box, bitmap) = (glyph.Box, glyph.Bitmap);
      var stride = box.Stride(1);

      for (var y = 0; y < box.Height; ++y) {
        var target = _Target(cell, box, index, y, width);
        for (var x = 0; x < box.Width; ++x, ++target)
          if ((bitmap[y * stride + (x >> 3)] & (0x80 >> (x & 7))) != 0)
            pixels[target >> 3] |= (byte)(0x80 >> (int)(target & 7));
      }
    }

    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Indexed1,
      PixelData = pixels,
      Palette = _Palette[..],
      PaletteCount = 2,
    };
  }

  private static RawImage _DrawGrey(BdfFontFile file, BdfFontBox cell, int width, int height) {
    var pixels = new byte[checked((long)width * height)];
    var bits = file.BitsPerPixel;
    var brightest = (1 << bits) - 1;
    var perByte = 8 / bits;

    for (var index = 0; index < file.Glyphs.Count; ++index) {
      var glyph = file.Glyphs[index];
      var box = glyph.Box;
      var stride = box.Stride(bits);

      for (var y = 0; y < box.Height; ++y) {
        var target = _Target(cell, box, index, y, width);
        for (var x = 0; x < box.Width; ++x, ++target) {
          var shift = 8 - bits - x % perByte * bits;
          pixels[target] = (byte)(((glyph.Bitmap[y * stride + x / perByte] >> shift) & brightest) * 255 / brightest);
        }
      }
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = pixels };
  }

  /// <summary>Which pixel of the sheet a row of a glyph starts at.</summary>
  private static long _Target(BdfFontBox cell, BdfFontBox box, int index, int row, int sheetWidth) {
    var left = index % SheetColumns * cell.Width + box.X - cell.X;
    var top = index / SheetColumns * cell.Height + cell.Y + cell.Height - (box.Y + box.Height);
    return (long)(top + row) * sheetWidth + left;
  }

  /// <summary>Cuts a font out of a glyph sheet.</summary>
  /// <remarks>
  /// The cell is worked out as the PSF writer does it, so that a sheet from there gives the same glyphs. A
  /// picture whose width does not divide by sixteen is no sheet, and becomes a single glyph of its own size.
  /// Every glyph is written as large as its cell, standing on the baseline. A picture does not say which
  /// characters it shows, so the glyphs are numbered from zero in an encoding named font specific.
  /// </remarks>
  public static BdfFontFile FromRawImage(RawImage image) {
    var sheet = PcScreenFontFile.FromRawImage(image);
    var (width, height, bytes) = (sheet.GlyphWidth, sheet.GlyphHeight, sheet.BytesPerGlyph);
    var box = new BdfFontBox(width, height, 0, 0);
    var metrics = new BdfFontMetrics(new(Math.Round(width * 1000.0 / height), 0), new(width, 0));

    var glyphs = new BdfFontGlyph[sheet.GlyphCount];
    for (var index = 0; index < glyphs.Length; ++index)
      glyphs[index] = new() {
        Name = $"char{index}",
        Encoding = index,
        Metrics = metrics,
        Box = box,
        Bitmap = sheet.GlyphData.AsSpan(index * bytes, bytes).ToArray(),
      };

    // At 72 pixels to the inch a point is a pixel, so the size in points is the height.
    return new() {
      FontName = $"-Misc-Sheet-Medium-R-Normal--{height}-{height * 10L}-72-72-C-{width * 10L}-FontSpecific-0",
      PointSize = height,
      ResolutionX = 72,
      ResolutionY = 72,
      BoundingBox = box,
      Properties = [
        new("FONT_ASCENT", $"{height}", false),
        new("FONT_DESCENT", "0", false),
        new("SPACING", "C", true),
        new("CHARSET_REGISTRY", "FontSpecific", true),
        new("CHARSET_ENCODING", "0", true),
      ],
      Glyphs = glyphs,
    };
  }
}
