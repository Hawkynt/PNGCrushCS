using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.BdfFont;
using FileFormat.Core;
using FileFormat.PcScreenFont;

namespace FileFormat.PcfFont;

/// <summary>A font in X11's Portable Compiled Format (.pcf), drawn as a sheet of its glyphs.</summary>
/// <remarks>
/// Built from libXfont's <c>pcfread.c</c> and <c>bdftopcf</c>'s <c>pcfwrite.c</c> (both under MIT-style licences), with FreeType's
/// <c>pcfread.c</c> (likewise) for what readers make of files that stray from them.
/// <para/>
/// This is what <c>bdftopcf</c> compiles a BDF font to. It opens with <c>01 'fcp'</c> and a table of contents;
/// the tables hold the properties, the measures of the glyphs, their bitmaps, their names and which character
/// is which glyph. Each states its own byte order, and the bitmaps also in which order the pixels of a byte
/// come and how far a row is filled up, since a font is stored the way the display wants it.
/// <para/>
/// What is drawn is the sheet the BDF reader draws: sixteen glyphs to a row in stored order, white on black,
/// each where its measures put it. The format does not keep the font box of a BDF font, so a cell is the
/// smallest box all glyphs fit in.
/// <para/>
/// X11 fonts are nearly always kept under gzip. The wrapper is taken off on reading and put back on writing.
/// </remarks>
[FormatDetectionPriority(900)]
[FormatMimeType("application/x-font-pcf")]
public sealed record PcfFontFile
  : IImageFormatReader<PcfFontFile>, IImageToRawImage<PcfFontFile>,
    IImageFromRawImage<PcfFontFile>, IImageFormatWriter<PcfFontFile>,
    IImageInfoReader<PcfFontFile> {

  /// <summary>How many glyphs there are to a row of the sheet.</summary>
  public const int SheetColumns = PcScreenFontFile.SheetColumns;

  /// <summary>How much of a font under gzip is looked at for its measures; the largest font known needs less.</summary>
  private const int _InfoSize = 1 << 20;

  static string IImageFormatMetadata<PcfFontFile>.PrimaryExtension => ".pcf";
  static string[] IImageFormatMetadata<PcfFontFile>.FileExtensions => [".pcf", ".pcf.gz"];
  static PcfFontFile IImageFormatReader<PcfFontFile>.FromSpan(ReadOnlySpan<byte> data) => PcfFontReader.FromSpan(data);
  static byte[] IImageFormatWriter<PcfFontFile>.ToBytes(PcfFontFile file) => PcfFontWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<PcfFontFile>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  /// <summary>Whether these bytes open a PCF font, looking under gzip where there is one.</summary>
  /// <remarks>A header cut off before gzip yields anything leaves the question open.</remarks>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var magic = PcfFontReader.Magic;
    if (!PcScreenFontReader.IsGzip(header))
      return header.StartsWith(magic);

    ReadOnlySpan<byte> start = PcScreenFontReader.PeekGzip(header, magic.Length);
    return start.Length < magic.Length ? null : start.SequenceEqual(magic);
  }

  /// <summary>How the file orders its bytes and pixels. The bitmaps here are always leftmost pixel first.</summary>
  public PcfFontLayout Layout { get; init; } = PcfFontLayout.Default;

  /// <summary>The property list.</summary>
  public IReadOnlyList<BdfFontProperty> Properties { get; init; } = [];

  /// <summary>How far lines of text reach above the baseline.</summary>
  public int Ascent { get; init; }

  /// <summary>How far lines of text reach below the baseline.</summary>
  public int Descent { get; init; }

  /// <summary>The character shown for those the font does not have.</summary>
  public ushort DefaultCharacter { get; init; }

  /// <summary>Which characters the font has, in the order of their codes.</summary>
  public IReadOnlyList<PcfFontCharacter> Characters { get; init; } = [];

  /// <summary>The glyphs in stored order.</summary>
  public IReadOnlyList<PcfFontGlyph> Glyphs { get; init; } = [];

  /// <summary>Whether the font is kept under gzip.</summary>
  public bool IsCompressed { get; init; }

  /// <summary>The box of one cell of the sheet: the smallest all glyphs fit in.</summary>
  public BdfFontBox Cell => CellOf(this.Glyphs);

  internal static BdfFontBox CellOf(IReadOnlyList<PcfFontGlyph> glyphs) {
    var cell = default(BdfFontBox);
    foreach (var glyph in glyphs)
      cell = BdfFontFile.Union(cell, glyph.Box);

    return cell;
  }

  /// <remarks>The measures come before the bitmaps, so the start of a file is enough if it reaches past them.</remarks>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    var compressed = PcScreenFontReader.IsGzip(header);
    ReadOnlySpan<byte> start = compressed ? PcScreenFontReader.PeekGzip(header, _InfoSize) : header;
    if (!start.StartsWith(PcfFontReader.Magic))
      return null;

    try {
      var glyphs = PcfFontReader.ReadMetrics(start);
      var cell = CellOf(glyphs);
      if (cell.IsEmpty)
        return null;

      var (width, height) = PcScreenFontHeader.Sheet(cell.Width, cell.Height, glyphs.Length);
      return new ImageInfo(width, height, 1, "Indexed", compressed ? "GZip" : "None");
    } catch (Exception failure) when (failure is InvalidDataException or OverflowException) {
      return null;
    }
  }

  /// <summary>Draws the glyph sheet, white on black.</summary>
  public static RawImage ToRawImage(PcfFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return BdfFontFile.ToRawImage(new() {
      Glyphs = [.. file.Glyphs.Select(glyph => new BdfFontGlyph { Box = glyph.Box, Bitmap = glyph.Bitmap })],
    });
  }

  /// <summary>Cuts a font out of a glyph sheet.</summary>
  /// <remarks>
  /// This is the font the BDF writer makes of the picture, compiled as <c>bdftopcf</c> compiles it. Characters
  /// have sixteen bits, so of a sheet with more than 65535 glyphs the last ones stand for none.
  /// </remarks>
  public static PcfFontFile FromRawImage(RawImage image) {
    var source = BdfFontFile.FromRawImage(image);
    var box = source.BoundingBox;
    if (box.Width > short.MaxValue || box.Height > short.MaxValue)
      throw new ArgumentException($"A PCF font measures glyphs in 16 bits, which is not enough for {box.Width}x{box.Height}.", nameof(image));

    var glyphs = new PcfFontGlyph[source.Glyphs.Count];
    for (var index = 0; index < glyphs.Length; ++index) {
      var glyph = source.Glyphs[index];
      glyphs[index] = new() {
        Name = glyph.Name,
        ScalableWidth = (int)glyph.Metrics.ScalableWidth!.Value.X,
        Advance = (short)box.Width,
        Box = glyph.Box,
        Bitmap = glyph.Bitmap,
      };
    }

    // The ascent and descent have a place of their own, and what a BDF font states outside its properties
    // joins them, along with a few measures: the lowest glyph stands for the height of an x.
    var properties = source.Properties!.Where(property => property.Name is not ("FONT_ASCENT" or "FONT_DESCENT")).ToList();
    void Add(string name, int value) => properties.Add(new(name, value.ToString(CultureInfo.InvariantCulture), false));

    Add("POINT_SIZE", (int)(source.PointSize * 10));
    properties.Add(new("FONT", source.FontName, true));
    Add("WEIGHT", 10);
    Add("RESOLUTION", (int)(source.ResolutionX * 100 / 72.27));
    Add("RESOLUTION_X", source.ResolutionX);
    Add("RESOLUTION_Y", source.ResolutionY);
    Add("X_HEIGHT", glyphs.Take(PcfFontTable.NoGlyph).Min(glyph => PcfFontBounds.InkOf(glyph).Ascent));
    Add("QUAD_WIDTH", box.Width);

    return new() {
      Properties = properties,
      Ascent = box.Height,
      Characters = [.. Enumerable.Range(0, Math.Min(glyphs.Length, PcfFontTable.NoGlyph)).Select(i => new PcfFontCharacter((ushort)i, i))],
      Glyphs = glyphs,
    };
  }
}
