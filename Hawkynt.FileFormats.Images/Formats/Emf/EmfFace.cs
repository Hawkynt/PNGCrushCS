using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core.Vector;
using FileFormat.Pdf.Fonts;
using FileFormat.Pdf.Fonts.Data;

namespace FileFormat.Emf;

/// <summary>The faces a metafile asked for, each read once.</summary>
internal sealed class EmfFaces {

  private readonly Dictionary<string, EmfFace> _faces = [];
  private TrueTypeFontProgram? _symbols;

  /// <summary>The bundled face nearest to the one asked for.</summary>
  /// <param name="family">The name the file gives.</param>
  /// <param name="bold">Whether it is to be bold.</param>
  /// <param name="italic">Whether it is to be slanted.</param>
  /// <param name="kind">What GDI adds about the family: 0x10 has serifs, 0x30 is of one width.</param>
  public EmfFace Find(string family, bool bold, bool italic, int kind = 0) {
    var name = family.ToLowerInvariant();
    var isSymbol = name is "symbol" or "standard symbols l" or "standard symbols ps";
    var stem = isSymbol ? "Symbol"
      : _Has(name, "courier", "consol", "mono", "terminal", "fixed", "typewriter", "menlo", "lucida console") ? "Courier"
      : _Has(name, "sans", "arial", "helvetica", "verdana", "tahoma", "calibri", "segoe") ? "Helvetica"
      : _Has(name, "times", "roman", "serif", "georgia", "garamond", "cambria", "palatino", "bookman", "century", "antiqua", "minion", "song", "mincho", "ming") ? "Times"
      : (kind & 0xF0) switch { 0x10 => "Times", 0x30 => "Courier", _ => "Helvetica" };

    var full = stem switch {
      "Symbol" => stem,
      "Times" => stem + (bold ? italic ? "-BoldItalic" : "-Bold" : italic ? "-Italic" : "-Roman"),
      _ => stem + (bold ? italic ? "-BoldOblique" : "-Bold" : italic ? "-Oblique" : "")
    };
    if (this._faces.TryGetValue(full, out var face))
      return face;

    this._symbols ??= _Read("Symbol");
    return this._faces[full] = isSymbol ? new(this._symbols, this._symbols, true, _Measures(stem)) : new(_Read(full), this._symbols, false, _Measures(stem));
  }

  /// <summary>Ascent, descent, distance of lines and mean width of a letter, as Arial, Times New Roman and Courier New have them.</summary>
  private static (double, double, double, double) _Measures(string stem) => stem switch {
    "Times" => (0.891, 0.216, 1.149, 0.401),
    "Courier" => (0.833, 0.300, 1.133, 0.6),
    _ => (0.905, 0.212, 1.149, 0.441)
  };

  private static bool _Has(string name, params ReadOnlySpan<string> parts) {
    foreach (var part in parts)
      if (name.Contains(part, StringComparison.Ordinal))
        return true;

    return false;
  }

  private static TrueTypeFontProgram _Read(string name)
    => TrueTypeFontProgram.Parse(SubstituteFonts.TrueTypeFor(name) ?? throw new InvalidDataException($"There is no face to stand for {name}."));
}

/// <summary>One face, measured in ems.</summary>
/// <param name="program">The outlines.</param>
/// <param name="symbols">Where characters the face lacks are looked for.</param>
/// <param name="isSymbol">Whether codes are positions of the Symbol encoding rather than characters.</param>
/// <param name="measures">What the face's lines and letters measure.</param>
internal sealed class EmfFace(TrueTypeFontProgram program, TrueTypeFontProgram symbols, bool isSymbol, (double Ascent, double Descent, double LineHeight, double MeanWidth) measures) {

  private static readonly string?[] _SymbolNames = PdfEncodings.ByName("SymbolSetEncoding")!;

  /// <summary>How far the face reaches above the baseline.</summary>
  public double Ascent => measures.Ascent;

  /// <summary>How far it reaches below.</summary>
  public double Descent => measures.Descent;

  /// <summary>From one baseline to the next.</summary>
  public double LineHeight => measures.LineHeight;

  /// <summary>How wide a letter is on the whole.</summary>
  public double MeanWidth => measures.MeanWidth;

  /// <summary>Where the line under text lies, how thick it is, and where the one through it lies.</summary>
  public const double Underline = 0.106, LineWidth = 0.073, StrikeOut = -0.259;

  /// <summary>Whether the face has a character of its own.</summary>
  public bool Knows(int code) => _Lookup(program, code) > 0;

  /// <summary>How wide a character is.</summary>
  public double Advance(int code) {
    var (font, glyph) = this._Find(code);
    return _Known(font.AdvanceWidth(glyph));
  }

  /// <summary>How much farther apart than their widths say two characters stand.</summary>
  public double Kerning(int left, int right) {
    var (font, first) = this._Find(left);
    var (other, second) = this._Find(right);
    return ReferenceEquals(font, other) ? font.Kerning(first, second) : 0;
  }

  /// <summary>Adds a character's shape, with the origin on the baseline and y pointing down.</summary>
  public void Draw(EmfPath target, int code, Matrix2D place) {
    var (font, glyph) = this._Find(code);
    _Draw(font, glyph, target, place);
  }

  /// <summary>How wide the glyph of that number is.</summary>
  public double GlyphAdvance(int glyph) => _Known(program.AdvanceWidth(glyph));

  /// <summary>Adds the glyph of that number.</summary>
  public void DrawGlyph(EmfPath target, int glyph, Matrix2D place) => _Draw(program, glyph, target, place);

  private static double _Known(double advance) => double.IsFinite(advance) ? advance : 0.5;

  private (TrueTypeFontProgram Font, int Glyph) _Find(int code) {
    if (isSymbol) {
      // The codes of a symbol font are also written as private characters from U+F000 on.
      var position = code is >= 0xF000 and <= 0xF0FF ? code - 0xF000 : code;
      if (position < 256 && _SymbolNames[position] is { } name)
        code = GlyphList.UnicodeOf(name);
    }

    foreach (var font in (ReadOnlySpan<TrueTypeFontProgram>)[program, symbols])
      if (_Lookup(font, code) is > 0 and var glyph)
        return (font, glyph);

    return (program, 0);
  }

  private static int _Lookup(TrueTypeFontProgram font, int code) {
    var glyph = font.CmapLookup(3, 10, code);
    if (glyph <= 0 && code <= 0xFFFF)
      glyph = font.CmapLookup(3, 1, code);
    return glyph > 0 ? glyph : font.CmapLookup(0, 3, code);
  }

  private static void _Draw(TrueTypeFontProgram font, int glyph, EmfPath target, Matrix2D place) {
    if (font.Outline(glyph) is not { } outline)
      return;

    var at = 0;
    foreach (var verb in outline.Verbs)
      switch (verb) {
        case GlyphVerb.MoveTo:
          target.MoveTo(Next());
          break;
        case GlyphVerb.LineTo:
          target.LineTo(Next());
          break;
        case GlyphVerb.CurveTo:
          target.CurveTo(Next(), Next(), Next());
          break;
        default:
          target.Close();
          break;
      }

    return;

    (double X, double Y) Next() {
      var (x, y) = (outline.Points[at], -outline.Points[at + 1]);
      at += 2;
      return place.Apply(x, y);
    }
  }

  /// <summary>The characters of a text, with those written as two halves put together.</summary>
  public static int[] Codes(string text) {
    var codes = new List<int>(text.Length);
    foreach (var rune in text.EnumerateRunes())
      codes.Add(rune.Value);

    return [.. codes];
  }
}
