using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.Pdf.Fonts;
using FileFormat.TrueType;

namespace FileFormat.OpenTypeCff;

/// <summary>Reads an OpenType font with CFF or CFF2 outlines into its glyphs' cubic contours.</summary>
/// <remarks>
/// The table directory is the TrueType reader's, checked the same way: a table that runs past the
/// end of the file is a file that is not the font it says it is. Then <c>head</c> (its magic number
/// and its em), <c>maxp</c> (its glyph count, which the CharStrings INDEX has to agree with), the
/// outline table, and what the sheet and the writer use beside the outlines: the advances in
/// <c>hhea</c>/<c>hmtx</c>, the names in <c>name</c>, and the Unicode subtable of <c>cmap</c>.
/// </remarks>
public static class OpenTypeCffReader {

  private const int _MaxTables = 512;

  /// <summary>What a font says about itself before any charstring is run.</summary>
  internal readonly record struct Summary(int GlyphCount, int UnitsPerEm, OpenTypeCffOutlines Outlines);

  public static OpenTypeCffFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("OpenType font not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static OpenTypeCffFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static OpenTypeCffFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static OpenTypeCffFile FromSpan(ReadOnlySpan<byte> data) => FromSpan(data, int.MaxValue);

  /// <summary>Reads a font but only its first outlines, which is all a sheet of a large one shows.</summary>
  internal static OpenTypeCffFile FromSpan(ReadOnlySpan<byte> data, int outlines) {
    var (summary, tables) = _Header(data);
    var outlineTag = summary.Outlines == OpenTypeCffOutlines.Cff2 ? "CFF2" : "CFF ";
    var table = TrueTypeReader.RequiredTable(tables, outlineTag, data).ToArray();

    CffFontProgram program;
    try {
      program = CffFontProgram.Parse(table, strict: true);
    } catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException) {
      throw new InvalidDataException($"The {outlineTag.Trim()} table is damaged: {ex.Message}", ex);
    }

    if (summary.Outlines == OpenTypeCffOutlines.Cff2 != program.IsCff2)
      throw new InvalidDataException($"The {outlineTag.Trim()} table holds a {(program.IsCff2 ? "CFF2" : "CFF")} program.");

    if (program.GlyphCount != summary.GlyphCount)
      throw new InvalidDataException($"maxp says the font has {summary.GlyphCount} glyphs and the CharStrings INDEX holds {program.GlyphCount}.");

    var advances = _Advances(tables, data, summary.GlyphCount);
    var glyphs = new OpenTypeCffGlyph[Math.Min(outlines, summary.GlyphCount)];
    for (var gid = 0; gid < glyphs.Length; ++gid) {
      GlyphOutline outline;
      try {
        outline = program.FontUnitOutline(gid)!;
      } catch (InvalidDataException ex) {
        throw new InvalidDataException($"Glyph {gid} cannot be drawn: {ex.Message}", ex);
      }

      var advance = advances?[gid] ?? (int)Math.Round(program.AdvanceWidth(gid) * summary.UnitsPerEm);
      glyphs[gid] = new(_Contours(outline), advance, program.GlyphName(gid));
    }

    var (family, postScript) = _Names(tables, data);
    return new() {
      UnitsPerEm = summary.UnitsPerEm,
      GlyphCount = summary.GlyphCount,
      Glyphs = glyphs,
      Outlines = summary.Outlines,
      IsCidKeyed = program.IsCidKeyed,
      FontName = program.FontName ?? postScript,
      FamilyName = family,
      CharacterMap = _CharacterMap(tables, data.ToArray(), summary.GlyphCount),
    };
  }

  /// <summary>The header-only reading behind <see cref="OpenTypeCffFile.ReadImageInfo"/>; null for anything that is not one.</summary>
  internal static Summary? ReadSummary(ReadOnlySpan<byte> data) {
    try {
      return _Header(data).Summary;
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static (Summary Summary, Dictionary<string, (int Offset, int Length)> Tables) _Header(ReadOnlySpan<byte> data) {
    if (data.Length < 12)
      throw new InvalidDataException("An OpenType font is too short to hold a table directory.");

    var version = BinaryPrimitives.ReadUInt32BigEndian(data);
    switch (version) {
      case OpenTypeCffFile.OttoTag:
        break;

      case TrueTypeFile.TrueTypeVersion or TrueTypeFile.AppleTag:
        throw new InvalidDataException("This font has TrueType glyf outlines, not CFF ones; it is read by TrueTypeReader.");

      case TrueTypeFile.CollectionTag:
        throw new InvalidDataException("This is an OpenType collection, which is several fonts in one file rather than one font.");

      default:
        throw new InvalidDataException($"A version of 0x{version:X8} is not the OTTO an OpenType font with CFF outlines states.");
    }

    var tableCount = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
    if (tableCount is 0 or > _MaxTables)
      throw new InvalidDataException($"A font of {tableCount} tables is not one this reads.");

    var tables = TrueTypeReader.ReadDirectory(data, tableCount);

    var head = TrueTypeReader.RequiredTable(tables, "head", data);
    if (head.Length < 54)
      throw new InvalidDataException($"A head table of {head.Length} bytes is shorter than the fifty-four it is defined as.");
    if (BinaryPrimitives.ReadUInt32BigEndian(head[12..]) != TrueTypeFile.HeadMagic)
      throw new InvalidDataException("The head table does not carry its magic number, so this is not the table it claims to be.");

    var unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(head[18..]);
    if (unitsPerEm is < 16 or > 16384)
      throw new InvalidDataException($"A font of {unitsPerEm} units to the em is outside the sixteen to sixteen thousand the specification allows.");

    var maxp = TrueTypeReader.RequiredTable(tables, "maxp", data);
    if (maxp.Length < 6)
      throw new InvalidDataException($"A maxp table of {maxp.Length} bytes cannot hold a glyph count.");

    var glyphCount = BinaryPrimitives.ReadUInt16BigEndian(maxp[4..]);
    if (glyphCount == 0)
      throw new InvalidDataException("A font of no glyphs has not even the .notdef every font starts with.");

    // A font may carry both while a variable CFF2 is introduced beside a static CFF; the variable
    // table is the newer description and is what a CFF2-aware renderer uses.
    OpenTypeCffOutlines outlines;
    if (tables.ContainsKey("CFF2"))
      outlines = OpenTypeCffOutlines.Cff2;
    else if (tables.ContainsKey("CFF "))
      outlines = OpenTypeCffOutlines.Cff;
    else
      throw new InvalidDataException("An OTTO font keeps its outlines in a CFF or CFF2 table, and this one has neither.");

    return (new(glyphCount, unitsPerEm, outlines), tables);
  }

  /// <summary>
  /// Turns the charstring's moves, lines and curves into contours of points; a curve's two control
  /// points go in off the curve, ahead of the point it ends on.
  /// </summary>
  private static List<IReadOnlyList<OpenTypeCffPoint>> _Contours(GlyphOutline outline) {
    var contours = new List<IReadOnlyList<OpenTypeCffPoint>>();
    List<OpenTypeCffPoint>? current = null;
    var p = outline.Points;
    var at = 0;
    foreach (var verb in outline.Verbs)
      switch (verb) {
        case GlyphVerb.MoveTo:
          current = [new(p[at], p[at + 1], true)];
          contours.Add(current);
          at += 2;
          break;
        case GlyphVerb.LineTo:
          current!.Add(new(p[at], p[at + 1], true));
          at += 2;
          break;
        case GlyphVerb.CurveTo:
          current!.Add(new(p[at], p[at + 1], false));
          current.Add(new(p[at + 2], p[at + 3], false));
          current.Add(new(p[at + 4], p[at + 5], true));
          at += 6;
          break;
        case GlyphVerb.Close:
          current = null;
          break;
      }

    return contours;
  }

  /// <summary>
  /// Reads each glyph's advance from <c>hmtx</c>, which lists <c>hhea</c>'s numberOfHMetrics full
  /// records and then only side bearings, the last advance applying to the rest; null where the font
  /// carries neither table, in which case the CFF widths stand in.
  /// </summary>
  private static int[]? _Advances(Dictionary<string, (int Offset, int Length)> tables, ReadOnlySpan<byte> data, int glyphCount) {
    if (!tables.TryGetValue("hhea", out var hhea) || !tables.TryGetValue("hmtx", out var hmtx))
      return null;

    if (hhea.Length < 36)
      throw new InvalidDataException($"An hhea table of {hhea.Length} bytes is shorter than the thirty-six it is defined as.");

    var metrics = BinaryPrimitives.ReadUInt16BigEndian(data[(hhea.Offset + 34)..]);
    if (metrics is 0 || metrics > glyphCount)
      throw new InvalidDataException($"hhea states {metrics} horizontal metrics for a font of {glyphCount} glyphs.");

    var needed = metrics * 4 + (glyphCount - metrics) * 2;
    if (hmtx.Length < needed)
      throw new InvalidDataException($"An hmtx table for {glyphCount} glyphs and {metrics} metrics needs {needed} bytes and has {hmtx.Length}.");

    var advances = new int[glyphCount];
    for (var gid = 0; gid < glyphCount; ++gid)
      advances[gid] = BinaryPrimitives.ReadUInt16BigEndian(data[(hmtx.Offset + Math.Min(gid, metrics - 1) * 4)..]);

    return advances;
  }

  /// <summary>The family name (ID 1) and PostScript name (ID 6), preferring Windows Unicode records to Mac Roman ones.</summary>
  private static (string? Family, string? PostScript) _Names(Dictionary<string, (int Offset, int Length)> tables, ReadOnlySpan<byte> data) {
    if (!tables.TryGetValue("name", out var name) || name.Length < 6)
      return (null, null);

    var table = data.Slice(name.Offset, name.Length);
    var count = BinaryPrimitives.ReadUInt16BigEndian(table[2..]);
    var storage = BinaryPrimitives.ReadUInt16BigEndian(table[4..]);
    string? family = null, postScript = null;
    var familyRank = int.MaxValue;
    var postScriptRank = int.MaxValue;
    for (var i = 0; i < count && 6 + i * 12 + 12 <= table.Length; ++i) {
      var record = table[(6 + i * 12)..];
      var platform = BinaryPrimitives.ReadUInt16BigEndian(record);
      var encoding = BinaryPrimitives.ReadUInt16BigEndian(record[2..]);
      var id = BinaryPrimitives.ReadUInt16BigEndian(record[6..]);
      var length = BinaryPrimitives.ReadUInt16BigEndian(record[8..]);
      var offset = BinaryPrimitives.ReadUInt16BigEndian(record[10..]);
      if (id is not (1 or 6) || storage + offset + length > table.Length)
        continue;

      int rank;
      string text;
      var bytes = table.Slice(storage + offset, length);
      if (platform is 0 or 3 && (platform == 0 || encoding is 1 or 10)) {
        rank = platform == 3 ? 0 : 1;
        text = Encoding.BigEndianUnicode.GetString(bytes);
      } else if (platform == 1 && encoding == 0) {
        rank = 2;
        text = Encoding.Latin1.GetString(bytes);
      } else
        continue;

      if (id == 1 && rank < familyRank)
        (family, familyRank) = (text, rank);
      else if (id == 6 && rank < postScriptRank)
        (postScript, postScriptRank) = (text, rank);
    }

    return (family, postScript);
  }

  /// <summary>
  /// The Unicode subtable of <c>cmap</c>, as a map from code point to glyph: the full-repertoire one
  /// (3, 10) when there is one, then the Unicode platform's, then Windows BMP (3, 1).
  /// </summary>
  private static IReadOnlyDictionary<int, int>? _CharacterMap(Dictionary<string, (int Offset, int Length)> tables, byte[] data, int glyphCount) {
    if (!tables.TryGetValue("cmap", out var cmap) || cmap.Length < 4)
      return null;

    var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(cmap.Offset + 2));
    var best = -1;
    var bestRank = int.MaxValue;
    for (var i = 0; i < count && 4 + i * 8 + 8 <= cmap.Length; ++i) {
      var record = cmap.Offset + 4 + i * 8;
      var platform = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(record));
      var encoding = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(record + 2));
      var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(record + 4));
      var rank = (platform, encoding) switch {
        (3, 10) => 0,
        (0, 4 or 6) => 1,
        (0, _) => 2,
        (3, 1) => 3,
        _ => int.MaxValue,
      };
      if (rank < bestRank && offset >= 0 && offset + 4 <= cmap.Length)
        (best, bestRank) = (cmap.Offset + offset, rank);
    }

    if (best < 0)
      return null;

    SfntCmap? subtable;
    try {
      subtable = SfntCmap.Read(data, best);
    } catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException) {
      throw new InvalidDataException("The cmap subtable runs past the end of the font.", ex);
    }

    if (subtable == null)
      return null;

    var map = new SortedDictionary<int, int>();
    foreach (var (code, gid) in subtable.Mappings(glyphCount))
      map[code] = gid;

    return map;
  }
}
