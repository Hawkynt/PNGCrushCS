using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.OpenTypeCff;

/// <summary>An OpenType font whose outlines are Type 2 charstrings (.otf), drawn as a sheet of its glyphs.</summary>
/// <remarks>
/// Built from Microsoft's OpenType specification (ISO/IEC 14496-22) — <em>Font File Structure</em>,
/// the <c>head</c>, <c>hhea</c>, <c>hmtx</c>, <c>maxp</c>, <c>cmap</c> and <c>name</c> chapters, and
/// the <em>CFF</em> and <em>CFF2</em> chapters — with Adobe's Technical Note #5176 (the Compact Font
/// Format) and #5177 (the Type 2 charstring format) for what lies inside the outline table.
/// <para/>
/// The wrapper is the one a TrueType font has: a version, a count of tables and one sixteen-byte
/// record a table. What tells the two apart is the version, which is the tag <c>OTTO</c> here, and
/// that the outlines are not <c>glyf</c> quadratics but a <c>CFF </c> table — a small font program of
/// its own, with a Top DICT, an INDEX of charstrings, a Private DICT of hints and subroutines, and for a
/// CID-keyed font an array of font DICTs that FDSelect assigns to glyphs — or the variable
/// <c>CFF2</c> table, whose charstrings carry <c>blend</c> operators that move points along the
/// font's design axes.
/// <para/>
/// The charstrings are read by the same reader the PDF renderer uses for its embedded CFF programs,
/// in a strict mode: an INDEX that is cut off or runs backwards, a Private DICT or FDSelect outside the
/// table, a subroutine that is not there or a charstring that cannot be run is a font that is not
/// what it says, and is refused rather than drawn without the part that failed. A CFF2 font is drawn
/// at its default instance, every <c>blend</c> keeping its default value. Hints, hint masks and
/// counter masks are read and do nothing to the outline, which is what they are for at this size;
/// flex is drawn as the two curves it stands for; an <c>endchar</c> with four arguments is the
/// accented character the Type 2 format inherited from Type 1's <c>seac</c>, drawn as its base and
/// accent glyphs, found by StandardEncoding code.
/// <para/>
/// What is drawn is the sheet <see cref="FileFormat.TrueType.TrueTypeFile"/> draws: the first glyphs
/// sixteen to a row, in glyph order, at the same cell size, so a font converted between the two
/// outline languages draws the same sheet. Colour glyphs — <c>COLR</c>/<c>CPAL</c>, <c>CBDT</c>/<c>CBLC</c>,
/// <c>sbix</c> and <c>SVG </c> — are layers drawn over or instead of the outlines by a text renderer
/// that asks for them; the outlines are the font's own description of every glyph, and are what the
/// sheet shows.
/// <para/>
/// Writing produces an unhinted OpenType/CFF font: one name-keyed CFF program without subroutines,
/// with <c>head</c>, <c>hhea</c>, <c>hmtx</c>, <c>maxp</c> (version 0.5), <c>OS/2</c>, <c>cmap</c>,
/// <c>name</c> and <c>post</c> (version 3, the names being in the CFF charset).
/// </remarks>
[FormatMagicBytes([0x4F, 0x54, 0x54, 0x4F])]
[FormatMimeType("font/otf", "application/font-sfnt", "application/vnd.ms-opentype")]
[VerifiedBy(ConformanceOracle.FontTools)]
public readonly record struct OpenTypeCffFile :
  IImageFormatReader<OpenTypeCffFile>, IImageToRawImage<OpenTypeCffFile>,
  IImageFromRawImage<OpenTypeCffFile>, IImageFormatWriter<OpenTypeCffFile>,
  IImageInfoReader<OpenTypeCffFile> {

  /// <summary>The tag an OpenType font with CFF or CFF2 outlines states as its version.</summary>
  public const uint OttoTag = 0x4F54544F;

  static string IImageFormatMetadata<OpenTypeCffFile>.PrimaryExtension => ".otf";
  static string[] IImageFormatMetadata<OpenTypeCffFile>.FileExtensions => [".otf"];
  static OpenTypeCffFile IImageFormatReader<OpenTypeCffFile>.FromSpan(ReadOnlySpan<byte> data) => OpenTypeCffReader.FromSpan(data);
  static byte[] IImageFormatWriter<OpenTypeCffFile>.ToBytes(OpenTypeCffFile file) => OpenTypeCffWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<OpenTypeCffFile>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  static bool? IImageFormatMetadata<OpenTypeCffFile>.MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 4)
      return null;

    var version = ((uint)header[0] << 24) | ((uint)header[1] << 16) | ((uint)header[2] << 8) | header[3];
    return version == OttoTag ? true : null;
  }

  /// <summary>Reads the sheet's size from the table directory and <c>maxp</c> alone, without running a charstring.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    var summary = OpenTypeCffReader.ReadSummary(header);
    if (summary is not { } s)
      return null;

    var (width, height) = FileFormat.TrueType.TrueTypeRenderer.SheetSize(s.GlyphCount);
    return new(width, height, 32, "Rgba32", s.Outlines == OpenTypeCffOutlines.Cff2 ? "CFF2" : "CFF");
  }

  /// <summary>How many units there are to the em, from <c>head</c>.</summary>
  public int UnitsPerEm { get; init; }

  /// <summary>How many glyphs the font holds; <c>maxp</c> and the CharStrings INDEX agree on it.</summary>
  public int GlyphCount { get; init; }

  /// <summary>Each glyph's outline, in font units, with its advance and name.</summary>
  public IReadOnlyList<OpenTypeCffGlyph> Glyphs { get; init; }

  /// <summary>Which table the outlines were read from; a written font is always <see cref="OpenTypeCffOutlines.Cff"/>.</summary>
  public OpenTypeCffOutlines Outlines { get; init; }

  /// <summary>Whether the CFF program was CID-keyed, its glyphs found by CID through FDSelect's font DICTs.</summary>
  public bool IsCidKeyed { get; init; }

  /// <summary>The PostScript name of the font, from the CFF Name INDEX or name ID 6; null where it has none.</summary>
  public string? FontName { get; init; }

  /// <summary>The family name, name ID 1; null where the font has none.</summary>
  public string? FamilyName { get; init; }

  /// <summary>Which glyph each Unicode code point maps to, from the best Unicode <c>cmap</c> subtable; null where there is none.</summary>
  public IReadOnlyDictionary<int, int>? CharacterMap { get; init; }

  public static RawImage ToRawImage(OpenTypeCffFile file) => OpenTypeCffRenderer.Render(file);

  public static OpenTypeCffFile FromRawImage(RawImage image) => OpenTypeCffWriter.FromRawImage(image);
}

/// <summary>Which outline table an OpenType/CFF font keeps its charstrings in.</summary>
public enum OpenTypeCffOutlines {

  /// <summary>The <c>CFF </c> table: Compact Font Format version 1.</summary>
  Cff,

  /// <summary>The <c>CFF2</c> table: version 2, with variations; read at its default instance.</summary>
  Cff2,
}

/// <summary>One point of a cubic outline, and whether the curve passes through it.</summary>
/// <param name="X">Where it is across, in font units.</param>
/// <param name="Y">Where it is up, in font units.</param>
/// <param name="OnCurve">
/// Whether the outline passes through it. Points that are off the curve come in pairs, the two
/// control points of the cubic Bézier to the on-curve point after them; two on-curve points in a row
/// are a straight line.
/// </param>
public readonly record struct OpenTypeCffPoint(double X, double Y, bool OnCurve);

/// <summary>One glyph: its closed contours, its advance and its name.</summary>
/// <param name="Contours">Each contour's points, starting on the curve; the contour closes back to its first point.</param>
/// <param name="AdvanceWidth">How far the glyph advances the pen, in font units, from <c>hmtx</c>.</param>
/// <param name="Name">The glyph's name from the CFF charset, or null for a CID-keyed or CFF2 font.</param>
public readonly record struct OpenTypeCffGlyph(IReadOnlyList<IReadOnlyList<OpenTypeCffPoint>> Contours, int AdvanceWidth, string? Name = null);
