using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Pdf.Fonts;
using FileFormat.TrueType;

namespace FileFormat.OpenTypeCff;

/// <summary>Writes the outline model as an unhinted OpenType font with a CFF table.</summary>
/// <remarks>
/// The sfnt wrapper and every table but the outline one are the TrueType writer's, shared: an
/// OpenType/CFF font differs from a TrueType one in its version tag, a <c>maxp</c> of version 0.5
/// (which counts glyphs and nothing else, the rest being glyf statistics) and a <c>head</c> whose
/// loca format means nothing. The <c>CFF </c> table follows Adobe's Technical Note #5176: a header,
/// a Name INDEX of the PostScript name, one Top DICT, a String INDEX of the names the standard strings
/// lack, an empty Global Subr INDEX, a format 0 charset, the CharStrings INDEX and a Private DICT.
/// Every offset in the Top DICT is written as a five-byte integer, so the DICT's length is known
/// before the offsets are.
/// <para/>
/// Each glyph is one Type 2 charstring (Technical Note #5177) with no hints and no subroutines: its
/// width against a nominalWidthX of zero, an <c>rmoveto</c> to the start of each contour, an
/// <c>rlineto</c> for each straight segment, an <c>rrcurveto</c> for each cubic one, and
/// <c>endchar</c>. Coordinates are written as integers where they are whole and as 16.16 fixed-point
/// numbers where they are not, the deltas taken between the fixed-point positions so no rounding
/// accumulates along a contour.
/// <para/>
/// A font read from a CID-keyed or CFF2 table is written name-keyed CFF: the outlines are the same
/// outlines, the CFF2 ones at the default instance they were read at, and the variations, which the
/// model does not keep, are not invented.
/// </remarks>
public static class OpenTypeCffWriter {

  private const int _MaximumGlyphs = ushort.MaxValue;
  private const int _PrivateUseStart = 0xE000;
  private const int _PrivateUseEnd = 0xF8FF;
  private const string _DefaultFamily = "PNGCrushCS OpenType";
  private const string _DefaultPostScriptName = "PNGCrushCS-OpenType-Regular";

  public static byte[] ToBytes(OpenTypeCffFile file) {
    if (file.UnitsPerEm is < 16 or > 16384)
      throw new ArgumentOutOfRangeException(nameof(file), "OpenType unitsPerEm must be in the range 16..16384.");
    if (file.Glyphs is null)
      throw new ArgumentException("An OpenType font needs a glyph collection.", nameof(file));
    if (file.Glyphs.Count is < 1 or > _MaximumGlyphs)
      throw new ArgumentOutOfRangeException(nameof(file), $"An OpenType font must contain 1..{_MaximumGlyphs} glyphs.");
    if (file.GlyphCount != file.Glyphs.Count)
      throw new ArgumentException("OpenType GlyphCount must equal the number of glyphs in Glyphs.", nameof(file));

    var glyphCount = file.Glyphs.Count;
    var bounds = new (double XMin, double YMin, double XMax, double YMax)?[glyphCount];
    var charStrings = new byte[glyphCount][];
    for (var gid = 0; gid < glyphCount; ++gid)
      charStrings[gid] = _CharString(file.Glyphs[gid], gid, out bounds[gid]);

    var drawn = bounds.Where(static b => b.HasValue).Select(static b => b!.Value).ToArray();
    var xMin = _FWord(drawn.Length == 0 ? 0 : Math.Floor(drawn.Min(static b => b.XMin)));
    var yMin = _FWord(drawn.Length == 0 ? 0 : Math.Floor(drawn.Min(static b => b.YMin)));
    var xMax = _FWord(drawn.Length == 0 ? 0 : Math.Ceiling(drawn.Max(static b => b.XMax)));
    var yMax = _FWord(drawn.Length == 0 ? 0 : Math.Ceiling(drawn.Max(static b => b.YMax)));

    var postScriptName = _PostScriptName(file.FontName);
    var family = string.IsNullOrWhiteSpace(file.FamilyName) ? _DefaultFamily : file.FamilyName!;
    var names = _GlyphNames(file.Glyphs);
    var cff = _Cff(postScriptName, family, names, charStrings, (xMin, yMin, xMax, yMax));

    var map = _Map(file);
    var (firstChar, lastChar) = map.Count == 0 ? (0, 0) : (map.Keys.Min(), map.Keys.Max());
    var privateUse = map.Keys.Any(static code => code is >= _PrivateUseStart and <= _PrivateUseEnd) ? 1u << 28 : 0;

    var advances = new int[glyphCount];
    var sideBearings = new short[glyphCount];
    for (var gid = 0; gid < glyphCount; ++gid) {
      advances[gid] = file.Glyphs[gid].AdvanceWidth;
      if (advances[gid] is < 0 or > ushort.MaxValue)
        throw new ArgumentOutOfRangeException(nameof(file), $"Glyph {gid} advances {advances[gid]} units, outside the unsigned 16-bit range hmtx holds.");
      sideBearings[gid] = bounds[gid] is { } b ? _FWord(Math.Floor(b.XMin)) : (short)0;
    }

    var tables = new[] {
      new TrueTypeWriter.SfntTable("CFF ", cff),
      new TrueTypeWriter.SfntTable("OS/2", TrueTypeWriter.Os2(file.UnitsPerEm, yMin, yMax, firstChar, lastChar, privateUse)),
      new TrueTypeWriter.SfntTable("cmap", _Cmap(map)),
      new TrueTypeWriter.SfntTable("head", TrueTypeWriter.Head(file.UnitsPerEm, xMin, yMin, xMax, yMax, longLoca: false)),
      new TrueTypeWriter.SfntTable("hhea", TrueTypeWriter.Hhea(yMax, yMin, advances.Max(),
        Enumerable.Range(0, glyphCount).Where(g => bounds[g].HasValue).Select(g => (int)sideBearings[g]).DefaultIfEmpty(0).Min(),
        Enumerable.Range(0, glyphCount).Where(g => bounds[g].HasValue).Select(g => advances[g] - (int)Math.Ceiling(bounds[g]!.Value.XMax)).DefaultIfEmpty(0).Min(),
        Enumerable.Range(0, glyphCount).Where(g => bounds[g].HasValue).Select(g => (int)Math.Ceiling(bounds[g]!.Value.XMax)).DefaultIfEmpty(0).Max(),
        glyphCount)),
      new TrueTypeWriter.SfntTable("hmtx", _Hmtx(advances, sideBearings)),
      new TrueTypeWriter.SfntTable("maxp", _Maxp(glyphCount)),
      new TrueTypeWriter.SfntTable("name", TrueTypeWriter.Name(family, postScriptName)),
      new TrueTypeWriter.SfntTable("post", TrueTypeWriter.Post(file.UnitsPerEm)),
    };

    return TrueTypeWriter.Sfnt(tables, OpenTypeCffFile.OttoTag);
  }

  /// <summary>Traces a picture into one glyph exactly as the TrueType writer does, its runs of ink as rectangles.</summary>
  public static OpenTypeCffFile FromRawImage(RawImage image) {
    var traced = TrueTypeWriter.FromRawImage(image);
    var contours = traced.Glyphs[0].Contours
      .Select(static contour => (IReadOnlyList<OpenTypeCffPoint>)contour.Select(static p => new OpenTypeCffPoint(p.X, p.Y, true)).ToArray())
      .ToArray();

    return new() {
      UnitsPerEm = traced.UnitsPerEm,
      GlyphCount = 1,
      Glyphs = [new OpenTypeCffGlyph(contours, traced.UnitsPerEm, ".notdef")],
      Outlines = OpenTypeCffOutlines.Cff,
    };
  }

  // ---------------------------------------------------------------------------------------------
  // Charstrings
  // ---------------------------------------------------------------------------------------------

  private static byte[] _CharString(OpenTypeCffGlyph glyph, int gid, out (double XMin, double YMin, double XMax, double YMax)? bounds) {
    if (glyph.Contours is null)
      throw new ArgumentException($"Glyph {gid} has no contour collection.");

    // The width goes once, in front of the first stack-clearing operator, against nominalWidthX 0.
    var code = new List<byte>();
    _Number(code, (long)glyph.AdvanceWidth << 16, gid);
    long x = 0, y = 0;
    double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;

    foreach (var contour in glyph.Contours) {
      if (contour is null || contour.Count == 0)
        throw new ArgumentException($"Glyph {gid} contains an empty contour.");
      if (!contour[0].OnCurve)
        throw new ArgumentException($"Glyph {gid} has a contour that does not start on the curve.");

      foreach (var point in contour) {
        minX = Math.Min(minX, point.X);
        minY = Math.Min(minY, point.Y);
        maxX = Math.Max(maxX, point.X);
        maxY = Math.Max(maxY, point.Y);
      }

      _Step(code, contour[0], ref x, ref y, gid);
      code.Add(21); // rmoveto

      for (var i = 1; i < contour.Count;) {
        if (contour[i].OnCurve) {
          _Step(code, contour[i], ref x, ref y, gid);
          code.Add(5); // rlineto
          ++i;
          continue;
        }

        if (i + 2 >= contour.Count || contour[i + 1].OnCurve || !contour[i + 2].OnCurve)
          throw new ArgumentException($"Glyph {gid} has control points that are not a cubic pair before an on-curve point.");

        _Step(code, contour[i], ref x, ref y, gid);
        _Step(code, contour[i + 1], ref x, ref y, gid);
        _Step(code, contour[i + 2], ref x, ref y, gid);
        code.Add(8); // rrcurveto
        i += 3;
      }
    }

    code.Add(14); // endchar
    bounds = minX <= maxX ? (minX, minY, maxX, maxY) : null;
    return code.ToArray();
  }

  /// <summary>Writes the delta from the pen to a point, in 16.16 fixed point, and moves the pen there.</summary>
  private static void _Step(List<byte> code, OpenTypeCffPoint point, ref long x, ref long y, int gid) {
    var targetX = _Fixed(point.X, gid);
    var targetY = _Fixed(point.Y, gid);
    _Number(code, targetX - x, gid);
    _Number(code, targetY - y, gid);
    x = targetX;
    y = targetY;
  }

  private static long _Fixed(double value, int gid) {
    if (!double.IsFinite(value))
      throw new ArgumentException($"Glyph {gid} contains a non-finite coordinate.");
    if (value is < -32768 or >= 32768)
      throw new ArgumentOutOfRangeException(nameof(value), $"Glyph {gid} contains a coordinate outside the -32768..32767 a Type 2 charstring can state.");

    return (long)Math.Round(value * 65536, MidpointRounding.AwayFromZero);
  }

  /// <summary>Encodes a 16.16 number in the shortest of the Type 2 forms that holds it exactly.</summary>
  private static void _Number(List<byte> code, long fixedValue, int gid) {
    if ((fixedValue & 0xFFFF) == 0) {
      var value = fixedValue >> 16;
      switch (value) {
        case >= -107 and <= 107:
          code.Add((byte)(value + 139));
          return;
        case >= 108 and <= 1131:
          value -= 108;
          code.Add((byte)(247 + (value >> 8)));
          code.Add((byte)value);
          return;
        case >= -1131 and <= -108:
          value = -value - 108;
          code.Add((byte)(251 + (value >> 8)));
          code.Add((byte)value);
          return;
        case >= short.MinValue and <= short.MaxValue:
          code.Add(28);
          code.Add((byte)(value >> 8));
          code.Add((byte)value);
          return;
      }
    }

    if (fixedValue is < int.MinValue or > int.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(fixedValue), $"Glyph {gid} has consecutive points or an advance further apart than a Type 2 number holds.");

    code.Add(255);
    code.Add((byte)(fixedValue >> 24));
    code.Add((byte)(fixedValue >> 16));
    code.Add((byte)(fixedValue >> 8));
    code.Add((byte)fixedValue);
  }

  // ---------------------------------------------------------------------------------------------
  // The CFF table
  // ---------------------------------------------------------------------------------------------

  private static byte[] _Cff(string postScriptName, string family, string[] glyphNames, byte[][] charStrings, (short XMin, short YMin, short XMax, short YMax) bbox) {
    var strings = new List<string>();
    int Sid(string text) {
      var standard = Array.IndexOf(CffStandardStrings.Names, text);
      if (standard >= 0 && standard < CffStandardStrings.Count)
        return standard;

      var custom = strings.IndexOf(text);
      if (custom < 0) {
        custom = strings.Count;
        strings.Add(text);
      }

      return CffStandardStrings.Count + custom;
    }

    var fullNameSid = Sid(family + " Regular");
    var familySid = Sid(family);
    var charset = new List<byte> { 0 };
    for (var gid = 1; gid < glyphNames.Length; ++gid) {
      var sid = Sid(glyphNames[gid]);
      charset.Add((byte)(sid >> 8));
      charset.Add((byte)sid);
    }

    var header = new byte[] { 1, 0, 4, 4 };
    var nameIndex = _Index([Encoding.ASCII.GetBytes(postScriptName)]);
    var stringIndex = _Index(strings.Select(static s => Encoding.Latin1.GetBytes(s)).ToArray());
    var globalSubrs = _Index([]);
    var charStringIndex = _Index(charStrings);
    var privateDict = new byte[] { 139, 20, 139, 21 }; // defaultWidthX 0, nominalWidthX 0

    byte[] TopDict(int charsetOffset, int charStringsOffset, int privateOffset) {
      var dict = new List<byte>();
      _DictInt(dict, fullNameSid);
      dict.AddRange([12, 2]);
      _DictInt(dict, familySid);
      dict.Add(3);
      _DictInt(dict, bbox.XMin);
      _DictInt(dict, bbox.YMin);
      _DictInt(dict, bbox.XMax);
      _DictInt(dict, bbox.YMax);
      dict.Add(5);
      _DictInt5(dict, charsetOffset);
      dict.Add(15);
      _DictInt5(dict, charStringsOffset);
      dict.Add(17);
      _DictInt5(dict, privateDict.Length);
      _DictInt5(dict, privateOffset);
      dict.Add(18);
      return dict.ToArray();
    }

    var topIndexLength = _Index([TopDict(0, 0, 0)]).Length;
    var charsetOffset = header.Length + nameIndex.Length + topIndexLength + stringIndex.Length + globalSubrs.Length;
    var charStringsOffset = charsetOffset + charset.Count;
    var privateOffset = charStringsOffset + charStringIndex.Length;
    var topIndex = _Index([TopDict(charsetOffset, charStringsOffset, privateOffset)]);
    if (topIndex.Length != topIndexLength)
      throw new InvalidOperationException("The CFF Top DICT changed length when its offsets were filled in.");

    var cff = new List<byte>(privateOffset + privateDict.Length);
    cff.AddRange(header);
    cff.AddRange(nameIndex);
    cff.AddRange(topIndex);
    cff.AddRange(stringIndex);
    cff.AddRange(globalSubrs);
    cff.AddRange(charset);
    cff.AddRange(charStringIndex);
    cff.AddRange(privateDict);
    return cff.ToArray();
  }

  /// <summary>A CFF INDEX: a 16-bit count, the smallest offset size that holds the data, offsets from one.</summary>
  private static byte[] _Index(byte[][] items) {
    var index = new List<byte> { (byte)(items.Length >> 8), (byte)items.Length };
    if (items.Length == 0)
      return index.ToArray();

    var total = items.Sum(static item => (long)item.Length) + 1;
    var offSize = total < 0x100 ? 1 : total < 0x10000 ? 2 : total < 0x1000000 ? 3 : 4;
    index.Add((byte)offSize);
    long offset = 1;
    for (var i = 0; i <= items.Length; ++i) {
      for (var shift = (offSize - 1) * 8; shift >= 0; shift -= 8)
        index.Add((byte)(offset >> shift));
      if (i < items.Length)
        offset += items[i].Length;
    }

    foreach (var item in items)
      index.AddRange(item);
    return index.ToArray();
  }

  private static void _DictInt(List<byte> dict, int value) {
    switch (value) {
      case >= -107 and <= 107:
        dict.Add((byte)(value + 139));
        break;
      case >= 108 and <= 1131:
        value -= 108;
        dict.Add((byte)(247 + (value >> 8)));
        dict.Add((byte)value);
        break;
      case >= -1131 and <= -108:
        value = -value - 108;
        dict.Add((byte)(251 + (value >> 8)));
        dict.Add((byte)value);
        break;
      case >= short.MinValue and <= short.MaxValue:
        dict.Add(28);
        dict.Add((byte)(value >> 8));
        dict.Add((byte)value);
        break;
      default:
        _DictInt5(dict, value);
        break;
    }
  }

  private static void _DictInt5(List<byte> dict, int value) {
    dict.Add(29);
    dict.Add((byte)(value >> 24));
    dict.Add((byte)(value >> 16));
    dict.Add((byte)(value >> 8));
    dict.Add((byte)value);
  }

  /// <summary>
  /// The glyphs' own names where every glyph has a usable, distinct one starting with .notdef, and
  /// otherwise <c>.notdef</c>, <c>glyph1</c>, <c>glyph2</c>… — a charset has to name every glyph.
  /// </summary>
  private static string[] _GlyphNames(IReadOnlyList<OpenTypeCffGlyph> glyphs) {
    var names = glyphs.Select(static g => g.Name).ToArray();
    var seen = new HashSet<string>(StringComparer.Ordinal);
    var usable = names[0] == ".notdef" && names.All(name => name != null && _IsPostScriptName(name) && seen.Add(name));
    if (usable)
      return names!;

    var generated = new string[glyphs.Count];
    generated[0] = ".notdef";
    for (var gid = 1; gid < generated.Length; ++gid)
      generated[gid] = "glyph" + gid;
    return generated;
  }

  private static bool _IsPostScriptName(string name)
    => name.Length is > 0 and <= 63 && name.All(static c => c is > ' ' and < (char)127 and not ('[' or ']' or '(' or ')' or '{' or '}' or '<' or '>' or '/' or '%'));

  private static string _PostScriptName(string? name) {
    if (string.IsNullOrEmpty(name))
      return _DefaultPostScriptName;

    var cleaned = new string(name.Where(static c => c is > ' ' and < (char)127 and not ('[' or ']' or '(' or ')' or '{' or '}' or '<' or '>' or '/' or '%')).ToArray());
    return cleaned.Length == 0 ? _DefaultPostScriptName : cleaned.Length > 63 ? cleaned[..63] : cleaned;
  }

  // ---------------------------------------------------------------------------------------------
  // Metrics and the character map
  // ---------------------------------------------------------------------------------------------

  private static byte[] _Maxp(int glyphCount) => [0x00, 0x00, 0x50, 0x00, (byte)(glyphCount >> 8), (byte)glyphCount];

  private static byte[] _Hmtx(int[] advances, short[] sideBearings) {
    var data = new byte[advances.Length * 4];
    for (var gid = 0; gid < advances.Length; ++gid) {
      data[gid * 4] = (byte)(advances[gid] >> 8);
      data[gid * 4 + 1] = (byte)advances[gid];
      data[gid * 4 + 2] = (byte)(sideBearings[gid] >> 8);
      data[gid * 4 + 3] = (byte)sideBearings[gid];
    }
    return data;
  }

  /// <summary>
  /// The font's own character map where it has one, and otherwise glyph one onward in order through
  /// the BMP private use area, as the TrueType writer maps them.
  /// </summary>
  private static SortedDictionary<int, int> _Map(OpenTypeCffFile file) {
    var map = new SortedDictionary<int, int>();
    if (file.CharacterMap is { } given) {
      foreach (var (code, gid) in given) {
        if (code is < 0 or > 0x10FFFF)
          throw new ArgumentOutOfRangeException(nameof(file), $"The character map maps code {code}, which is not a Unicode code point.");
        if (gid < 0 || gid >= file.Glyphs.Count)
          throw new ArgumentOutOfRangeException(nameof(file), $"The character map maps U+{code:X4} to glyph {gid}, which the font does not have.");
        if (gid != 0)
          map[code] = gid;
      }

      return map;
    }

    var mapped = Math.Min(file.Glyphs.Count - 1, _PrivateUseEnd - _PrivateUseStart + 1);
    for (var gid = 1; gid <= mapped; ++gid)
      map[_PrivateUseStart + gid - 1] = gid;
    return map;
  }

  /// <summary>
  /// A cmap with a format 4 subtable for the BMP under (3, 1) and, where anything lies beyond it, a
  /// format 12 subtable of everything under (3, 10).
  /// </summary>
  private static byte[] _Cmap(SortedDictionary<int, int> map) {
    var bmp = map.Where(static pair => pair.Key <= 0xFFFE).ToList();
    var format4 = _Format4(bmp);
    var wide = map.Keys.Any(static code => code > 0xFFFF);
    var format12 = wide ? _Format12(map) : null;

    var subtables = wide ? 2 : 1;
    var data = new List<byte>();
    _U16(data, 0);
    _U16(data, subtables);
    var offset = 4 + subtables * 8;
    _U16(data, 3);
    _U16(data, 1);
    _U32(data, offset);
    if (wide) {
      _U16(data, 3);
      _U16(data, 10);
      _U32(data, offset + format4.Length);
    }

    data.AddRange(format4);
    if (format12 != null)
      data.AddRange(format12);
    return data.ToArray();
  }

  private static byte[] _Format4(List<KeyValuePair<int, int>> bmp) {
    // Runs of consecutive codes on consecutive glyphs share one segment and its delta.
    var segments = new List<(int Start, int End, int Delta)>();
    foreach (var (code, gid) in bmp) {
      if (segments.Count > 0 && segments[^1].End == code - 1 && segments[^1].Delta == gid - code) {
        segments[^1] = (segments[^1].Start, code, segments[^1].Delta);
        continue;
      }

      segments.Add((code, code, gid - code));
    }

    segments.Add((0xFFFF, 0xFFFF, 1));
    if (segments.Count > short.MaxValue)
      throw new ArgumentException($"The character map needs {segments.Count} format 4 segments, more than the format holds.");

    var count = segments.Count;
    var power = 1;
    while (power * 2 <= count)
      power *= 2;
    var log = 0;
    while (1 << (log + 1) <= power)
      ++log;

    var data = new List<byte>();
    _U16(data, 4);
    _U16(data, 16 + count * 8);
    _U16(data, 0);
    _U16(data, count * 2);
    _U16(data, power * 2);
    _U16(data, log);
    _U16(data, count * 2 - power * 2);
    foreach (var segment in segments)
      _U16(data, segment.End);
    _U16(data, 0);
    foreach (var segment in segments)
      _U16(data, segment.Start);
    foreach (var segment in segments)
      _U16(data, segment.Delta & 0xFFFF);
    foreach (var _ in segments)
      _U16(data, 0);
    return data.ToArray();
  }

  private static byte[] _Format12(SortedDictionary<int, int> map) {
    var groups = new List<(int Start, int End, int Glyph)>();
    foreach (var (code, gid) in map) {
      if (groups.Count > 0 && groups[^1].End == code - 1 && groups[^1].Glyph + (code - groups[^1].Start) == gid) {
        groups[^1] = (groups[^1].Start, code, groups[^1].Glyph);
        continue;
      }

      groups.Add((code, code, gid));
    }

    var data = new List<byte>();
    _U16(data, 12);
    _U16(data, 0);
    _U32(data, 16 + groups.Count * 12);
    _U32(data, 0);
    _U32(data, groups.Count);
    foreach (var (start, end, glyph) in groups) {
      _U32(data, start);
      _U32(data, end);
      _U32(data, glyph);
    }
    return data.ToArray();
  }

  private static short _FWord(double value) {
    if (value is < short.MinValue or > short.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(value), "A glyph reaches outside the signed 16-bit range of font units.");
    return (short)value;
  }

  private static void _U16(List<byte> target, int value) {
    target.Add((byte)(value >> 8));
    target.Add((byte)value);
  }

  private static void _U32(List<byte> target, int value) {
    target.Add((byte)(value >> 24));
    target.Add((byte)(value >> 16));
    target.Add((byte)(value >> 8));
    target.Add((byte)value);
  }
}
