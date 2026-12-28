using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.OpenTypeCff;
using FileFormat.Pdf.Fonts;
using FileFormat.TrueType;

namespace FileFormat.Type1Font;

/// <summary>An Adobe Type 1 font (.pfb, .pfa), drawn as a sheet of its glyphs.</summary>
/// <remarks>
/// Built from the <em>Adobe Type 1 Font Format</em> and, for multiple master fonts, Adobe's Technical Note #5015.
/// <para/>
/// A font is a PostScript program in three parts. The first is clear text: names, encoding, matrix. The second,
/// behind the word <c>eexec</c>, is encrypted and holds hints, subroutines and one charstring for each glyph, which
/// are encrypted a second time. The third is 512 zeros and the word <c>cleartomark</c>. A .pfb file puts a type and
/// a length in front of each part, a .pfa file writes the encrypted one in hexadecimal digits, and many Unix systems
/// have the bare program under the name of .t1.
/// <para/>
/// The parts are kept as they are, so that a font that is written again has its hints, comments and private
/// entries still; glyphs are read out of them by the parser the PDF renderer has for embedded fonts, in a strict
/// mode that refuses what it cannot run. A multiple master font is drawn as the instance its <c>WeightVector</c>
/// describes.
/// <para/>
/// What is drawn is the sheet <see cref="OpenTypeCffFile"/> draws: the first 256 glyphs, sixteen to a row, in stored
/// order, except that <c>.notdef</c> comes first wherever it is stored.
/// </remarks>
[FormatDetectionPriority(50)]
[FormatMimeType("application/x-font-type1", "application/x-font-pfb", "application/x-font-pfa")]
[VerifiedBy(ConformanceOracle.FontTools)]
public sealed record Type1FontFile
  : IImageFormatReader<Type1FontFile>, IImageToRawImage<Type1FontFile>,
    IImageFromRawImage<Type1FontFile>, IImageFormatWriter<Type1FontFile>, IImageInfoReader<Type1FontFile> {

  /// <summary>How many numbers and operators the charstrings of one font may run together.</summary>
  private const int _MaximumSteps = 1 << 22;

  static string IImageFormatMetadata<Type1FontFile>.PrimaryExtension => ".pfb";
  static string[] IImageFormatMetadata<Type1FontFile>.FileExtensions => [".pfb", ".pfa"];
  static Type1FontFile IImageFormatReader<Type1FontFile>.FromSpan(ReadOnlySpan<byte> data) => Type1FontReader.FromSpan(data);
  static byte[] IImageFormatWriter<Type1FontFile>.ToBytes(Type1FontFile file) => Type1FontWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<Type1FontFile>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  static bool? IImageFormatMetadata<Type1FontFile>.MatchesSignature(ReadOnlySpan<byte> header) => Type1FontReader.IsFont(header) ? true : null;

  private readonly byte[] _clearText, _privateText, _lead, _trailer;

  private Type1FontFile(byte[] clearText, byte[] lead, byte[] privateText, byte[] trailer, Type1FontProgram program, Type1Glyph[] glyphs) {
    this._clearText = clearText;
    this._lead = lead;
    this._privateText = privateText;
    this._trailer = trailer;
    this.FontMatrix = program.FontMatrix;
    this.WeightVector = program.WeightVector;
    this.Encoding = program.BuiltInEncoding!;
    this.Glyphs = glyphs;
    this.FontName = Type1Text.NameOf(clearText, "FontName");
    this.FamilyName = Type1Text.StringOf(clearText, "FamilyName");
  }

  /// <summary>How the encrypted part is stored; may be changed to write the font in another way.</summary>
  public Type1Container Container { get; init; }

  /// <summary>The first part of the program, up to and with <c>eexec</c> and the white space behind it.</summary>
  public ReadOnlyMemory<byte> ClearText => this._clearText;

  /// <summary>The second part, decrypted, without the four bytes in front of it; its charstrings are still encrypted.</summary>
  public ReadOnlyMemory<byte> PrivateText => this._privateText;

  /// <summary>The third part, from its zeros to the end of the file; empty where the file ends before it.</summary>
  public ReadOnlyMemory<byte> Trailer => this._trailer;

  /// <summary>The four bytes the encryption of the second part begins with, which mean nothing.</summary>
  internal ReadOnlySpan<byte> Lead => this._lead;

  /// <summary>The name PostScript knows the font by; null where it has none.</summary>
  public string? FontName { get; }

  /// <summary>The name of the family the font belongs to; null where it has none.</summary>
  public string? FamilyName { get; }

  /// <summary>The six numbers that turn font units into ems, 0.001 0 0 0.001 0 0 in nearly every font.</summary>
  public IReadOnlyList<double> FontMatrix { get; }

  /// <summary>What each master design of a multiple master font weighs; empty for any other font.</summary>
  public IReadOnlyList<double> WeightVector { get; }

  /// <summary>Which glyph name stands for which character code, from 0 to 255.</summary>
  public IReadOnlyDictionary<int, string> Encoding { get; }

  /// <summary>The glyphs, <c>.notdef</c> first and then in stored order.</summary>
  public IReadOnlyList<Type1Glyph> Glyphs { get; }

  /// <summary>Puts a font together from its three parts.</summary>
  /// <exception cref="InvalidDataException">The parts are not a whole Type 1 font.</exception>
  internal static Type1FontFile FromParts(Type1Container container, byte[] clearText, byte[] lead, byte[] privateText, byte[] trailer) {
    var program = Type1FontProgram.ParseStrict(clearText, privateText);
    var matrix = program.FontMatrix;
    if (matrix.Any(static value => !double.IsFinite(value)) || Math.Abs(matrix[0] * matrix[3] - matrix[1] * matrix[2]) < 1e-12)
      throw new InvalidDataException($"A font matrix of [{string.Join(' ', matrix)}] leaves nothing of a glyph.");

    var first = program.HasNotdef ? 0 : 1;
    if (program.GlyphCount == first)
      throw new InvalidDataException("A Type 1 font without a single glyph has nothing to draw.");

    var glyphs = new Type1Glyph[program.GlyphCount - first];
    var steps = 0;
    for (var i = 0; i < glyphs.Length; ++i) {
      var name = program.GlyphName(first + i)!;
      try {
        var (outline, width, taken) = program.FontUnitGlyph(first + i);
        steps += taken;
        glyphs[i] = new(name, width, OpenTypeCffReader.Contours(outline));
      } catch (InvalidDataException ex) {
        throw new InvalidDataException($"Glyph {name} cannot be drawn: {ex.Message}", ex);
      }

      if (steps > _MaximumSteps)
        throw new InvalidDataException("The charstrings of this Type 1 font run without an end in sight.");
    }

    return new(clearText, lead, privateText, trailer, program, glyphs) { Container = container };
  }

  /// <summary>Reads the sheet's size, for which the glyphs have to be counted in the encrypted part.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (width, height) = TrueTypeRenderer.SheetSize(Type1FontReader.CountGlyphs(header));
      return new(width, height, 32, "Rgba32", "Type 1");
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(Type1FontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return Type1FontRenderer.Render(file);
  }

  /// <summary>A font whose one glyph is the picture as the TrueType writer traces it.</summary>
  public static Type1FontFile FromRawImage(RawImage image) => Type1FontWriter.FromRawImage(image);
}
