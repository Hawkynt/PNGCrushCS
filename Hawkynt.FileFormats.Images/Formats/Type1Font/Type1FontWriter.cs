using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.OpenTypeCff;
using FileFormat.TrueType;

namespace FileFormat.Type1Font;

/// <summary>Writes Type 1 fonts: one that was read with its parts as they were, or a new one of outlines, without hints.</summary>
public static class Type1FontWriter {

  private const string _DefaultName = "PNGCrushCS-Type1-Regular";
  private const string _DefaultFamily = "PNGCrushCS Type1";
  private const string _Notdef = ".notdef";

  /// <summary>Hexadecimal digits to a line of a .pfa file.</summary>
  private const int _LineLength = 64;

  /// <summary>What a coordinate that is no whole number is counted in: 1/64 of a font unit.</summary>
  private const int _Fraction = 64;

  /// <summary>The largest number a charstring may state without dividing it before it is used.</summary>
  private const int _MaximumNumber = 32000;

  public static byte[] ToBytes(Type1FontFile file) {
    ArgumentNullException.ThrowIfNull(file);

    var cipher = Type1Cipher.Encrypt(file.Lead, file.PrivateText.Span, Type1Cipher.Eexec);

    // Taken for digits or white space, bytes would be read wrongly; the rules of the format forbid such a beginning.
    if (file.Container != Type1Container.Pfa && (cipher[0] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' || cipher[..4].All(static value => char.IsAsciiHexDigit((char)value))))
      cipher = Type1Cipher.Encrypt(new byte[Type1Cipher.Lead], file.PrivateText.Span, Type1Cipher.Eexec);

    var target = new List<byte>(file.ClearText.Length + cipher.Length * 2 + file.Trailer.Length + 32);
    switch (file.Container) {
      case Type1Container.Pfb:
        _Segment(target, 1, file.ClearText.Span);
        _Segment(target, 2, cipher);
        if (file.Trailer.Length > 0)
          _Segment(target, 1, file.Trailer.Span);
        target.AddRange([0x80, 3]);
        break;

      case Type1Container.Pfa: {
        target.AddRange(file.ClearText.ToArray());
        var digits = Convert.ToHexString(cipher).ToLowerInvariant();
        for (var at = 0; at < digits.Length; at += _LineLength) {
          target.AddRange(Encoding.ASCII.GetBytes(digits.Substring(at, Math.Min(_LineLength, digits.Length - at))));
          target.Add((byte)'\n');
        }

        target.AddRange(file.Trailer.ToArray());
        break;
      }

      case Type1Container.Raw:
        target.AddRange(file.ClearText.ToArray());
        target.AddRange(cipher);
        target.AddRange(file.Trailer.ToArray());
        break;

      default:
        throw new ArgumentOutOfRangeException(nameof(file), $"There is no way of storing a Type 1 font numbered {(int)file.Container}.");
    }

    return target.ToArray();
  }

  /// <summary>Makes a font of outlines, without hints.</summary>
  /// <param name="glyphs">The glyphs, each with a name of its own; a <c>.notdef</c> without outlines is added where there is none.</param>
  /// <param name="unitsPerEm">How many font units there are to the em.</param>
  /// <param name="fontName">The name PostScript is to know the font by.</param>
  /// <param name="familyName">The name of the family.</param>
  /// <param name="encoding">Which glyph stands for which character code from 0 to 255; StandardEncoding where there is none.</param>
  public static Type1FontFile FromGlyphs(IReadOnlyList<Type1Glyph> glyphs, int unitsPerEm = 1000, string? fontName = null, string? familyName = null, IReadOnlyDictionary<int, string>? encoding = null) {
    ArgumentNullException.ThrowIfNull(glyphs);
    if (unitsPerEm is < 16 or > 16384)
      throw new ArgumentOutOfRangeException(nameof(unitsPerEm), "A Type 1 font is written with 16 to 16384 units to the em.");

    var names = new HashSet<string>(StringComparer.Ordinal);
    foreach (var (name, _, contours) in glyphs) {
      // An empty name is one like any other to PostScript, and there are fonts with such a glyph.
      if (name != string.Empty && !_IsName(name))
        throw new ArgumentException($"\"{name}\" is not a name PostScript can write.", nameof(glyphs));
      if (!names.Add(name))
        throw new ArgumentException($"There are two glyphs named {name}.", nameof(glyphs));
      if (contours is null)
        throw new ArgumentException($"Glyph {name} has no contour collection.", nameof(glyphs));
    }

    if (!names.Contains(_Notdef))
      glyphs = [new(_Notdef, unitsPerEm, []), .. glyphs];

    if (fontName is not null && !_IsName(fontName))
      throw new ArgumentException($"\"{fontName}\" is not a name PostScript can write.", nameof(fontName));

    return Type1FontFile.FromParts(
      Type1Container.Pfb,
      _ClearText(glyphs, unitsPerEm, fontName ?? _DefaultName, familyName ?? _DefaultFamily, encoding),
      new byte[Type1Cipher.Lead],
      _PrivateText(glyphs),
      Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(new string('0', _LineLength) + "\n", 8)) + "cleartomark\n")
    );
  }

  /// <summary>Traces a picture into one glyph exactly as the TrueType writer does, its runs of ink as rectangles.</summary>
  internal static Type1FontFile FromRawImage(RawImage image) {
    var traced = TrueTypeWriter.FromRawImage(image);
    var contours = traced.Glyphs[0].Contours
      .Select(static contour => (IReadOnlyList<OpenTypeCffPoint>)contour.Select(static p => new OpenTypeCffPoint(p.X, p.Y, true)).ToArray())
      .ToArray();

    return FromGlyphs([new(_Notdef, traced.UnitsPerEm, contours)], traced.UnitsPerEm);
  }

  private static byte[] _ClearText(IReadOnlyList<Type1Glyph> glyphs, int unitsPerEm, string fontName, string familyName, IReadOnlyDictionary<int, string>? encoding) {
    var points = glyphs.SelectMany(static glyph => glyph.Contours).SelectMany(static contour => contour).ToArray();
    var box = points.Length == 0
      ? "0 0 0 0"
      : string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(points.Min(static p => p.X))} {Math.Floor(points.Min(static p => p.Y))} {Math.Ceiling(points.Max(static p => p.X))} {Math.Ceiling(points.Max(static p => p.Y))}");
    var unit = (1.0 / unitsPerEm).ToString("0.################", CultureInfo.InvariantCulture);
    var family = _String(familyName);

    var text = new StringBuilder();
    text.Append($"%!PS-AdobeFont-1.0: {fontName} 001.000\n");
    text.Append("11 dict begin\n");
    text.Append("/FontInfo 8 dict dup begin\n");
    text.Append("/version (001.000) readonly def\n");
    text.Append($"/FullName {family} readonly def\n");
    text.Append($"/FamilyName {family} readonly def\n");
    text.Append("/Weight (Regular) readonly def\n");
    text.Append("/ItalicAngle 0 def\n");
    text.Append("/isFixedPitch false def\n");
    text.Append("end readonly def\n");
    text.Append($"/FontName /{fontName} def\n");
    if (encoding is null)
      text.Append("/Encoding StandardEncoding def\n");
    else {
      text.Append("/Encoding 256 array\n0 1 255 {1 index exch /.notdef put} for\n");
      foreach (var (code, name) in encoding.OrderBy(static pair => pair.Key)) {
        if ((uint)code > 255)
          throw new ArgumentOutOfRangeException(nameof(encoding), $"A Type 1 font encodes the codes 0 to 255, and not {code}.");
        if (name != string.Empty && !_IsName(name))
          throw new ArgumentException($"\"{name}\" is not a name PostScript can write.", nameof(encoding));
        if (name != _Notdef)
          text.Append(CultureInfo.InvariantCulture, $"dup {code} /{name} put\n");
      }

      text.Append("readonly def\n");
    }

    text.Append("/PaintType 0 def\n/FontType 1 def\n");
    text.Append($"/FontMatrix [{unit} 0 0 {unit} 0 0] readonly def\n");
    text.Append($"/FontBBox {{{box}}} readonly def\n");
    text.Append("currentdict end\ncurrentfile eexec\n");
    return Encoding.ASCII.GetBytes(text.ToString());
  }

  private static byte[] _PrivateText(IReadOnlyList<Type1Glyph> glyphs) {
    var text = new List<byte>();
    void Add(string line) => text.AddRange(Encoding.ASCII.GetBytes(line));
    void AddCharString(string head, ReadOnlySpan<byte> code, string tail) {
      var cipher = Type1Cipher.Encrypt(new byte[Type1Cipher.Lead], code, Type1Cipher.CharString);
      Add(string.Create(CultureInfo.InvariantCulture, $"{head} {cipher.Length} RD "));
      text.AddRange(cipher);
      Add($" {tail}\n");
    }

    Add("dup /Private 8 dict dup begin\n");
    Add("/RD {string currentfile exch readstring pop} executeonly def\n");
    Add("/ND {noaccess def} executeonly def\n");
    Add("/NP {noaccess put} executeonly def\n");
    Add("/BlueValues [] def\n");
    Add("/MinFeature {16 16} def\n");
    Add("/password 5839 def\n");

    // No glyph calls a subroutine, but there are readers that take the array for granted.
    Add("/Subrs 1 array\n");
    AddCharString("dup 0", [11], "NP");
    Add("ND\n");
    Add(string.Create(CultureInfo.InvariantCulture, $"2 index /CharStrings {glyphs.Count} dict dup begin\n"));
    foreach (var glyph in glyphs)
      AddCharString("/" + glyph.Name, _CharString(glyph), "ND");
    Add("end\nend\nreadonly put\nnoaccess put\ndup /FontName get exch definefont pop\nmark currentfile closefile\n");
    return text.ToArray();
  }

  private static byte[] _CharString(Type1Glyph glyph) {
    var code = new List<byte>();
    _Number(code, 0);
    _Number(code, _Fixed(glyph.AdvanceWidth, glyph.Name));
    code.Add(13); // hsbw

    long x = 0, y = 0;
    void Step(OpenTypeCffPoint point) {
      var targetX = _Fixed(point.X, glyph.Name);
      var targetY = _Fixed(point.Y, glyph.Name);
      _Number(code, targetX - x);
      _Number(code, targetY - y);
      x = targetX;
      y = targetY;
    }

    foreach (var contour in glyph.Contours) {
      if (contour is null || contour.Count == 0 || !contour[0].OnCurve)
        throw new ArgumentException($"Glyph {glyph.Name} has a contour that does not start on the curve.");

      Step(contour[0]);
      code.Add(21); // rmoveto
      for (var i = 1; i < contour.Count;) {
        if (contour[i].OnCurve) {
          Step(contour[i++]);
          code.Add(5); // rlineto
          continue;
        }

        if (i + 2 >= contour.Count || contour[i + 1].OnCurve || !contour[i + 2].OnCurve)
          throw new ArgumentException($"Glyph {glyph.Name} has control points that are not a cubic pair before a point on the curve.");

        Step(contour[i++]);
        Step(contour[i++]);
        Step(contour[i++]);
        code.Add(8); // rrcurveto
      }

      code.Add(9); // closepath, which leaves the pen where it is
    }

    code.Add(14); // endchar
    return code.ToArray();
  }

  private static long _Fixed(double value, string glyph) {
    if (!double.IsFinite(value) || Math.Abs(value) > _MaximumNumber)
      throw new ArgumentOutOfRangeException(nameof(value), $"Glyph {glyph} reaches {value.ToString(CultureInfo.InvariantCulture)}, further than a Type 1 charstring goes.");

    return (long)Math.Round(value * _Fraction, MidpointRounding.AwayFromZero);
  }

  /// <summary>Encodes a number of 64ths: as a whole number where it is one, otherwise as a division.</summary>
  private static void _Number(List<byte> code, long value) {
    if (value % _Fraction != 0) {
      _Integer(code, (int)value);
      _Integer(code, _Fraction);
      code.AddRange([12, 12]); // div
      return;
    }

    if (Math.Abs(value) > (long)_MaximumNumber * _Fraction)
      throw new ArgumentOutOfRangeException(nameof(value), $"Two points {Math.Abs(value) / _Fraction} units apart are further from each other than a Type 1 charstring can say.");

    _Integer(code, (int)(value / _Fraction));
  }

  private static void _Integer(List<byte> code, int value) {
    switch (value) {
      case >= -107 and <= 107:
        code.Add((byte)(value + 139));
        break;
      case >= 108 and <= 1131:
        value -= 108;
        code.AddRange([(byte)(247 + (value >> 8)), (byte)value]);
        break;
      case >= -1131 and <= -108:
        value = -value - 108;
        code.AddRange([(byte)(251 + (value >> 8)), (byte)value]);
        break;
      default:
        code.AddRange([255, (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
        break;
    }
  }

  private static void _Segment(List<byte> target, byte type, ReadOnlySpan<byte> data) {
    Span<byte> length = stackalloc byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(length, data.Length);
    target.AddRange([0x80, type]);
    target.AddRange(length.ToArray());
    target.AddRange(data.ToArray());
  }

  /// <summary>A PostScript string; what ASCII cannot say is written by its Latin-1 code, or as a question mark.</summary>
  private static string _String(string text) {
    var result = new StringBuilder("(");
    foreach (var c in text)
      result.Append(c switch {
        '(' or ')' or '\\' => "\\" + c,
        >= ' ' and < (char)127 => c.ToString(),
        <= (char)255 => "\\" + Convert.ToString(c, 8).PadLeft(3, '0'),
        _ => "?",
      });
    return result.Append(')').ToString();
  }

  private static bool _IsName(string? name)
    => name is { Length: > 0 and <= 127 } && name.All(static c => c is > ' ' and < (char)127 and not ('[' or ']' or '(' or ')' or '{' or '}' or '<' or '>' or '/' or '%'));
}
