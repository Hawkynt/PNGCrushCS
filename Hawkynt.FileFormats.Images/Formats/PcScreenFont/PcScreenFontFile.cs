using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.PcScreenFont;

/// <summary>A Linux console font (.psf, .psfu), drawn as a sheet of its glyphs.</summary>
/// <remarks>
/// Built from Andries Brouwer's <em>The PSF font file formats</em>, with Deark's <c>psf.c</c> (MIT)
/// for what a reader does with it.
/// <para/>
/// There are two versions that share nothing but their purpose. Version 1 opens with <c>36 04</c>, a
/// mode byte and a height: 256 or 512 glyphs, always eight pixels wide. Version 2 opens with
/// <c>72 B5 4A 86</c> and seven little-endian words, so that a glyph may be any size and there may be
/// any number of them. Either way the glyphs follow one after the other, each row starting on a fresh
/// byte with the leftmost pixel in the top bit.
/// <para/>
/// After the glyphs there may be a table naming the characters each one stands for: single code points
/// first, then sequences of several that the glyph draws together. It says nothing about how a glyph
/// looks, so the sheet ignores it, but it is read, checked and written back.
/// <para/>
/// What is drawn is the sheet the TrueType reader draws: sixteen glyphs to a row in the order they are
/// stored, with nothing between them. A font of fewer than sixteen is a single row as wide as it needs.
/// A set bit is the lit pixel, white on black, as the console shows it.
/// <para/>
/// These fonts are nearly always kept under gzip. The wrapper is taken off on reading and put back on
/// writing.
/// </remarks>
[FormatDetectionPriority(900)]
[FormatMimeType("application/x-font-linux-psf", "font/x-linux-psf")]
public readonly record struct PcScreenFontFile
  : IImageFormatReader<PcScreenFontFile>, IImageToRawImage<PcScreenFontFile>,
    IImageFromRawImage<PcScreenFontFile>, IImageFormatWriter<PcScreenFontFile>,
    IImageInfoReader<PcScreenFontFile> {

  /// <summary>How many glyphs there are to a row of the sheet.</summary>
  public const int SheetColumns = 16;

  /// <summary>How wide every glyph of a version 1 font is.</summary>
  public const int Version1GlyphWidth = 8;

  private static readonly byte[] _Palette = [0, 0, 0, 255, 255, 255];

  static string IImageFormatMetadata<PcScreenFontFile>.PrimaryExtension => ".psf";
  static string[] IImageFormatMetadata<PcScreenFontFile>.FileExtensions => [".psf", ".psfu", ".psf.gz", ".psfu.gz"];
  static PcScreenFontFile IImageFormatReader<PcScreenFontFile>.FromSpan(ReadOnlySpan<byte> data) => PcScreenFontReader.FromSpan(data);
  static byte[] IImageFormatWriter<PcScreenFontFile>.ToBytes(PcScreenFontFile file) => PcScreenFontWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<PcScreenFontFile>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  /// <summary>Whether these bytes open a console font, looking under gzip where there is one.</summary>
  /// <remarks>
  /// Version 1 has only two bytes of signature, so its mode and height have to make sense as well. A
  /// header cut off before gzip yields anything leaves the question open.
  /// </remarks>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (!PcScreenFontReader.IsGzip(header))
      return PcScreenFontHeader.TryParse(header, out _);

    var start = PcScreenFontReader.PeekGzip(header);
    return start.Length < PcScreenFontHeader.Version1Size ? null : PcScreenFontHeader.TryParse(start, out _);
  }

  /// <summary>Which version of the format this is: 1 or 2.</summary>
  public int Version { get; init; }

  /// <summary>How wide every glyph is, in pixels. Always 8 in version 1.</summary>
  public int GlyphWidth { get; init; }

  /// <summary>How tall every glyph is, in pixels.</summary>
  public int GlyphHeight { get; init; }

  /// <summary>How many glyphs the font holds. Always 256 or 512 in version 1.</summary>
  public int GlyphCount { get; init; }

  /// <summary>The glyphs one after the other, each row starting on a fresh byte, leftmost pixel in the top bit.</summary>
  public byte[] GlyphData { get; init; }

  /// <summary>What a version 2 header holds past the fields this reader knows; normally empty.</summary>
  public byte[]? HeaderExtension { get; init; }

  /// <summary>Which characters each glyph stands for, one entry a glyph, or <c>null</c> without a table.</summary>
  public IReadOnlyList<PcScreenFontCharacters>? UnicodeTable { get; init; }

  /// <summary>The mode byte of version 1 or the flags of version 2, as the file states them.</summary>
  /// <remarks>
  /// Writing sets the bits for the number of glyphs and for a Unicode table from the font itself and
  /// keeps the others, so this only has to be set to preserve what a file said.
  /// </remarks>
  public uint Flags { get; init; }

  /// <summary>Whatever follows the font in the file; normally empty.</summary>
  public byte[]? TrailingData { get; init; }

  /// <summary>Whether the font is kept under gzip.</summary>
  public bool IsCompressed { get; init; }

  /// <summary>How many bytes one glyph takes.</summary>
  public int BytesPerGlyph => checked(BilevelRows.Stride(this.GlyphWidth) * this.GlyphHeight);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    var compressed = PcScreenFontReader.IsGzip(header);
    ReadOnlySpan<byte> start = compressed ? PcScreenFontReader.PeekGzip(header) : header;
    if (!PcScreenFontHeader.TryParse(start, out var parsed))
      return null;

    var (width, height) = parsed.SheetSize;
    return new ImageInfo(width, height, 1, "Indexed", compressed ? "GZip" : "None");
  }

  /// <summary>Draws the glyph sheet, black at index zero and white at index one.</summary>
  public static RawImage ToRawImage(PcScreenFontFile file) {
    var (width, height) = PcScreenFontHeader.Sheet(file.GlyphWidth, file.GlyphHeight, file.GlyphCount);
    var pixels = new byte[((long)width * height + 7) / 8];
    var stride = BilevelRows.Stride(file.GlyphWidth);
    var glyphs = file.GlyphData;

    for (int glyph = 0, source = 0; glyph < file.GlyphCount; ++glyph) {
      var left = glyph % SheetColumns * file.GlyphWidth;
      var top = glyph / SheetColumns * file.GlyphHeight;

      for (var y = 0; y < file.GlyphHeight; ++y, source += stride) {
        var target = (long)(top + y) * width + left;
        for (var x = 0; x < file.GlyphWidth; ++x, ++target)
          if ((glyphs[source + (x >> 3)] & (0x80 >> (x & 7))) != 0)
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

  /// <summary>Cuts a version 2 font without a Unicode table out of a glyph sheet.</summary>
  /// <remarks>
  /// A picture says nothing about where one glyph ends and the next begins, so the cell is worked out:
  /// a sixteenth of the width, and the height that leaves a font the console can load — 256 or 512
  /// glyphs — or failing that the one nearest twice the width. A picture whose width does not divide
  /// by sixteen is no sheet, and becomes a single glyph of its own size. Whatever is chosen, the sheet
  /// drawn from the font is the picture again, with its bright half lit.
  /// </remarks>
  public static PcScreenFontFile FromRawImage(RawImage image) => Cut(image, int.MaxValue);

  /// <summary>As <see cref="FromRawImage"/>, for a font that has no room for more than some rows of glyphs.</summary>
  internal static PcScreenFontFile Cut(RawImage image, int mostRows) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A font needs a picture of at least one pixel.", nameof(image));

    var isSheet = image.Width % SheetColumns == 0;
    var cellWidth = isSheet ? image.Width / SheetColumns : image.Width;
    var cellHeight = isSheet ? _CellHeight(cellWidth, image.Height, mostRows) : image.Height;
    var count = isSheet ? checked(image.Height / cellHeight * SheetColumns) : 1;

    var lit = GlyphSheet.Sample(image, image.Width, image.Height);
    var stride = BilevelRows.Stride(cellWidth);
    var glyphs = new byte[checked(stride * cellHeight * count)];

    for (int glyph = 0, target = 0; glyph < count; ++glyph) {
      var left = glyph % SheetColumns * cellWidth;
      var top = glyph / SheetColumns * cellHeight;

      for (var y = 0; y < cellHeight; ++y, target += stride) {
        var source = (top + y) * image.Width + left;
        for (var x = 0; x < cellWidth; ++x)
          if (lit[source + x])
            glyphs[target + (x >> 3)] |= (byte)(0x80 >> (x & 7));
      }
    }

    return new() {
      Version = 2,
      GlyphWidth = cellWidth,
      GlyphHeight = cellHeight,
      GlyphCount = count,
      GlyphData = glyphs,
    };
  }

  private static int _CellHeight(int cellWidth, int sheetHeight, int mostRows) {
    var best = sheetHeight;
    var bestLoads = false;
    var bestError = double.MaxValue;

    for (var rows = 1; rows <= Math.Min(sheetHeight, mostRows); ++rows) {
      if (sheetHeight % rows != 0)
        continue;

      var height = sheetHeight / rows;
      var loads = rows is 16 or 32;
      var error = Math.Abs(Math.Log(height / (2.0 * cellWidth)));
      if (loads == bestLoads ? error >= bestError : bestLoads)
        continue;

      (best, bestLoads, bestError) = (height, loads, error);
    }

    return best;
  }
}

/// <summary>The characters one glyph stands for.</summary>
/// <param name="CodePoints">Single characters, any of which the glyph draws.</param>
/// <param name="Sequences">Runs of characters the glyph draws together, such as a letter and its accent.</param>
public readonly record struct PcScreenFontCharacters(
  IReadOnlyList<int> CodePoints,
  IReadOnlyList<IReadOnlyList<int>> Sequences);
