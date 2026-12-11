using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Pdf.Fonts;

/// <summary>
/// A bare Compact Font Format program — what a PDF embeds as FontFile3 with subtype Type1C or
/// CIDFontType0C, and what an OpenType font carries in its 'CFF ' table.
/// </summary>
/// <remarks>
/// The structure follows the CFF specification (Adobe Technical Note #5176) and the way pdf.js's
/// <c>cff_parser.js</c> reads it, including its tolerance for the damage real files carry: a header
/// that does not start at byte zero, INDEX offsets that run past the data, an FDSelect whose first
/// range does not start at glyph zero. Only what drawing needs is kept — the INDEXes, the charset,
/// the encoding, and per font DICT the matrix, the local subroutines and the two width defaults.
/// Charstrings are interpreted the first time their glyph is asked for, never up front.
/// <para/>
/// The same reader serves a standalone OpenType font, which asks for the opposite temper: there a
/// damaged structure is refused rather than recovered (<c>strict</c>), and the table may be the
/// variable CFF2 of the OpenType specification's <em>CFF2 — Compact Font Format (CFF) Version 2</em>
/// chapter, whose glyphs are drawn at the default instance — every <c>blend</c> keeps its default
/// operands and drops the deltas, which is what the specification defines the default instance as.
/// </remarks>
internal sealed class CffFontProgram : IPdfFontProgram {

  // DICT operators, two-byte ones as 12 << 8 | second byte.
  private const int _OpCharset = 15;
  private const int _OpEncoding = 16;
  private const int _OpCharStrings = 17;
  private const int _OpPrivate = 18;
  private const int _OpSubrs = 19;
  private const int _OpDefaultWidthX = 20;
  private const int _OpNominalWidthX = 21;
  private const int _OpCharstringType = (12 << 8) | 6;
  private const int _OpFontMatrix = (12 << 8) | 7;
  private const int _OpRos = (12 << 8) | 30;
  private const int _OpFdArray = (12 << 8) | 36;
  private const int _OpFdSelect = (12 << 8) | 37;
  private const int _OpVariationStore = 24;
  private const int _OpVsIndex = 22;
  private const int _OpBlend = 23;

  /// <summary>CFF FDSelect stores Card8 indices, so no more than this many font DICTs can be addressed.</summary>
  private const int _MaxFdCount = 256;

  /// <summary>CFF2's FDSelect format 4 stores Card16 indices.</summary>
  private const int _MaxCff2FdCount = 65536;

  private static readonly double[] _DefaultMatrix = [0.001, 0, 0, 0.001, 0, 0];

  private readonly byte[] _data;
  private readonly CffIndex _charStrings;
  private readonly CffIndex _globalSubrs;
  private readonly CffFontDict[] _fonts;
  private readonly ushort[]? _fdSelect;
  private readonly string[]? _glyphNames;
  private readonly int[]? _glyphCids;
  private readonly Dictionary<string, int> _gidByName = new(StringComparer.Ordinal);
  private readonly Dictionary<int, int> _gidByCid = [];
  private readonly Dictionary<int, string>? _encoding;
  private readonly GlyphOutline?[] _outlines;
  private readonly GlyphOutline?[] _unscaled;
  private readonly double[] _widths;
  private readonly bool[] _parsed;
  private readonly bool _type1Charstrings;
  private readonly bool _strict;
  private readonly int[]? _regionCounts;
  private readonly Dictionary<CffFontDict, byte[]?[]> _type1Subrs = [];

  private CffFontProgram(byte[] data, CffIndex charStrings, CffIndex globalSubrs, CffFontDict[] fonts, ushort[]? fdSelect, string[]? glyphNames, int[]? glyphCids, Dictionary<int, string>? encoding, bool type1Charstrings, bool strict = false, int[]? regionCounts = null) {
    this._data = data;
    this._type1Charstrings = type1Charstrings;
    this._strict = strict;
    this._regionCounts = regionCounts;
    this._charStrings = charStrings;
    this._globalSubrs = globalSubrs;
    this._fonts = fonts;
    this._fdSelect = fdSelect;
    this._glyphNames = glyphNames;
    this._glyphCids = glyphCids;
    this._encoding = encoding;

    var count = charStrings.Count;
    this._outlines = new GlyphOutline?[count];
    this._unscaled = new GlyphOutline?[count];
    this._widths = new double[count];
    this._parsed = new bool[count];

    if (glyphNames != null)
      for (var gid = 0; gid < glyphNames.Length; ++gid)
        this._gidByName.TryAdd(glyphNames[gid], gid);

    if (glyphCids != null)
      for (var gid = 0; gid < glyphCids.Length; ++gid)
        this._gidByCid.TryAdd(glyphCids[gid], gid);
  }

  /// <summary>Whether the font is CID-keyed: glyphs are found by CID rather than by name.</summary>
  public bool IsCidKeyed => this._glyphCids != null;

  /// <summary>Whether the program is a CFF2 table, whose glyphs carry no widths and may vary.</summary>
  public bool IsCff2 => this._regionCounts != null;

  /// <summary>The PostScript name the Name INDEX gives the font, or null where it has none (CFF2 has no Name INDEX).</summary>
  public string? FontName { get; private init; }

  /// <summary>How many font DICTs the program has; more than one only in a CID-keyed or CFF2 font.</summary>
  public int FontDictCount => this._fonts.Length;

  /// <summary>Which font DICT a glyph is drawn with, as FDSelect assigns it.</summary>
  public int FontDictOf(int glyphId) {
    if (this._fdSelect == null || this._fonts.Length == 1 || (uint)glyphId >= (uint)this._fdSelect.Length)
      return 0;

    return this._fdSelect[glyphId] < this._fonts.Length ? this._fdSelect[glyphId] : 0;
  }

  /// <summary>How many local subroutines a font DICT's Private DICT carries.</summary>
  public int LocalSubroutineCount(int fontDict) => (uint)fontDict < (uint)this._fonts.Length ? this._fonts[fontDict].Subrs.Count : 0;

  /// <summary>A CID-keyed font's character collection (the Top DICT's ROS), or null for a name-keyed one.</summary>
  public (string Registry, string Ordering, int Supplement)? CharacterCollection { get; private init; }

  /// <inheritdoc/>
  public int GlyphCount => this._charStrings.Count;

  /// <inheritdoc/>
  public IReadOnlyDictionary<int, string>? BuiltInEncoding => this._encoding;

  /// <summary>The glyph id holding a CID, or -1; only a CID-keyed font has any.</summary>
  public int GlyphIdOfCid(int cid) => this._gidByCid.TryGetValue(cid, out var gid) ? gid : -1;

  /// <inheritdoc/>
  public int GlyphIdOfName(string name) => this._gidByName.TryGetValue(name, out var gid) ? gid : -1;

  /// <summary>The name the charset gives a glyph, or null for a CID-keyed font or an id out of range.</summary>
  public string? GlyphName(int glyphId) => this._glyphNames != null && (uint)glyphId < (uint)this._glyphNames.Length ? this._glyphNames[glyphId] : null;

  /// <inheritdoc/>
  public GlyphOutline? Outline(int glyphId) {
    if ((uint)glyphId >= (uint)this._charStrings.Count)
      return null;

    this._Ensure(glyphId);
    return this._outlines[glyphId];
  }

  /// <summary>
  /// The outline as the charstring draws it, in font units and not through any FontMatrix — the
  /// coordinates an OpenType font's <c>head.unitsPerEm</c> is the scale of.
  /// </summary>
  public GlyphOutline? FontUnitOutline(int glyphId) {
    if ((uint)glyphId >= (uint)this._charStrings.Count)
      return null;

    this._Ensure(glyphId);
    return this._unscaled[glyphId];
  }

  /// <inheritdoc/>
  public double AdvanceWidth(int glyphId) {
    if ((uint)glyphId >= (uint)this._charStrings.Count)
      return double.NaN;

    this._Ensure(glyphId);
    return this._widths[glyphId];
  }

  /// <summary>Reads a CFF program.</summary>
  /// <param name="data">The program: a CFF table, or a CFF2 one when <paramref name="strict"/> is set.</param>
  /// <param name="strict">
  /// Refuse damage rather than recover from it: a header not at byte zero, an INDEX whose offsets run
  /// past the data or backwards, a charset, FDSelect or Private DICT outside the table, and — when a
  /// glyph is asked for — a charstring that cannot be run. A PDF's embedded program is read leniently,
  /// because a viewer draws what it can; a standalone font is either the font it says it is or it is
  /// refused.
  /// </param>
  /// <exception cref="InvalidDataException">The data is not a CFF font.</exception>
  /// <exception cref="NotSupportedException">The font declares a charstring type other than 1 or 2.</exception>
  public static CffFontProgram Parse(byte[] data, bool strict = false) {
    ArgumentNullException.ThrowIfNull(data);

    if (strict) {
      if (data.Length < 4)
        throw new InvalidDataException($"A CFF table of {data.Length} bytes is too short to hold its header.");
      if (data[0] == 2)
        return _ParseCff2(data);
      if (data[0] != 1)
        throw new InvalidDataException($"A CFF table of major version {data[0]} is neither CFF (1) nor CFF2 (2).");
      if (data[2] < 4 || data[2] > data.Length)
        throw new InvalidDataException($"The CFF header states a size of {data[2]} bytes, which is not one a header can be.");
    }

    // Some producers put bytes in front of the header; the major version is 1, so skip to it.
    var shift = 0;
    while (shift < data.Length && data[shift] != 1)
      ++shift;
    if (shift + 4 > data.Length)
      throw new InvalidDataException("Not a CFF font: no header.");
    if (shift > 0)
      data = data.AsSpan(shift).ToArray();

    var headerSize = data[2];
    var names = CffIndex.Read(data, headerSize, strict: strict, what: "Name");
    var topDicts = CffIndex.Read(data, names.End, strict: strict, what: "Top DICT");
    var stringIndex = CffIndex.Read(data, topDicts.End, strict: strict, what: "String");
    var globalSubrs = CffIndex.Read(data, stringIndex.End, strict: strict, what: "Global Subr");
    if (topDicts.Count < 1)
      throw new InvalidDataException("CFF font has no Top DICT.");

    var strings = new string[stringIndex.Count];
    for (var i = 0; i < strings.Length; ++i)
      strings[i] = Encoding.Latin1.GetString(stringIndex.Get(data, i));

    var top = ParseDict(topDicts.Get(data, 0));
    // CharstringType 1: the charstrings and subroutines are Type 1 ones, unencrypted (CFF has no
    // lenIV), run by the Type 1 interpreter (Technical Note #5176, Top DICT CharstringType).
    var charstringType = _Number(top, _OpCharstringType, 2);
    if (charstringType is not (1 or 2))
      throw new NotSupportedException($"CFF fonts with CharstringType {charstringType} are not supported.");

    var charStringsOffset = (int)_Number(top, _OpCharStrings, 0);
    if (charStringsOffset <= 0 || charStringsOffset >= data.Length)
      throw new InvalidDataException("CFF font has no CharStrings INDEX.");

    var charStrings = CffIndex.Read(data, charStringsOffset, strict: strict, what: "CharStrings");
    var glyphCount = charStrings.Count;
    if (strict && glyphCount == 0)
      throw new InvalidDataException("The CharStrings INDEX holds no glyphs, and a font has at least .notdef.");

    var topMatrix = top.TryGetValue(_OpFontMatrix, out var tm) && tm.Length >= 6 ? tm[..6] : null;
    var isCid = top.ContainsKey(_OpRos);

    CffFontDict[] fonts;
    ushort[]? fdSelect = null;
    string[]? glyphNames = null;
    int[]? glyphCids = null;
    Dictionary<int, string>? encoding = null;

    if (isCid) {
      var fdArrayOffset = (int)_Number(top, _OpFdArray, 0);
      if (strict && (fdArrayOffset <= 0 || fdArrayOffset >= data.Length))
        throw new InvalidDataException($"A CID-keyed CFF font states its FDArray at {fdArrayOffset}, outside a table of {data.Length} bytes.");

      var fdArray = fdArrayOffset > 0 && fdArrayOffset < data.Length ? CffIndex.Read(data, fdArrayOffset, strict: strict, what: "FDArray") : CffIndex.Empty;
      if (strict && fdArray.Count is 0 or > _MaxFdCount)
        throw new InvalidDataException($"A CID-keyed CFF font with {fdArray.Count} font DICTs is not one FDSelect can address.");

      var fdCount = Math.Min(fdArray.Count, _MaxFdCount);
      fonts = new CffFontDict[Math.Max(fdCount, 1)];
      for (var i = 0; i < fdCount; ++i) {
        var fd = ParseDict(fdArray.Get(data, i));
        var fdMatrix = fd.TryGetValue(_OpFontMatrix, out var fm) && fm.Length >= 6 ? fm[..6] : null;
        fonts[i] = _ReadPrivate(data, fd, _CombineMatrices(fdMatrix, topMatrix), strict);
      }
      if (fdCount == 0)
        fonts[0] = _ReadPrivate(data, top, topMatrix ?? _DefaultMatrix, strict);

      var fdSelectOffset = (int)_Number(top, _OpFdSelect, 0);
      if (fdSelectOffset > 0 && fdSelectOffset < data.Length)
        fdSelect = _ReadFdSelect(data, fdSelectOffset, glyphCount, strict, fonts.Length);
      else if (strict)
        throw new InvalidDataException($"A CID-keyed CFF font states its FDSelect at {fdSelectOffset}, outside a table of {data.Length} bytes.");

      glyphCids = _ReadCidCharset(data, (int)_Number(top, _OpCharset, 0), glyphCount);
    } else {
      fonts = [_ReadPrivate(data, top, topMatrix ?? _DefaultMatrix, strict)];
      glyphNames = _ReadNameCharset(data, (int)_Number(top, _OpCharset, 0), glyphCount, strings);
      encoding = _ReadEncoding(data, (int)_Number(top, _OpEncoding, 0), glyphNames, strings);
    }

    (string, string, int)? collection = null;
    if (isCid && top[_OpRos] is { Length: >= 3 } ros && ros[0] >= 0 && ros[1] >= 0)
      collection = (_String((int)ros[0], strings), _String((int)ros[1], strings), (int)ros[2]);

    string? fontName = names.Count > 0 ? Encoding.Latin1.GetString(names.Get(data, 0)) : null;
    return new(data, charStrings, globalSubrs, fonts, fdSelect, glyphNames, glyphCids, encoding, charstringType == 1, strict) {
      CharacterCollection = collection,
      FontName = fontName,
    };
  }

  /// <summary>
  /// Reads a CFF2 table: a header with the Top DICT's length, the Top DICT itself rather than an
  /// INDEX of them, a Global Subr INDEX with a 32-bit count, and no Name INDEX, String INDEX,
  /// charset or encoding. Every glyph has a font DICT through FDArray, and the variation store says
  /// how many regions each <c>blend</c> carries a delta for.
  /// </summary>
  private static CffFontProgram _ParseCff2(byte[] data) {
    if (data.Length < 5)
      throw new InvalidDataException($"A CFF2 table of {data.Length} bytes is too short to hold its header.");

    var headerSize = data[2];
    var topLength = (data[3] << 8) | data[4];
    if (headerSize < 5 || headerSize + topLength > data.Length)
      throw new InvalidDataException($"The CFF2 header states a size of {headerSize} and a Top DICT of {topLength} bytes, past the end of a table of {data.Length}.");

    var top = ParseDict(data.AsSpan(headerSize, topLength), cff2: true);
    var globalSubrs = CffIndex.Read(data, headerSize + topLength, cff2: true, strict: true, what: "Global Subr");

    var regionCounts = _ReadVariationStoreRegionCounts(data, (int)_Number(top, _OpVariationStore, 0));

    var charStringsOffset = (int)_Number(top, _OpCharStrings, 0);
    if (charStringsOffset <= 0 || charStringsOffset >= data.Length)
      throw new InvalidDataException($"The CFF2 Top DICT states its CharStrings at {charStringsOffset}, outside a table of {data.Length} bytes.");

    var charStrings = CffIndex.Read(data, charStringsOffset, cff2: true, strict: true, what: "CharStrings");
    var glyphCount = charStrings.Count;
    if (glyphCount == 0)
      throw new InvalidDataException("The CFF2 CharStrings INDEX holds no glyphs, and a font has at least .notdef.");

    var topMatrix = top.TryGetValue(_OpFontMatrix, out var tm) && tm.Length >= 6 ? tm[..6] : null;
    var fdArrayOffset = (int)_Number(top, _OpFdArray, 0);
    if (fdArrayOffset <= 0 || fdArrayOffset >= data.Length)
      throw new InvalidDataException($"The CFF2 Top DICT states its FDArray at {fdArrayOffset}, outside a table of {data.Length} bytes; CFF2 requires one.");

    var fdArray = CffIndex.Read(data, fdArrayOffset, cff2: true, strict: true, what: "FDArray");
    if (fdArray.Count is 0 or > _MaxCff2FdCount)
      throw new InvalidDataException($"A CFF2 FDArray of {fdArray.Count} font DICTs is not one FDSelect can address.");

    var fonts = new CffFontDict[fdArray.Count];
    for (var i = 0; i < fonts.Length; ++i)
      fonts[i] = _ReadPrivate(data, ParseDict(fdArray.Get(data, i), cff2: true, regionCounts), topMatrix ?? _DefaultMatrix, strict: true, regionCounts);

    ushort[]? fdSelect = null;
    var fdSelectOffset = (int)_Number(top, _OpFdSelect, 0);
    if (fdSelectOffset > 0)
      fdSelect = _ReadFdSelect(data, fdSelectOffset, glyphCount, strict: true, fonts.Length);
    else if (fonts.Length > 1)
      throw new InvalidDataException($"A CFF2 table with {fonts.Length} font DICTs has no FDSelect to say which glyph uses which.");

    return new(data, charStrings, globalSubrs, fonts, fdSelect, null, null, null, false, strict: true, regionCounts);
  }

  /// <summary>
  /// How many regions each ItemVariationData of a CFF2 variation store has deltas for — which is how
  /// many deltas a <c>blend</c> under that <c>vsindex</c> carries per value.
  /// </summary>
  /// <remarks>
  /// The store is the OpenType <em>Item Variation Store</em> of the OpenType Font Variations Common
  /// Table Formats chapter, prefixed in CFF2 by a 16-bit length. A table with no store has no
  /// regions, and a <c>blend</c> in it has no deltas to drop.
  /// </remarks>
  private static int[] _ReadVariationStoreRegionCounts(byte[] data, int offset) {
    if (offset == 0)
      return [];

    if (offset < 0 || offset + 2 + 8 > data.Length)
      throw new InvalidDataException($"The CFF2 Top DICT states its variation store at {offset}, outside a table of {data.Length} bytes.");

    var length = (data[offset] << 8) | data[offset + 1];
    var store = offset + 2;
    if (store + length > data.Length || length < 8)
      throw new InvalidDataException($"A CFF2 variation store of {length} bytes runs past the end of a table of {data.Length}.");

    var format = (data[store] << 8) | data[store + 1];
    if (format != 1)
      throw new InvalidDataException($"A variation store of format {format} is not the format 1 the specification defines.");

    var dataCount = (data[store + 6] << 8) | data[store + 7];
    if (store + 8 + dataCount * 4 > store + length)
      throw new InvalidDataException($"A variation store listing {dataCount} item variation data runs past its own {length} bytes.");

    var counts = new int[dataCount];
    for (var i = 0; i < dataCount; ++i) {
      var at = store + 8 + i * 4;
      var itemOffset = (data[at] << 24) | (data[at + 1] << 16) | (data[at + 2] << 8) | data[at + 3];
      var item = store + itemOffset;
      if (itemOffset < 0 || item + 6 > store + length)
        throw new InvalidDataException($"Item variation data {i} is stated at {itemOffset}, outside a variation store of {length} bytes.");

      counts[i] = (data[item + 4] << 8) | data[item + 5];
    }

    return counts;
  }

  /// <summary>Parses a DICT into its operators and their operands.</summary>
  /// <param name="dict">The DICT's bytes.</param>
  /// <param name="cff2">
  /// Whether it is a CFF2 DICT, where 22 (<c>vsindex</c>), 23 (<c>blend</c>) and 24
  /// (<c>vstore</c>) are operators rather than reserved bytes.
  /// </param>
  /// <param name="regionCounts">The region count of each variation store entry, for <c>blend</c>.</param>
  internal static Dictionary<int, double[]> ParseDict(ReadOnlySpan<byte> dict, bool cff2 = false, int[]? regionCounts = null) {
    var entries = new Dictionary<int, double[]>();
    var operands = new List<double>();
    var pos = 0;
    var vsIndex = 0;
    while (pos < dict.Length) {
      var b = dict[pos];
      if (b <= 21 || cff2 && b <= 24) {
        int op = b;
        ++pos;
        if (b == 12) {
          if (pos >= dict.Length)
            break;
          op = (12 << 8) | dict[pos++];
        }

        if (cff2 && op == _OpBlend) {
          // n defaults, then n times the region count of deltas, then n: the default instance is the
          // defaults, so the deltas and the count go and the defaults stay for the next operator.
          if (operands.Count < 1)
            throw new InvalidDataException("A CFF2 DICT blend has no operand count.");
          var n = (int)operands[^1];
          var regions = regionCounts != null && (uint)vsIndex < (uint)regionCounts.Length ? regionCounts[vsIndex] : 0;
          var needed = n * (regions + 1) + 1;
          if (n < 0 || needed > operands.Count)
            throw new InvalidDataException($"A CFF2 DICT blend of {n} values needs {needed} operands and has {operands.Count}.");
          var first = operands.Count - needed;
          operands.RemoveRange(first + n, operands.Count - first - n);
          continue;
        }

        if (cff2 && op == _OpVsIndex) {
          vsIndex = operands.Count > 0 ? (int)operands[^1] : 0;
          if (regionCounts != null && (uint)vsIndex >= (uint)Math.Max(regionCounts.Length, 1))
            throw new InvalidDataException($"A CFF2 DICT selects variation data {vsIndex} of {regionCounts.Length}.");
        }

        entries[op] = operands.ToArray();
        operands.Clear();
        continue;
      }

      ++pos;
      switch (b) {
        case 28:
          if (pos + 2 > dict.Length)
            return entries;
          operands.Add((short)((dict[pos] << 8) | dict[pos + 1]));
          pos += 2;
          break;
        case 29:
          if (pos + 4 > dict.Length)
            return entries;
          operands.Add((dict[pos] << 24) | (dict[pos + 1] << 16) | (dict[pos + 2] << 8) | dict[pos + 3]);
          pos += 4;
          break;
        case 30:
          operands.Add(_ReadReal(dict, ref pos));
          break;
        case >= 32 and <= 246:
          operands.Add(b - 139);
          break;
        case >= 247 and <= 250:
          if (pos >= dict.Length)
            return entries;
          operands.Add((b - 247) * 256 + dict[pos++] + 108);
          break;
        case >= 251 and <= 254:
          if (pos >= dict.Length)
            return entries;
          operands.Add(-(b - 251) * 256 - dict[pos++] - 108);
          break;
        default:
          // Reserved; pdf.js records NaN and carries on, which keeps the operand count right.
          operands.Add(double.NaN);
          break;
      }
    }

    return entries;
  }

  // ---------------------------------------------------------------------------------------------
  // Glyph interpretation
  // ---------------------------------------------------------------------------------------------

  private void _Ensure(int glyphId) {
    if (this._parsed[glyphId])
      return;

    var font = this._FontOf(glyphId);
    try {
      var outline = new GlyphOutline();
      var width = this._Interpret(glyphId, outline, 0, 0, 0);
      var m = font.Matrix;
      this._unscaled[glyphId] = outline;
      this._outlines[glyphId] = outline.Transformed(m[0], m[1], m[2], m[3], m[4], m[5]);
      this._widths[glyphId] = width * m[0];
    } catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidOperationException) {
      // A standalone font is refused for a glyph that cannot be drawn, rather than drawn without it.
      if (this._strict)
        throw ex as InvalidDataException ?? new InvalidDataException($"Glyph {glyphId}'s charstring cannot be run: {ex.Message}", ex);

      // A charstring that cannot be run draws nothing, which is what FreeType does with one too.
      this._unscaled[glyphId] = new GlyphOutline();
      this._outlines[glyphId] = new GlyphOutline();
      this._widths[glyphId] = font.DefaultWidthX * font.Matrix[0];
    }

    this._parsed[glyphId] = true;
  }

  private CffFontDict _FontOf(int glyphId) => this._fonts[this.FontDictOf(glyphId)];

  /// <summary>Runs a glyph's charstring into an outline in font units, returning its advance width.</summary>
  private double _Interpret(int glyphId, GlyphOutline outline, double offsetX, double offsetY, int seacDepth) {
    var font = this._FontOf(glyphId);
    var code = this._charStrings.Get(this._data, glyphId);
    if (this._type1Charstrings)
      return this._InterpretType1(font, code.ToArray(), glyphId, outline, offsetX, offsetY, seacDepth);

    var interpreter = new CffCharStringInterpreter(this._data, this._globalSubrs, font.Subrs, font.DefaultWidthX, font.NominalWidthX, outline, offsetX, offsetY) {
      RegionCounts = this._regionCounts,
      VsIndex = font.VsIndex,
      Strict = this._strict,
    };
    interpreter.Run(code);

    if (interpreter.Seac is { } seac && seacDepth == 0) {
      var (adx, ady, bchar, achar) = seac;
      var baseGid = this._GlyphOfStandardCode(bchar);
      var accentGid = this._GlyphOfStandardCode(achar);
      if (baseGid >= 0)
        this._Interpret(baseGid, outline, offsetX, offsetY, seacDepth + 1);
      if (accentGid >= 0)
        this._Interpret(accentGid, outline, offsetX + adx, offsetY + ady, seacDepth + 1);
    }

    outline.Close();
    return interpreter.Width;
  }

  /// <summary>A Type 1 charstring inside CFF, with the font DICT's Subrs INDEX as its subroutines.</summary>
  private double _InterpretType1(CffFontDict font, byte[] code, int glyphId, GlyphOutline outline, double offsetX, double offsetY, int seacDepth) {
    if (!this._type1Subrs.TryGetValue(font, out var subrs)) {
      subrs = new byte[]?[font.Subrs.Count];
      for (var i = 0; i < subrs.Length; ++i)
        subrs[i] = font.Subrs.Get(this._data, i).ToArray();
      this._type1Subrs[font] = subrs;
    }

    var interpreter = new Type1CharStringInterpreter(subrs, outline, offsetX, offsetY);
    interpreter.Run(code);
    if (interpreter.Seac is { } seac && seacDepth == 0) {
      var baseGid = this._GlyphOfStandardCode(seac.BaseCode);
      var accentGid = this._GlyphOfStandardCode(seac.AccentCode);
      if (baseGid >= 0)
        this._Interpret(baseGid, outline, offsetX, offsetY, seacDepth + 1);
      if (accentGid >= 0)
        this._Interpret(accentGid, outline, offsetX + seac.Adx, offsetY + seac.Ady, seacDepth + 1);
    }

    outline.Close();
    return interpreter.Width;
  }

  private int _GlyphOfStandardCode(int code) {
    var name = Type1StandardEncoding.NameOf(code);
    return name == null ? -1 : this.GlyphIdOfName(name);
  }

  // ---------------------------------------------------------------------------------------------
  // Structure
  // ---------------------------------------------------------------------------------------------

  private static CffFontDict _ReadPrivate(byte[] data, Dictionary<int, double[]> dict, double[] matrix, bool strict = false, int[]? regionCounts = null) {
    var subrs = CffIndex.Empty;
    double defaultWidth = 0, nominalWidth = 0;
    var vsIndex = 0;
    var cff2 = regionCounts != null;
    if (dict.TryGetValue(_OpPrivate, out var priv) && priv.Length >= 2) {
      var size = (int)priv[0];
      var offset = (int)priv[1];
      if (strict && (size < 0 || offset < 0 || offset > data.Length || size > data.Length - offset))
        throw new InvalidDataException($"A Private DICT stated at {offset} for {size} bytes runs outside a table of {data.Length}.");

      if (size > 0 && offset > 0 && offset < data.Length) {
        size = Math.Min(size, data.Length - offset);
        var privateDict = ParseDict(data.AsSpan(offset, size), cff2, regionCounts);
        defaultWidth = _Number(privateDict, _OpDefaultWidthX, 0);
        nominalWidth = _Number(privateDict, _OpNominalWidthX, 0);
        vsIndex = (int)_Number(privateDict, _OpVsIndex, 0);
        var subrsOffset = (int)_Number(privateDict, _OpSubrs, 0);
        if (subrsOffset > 0 && offset + subrsOffset < data.Length)
          subrs = CffIndex.Read(data, offset + subrsOffset, cff2, strict, "local Subr");
        else if (strict && subrsOffset != 0)
          throw new InvalidDataException($"A Private DICT states its Subrs at {offset + subrsOffset}, outside a table of {data.Length} bytes.");
      }
    }

    return new(matrix, subrs, defaultWidth, nominalWidth) { VsIndex = vsIndex };
  }

  // A font DICT's matrix applies within the Top DICT's, the default of which is the plain
  // thousand-unit em; FreeType combines the two the same way.
  private static double[] _CombineMatrices(double[]? fd, double[]? top) {
    if (fd == null)
      return top ?? _DefaultMatrix;
    if (top == null)
      return fd;

    var t = new double[6];
    for (var i = 0; i < 6; ++i)
      t[i] = top[i] * 1000;

    return [
      fd[0] * t[0] + fd[1] * t[2],
      fd[0] * t[1] + fd[1] * t[3],
      fd[2] * t[0] + fd[3] * t[2],
      fd[2] * t[1] + fd[3] * t[3],
      fd[4] * t[0] + fd[5] * t[2] + t[4] / 1000,
      fd[4] * t[1] + fd[5] * t[3] + t[5] / 1000,
    ];
  }

  private static string[] _ReadNameCharset(byte[] data, int offset, int glyphCount, string[] strings) {
    var names = new string[glyphCount];
    if (glyphCount == 0)
      return names;

    string[]? predefined = offset switch {
      0 => CffCharsets.IsoAdobe,
      1 => CffCharsets.Expert,
      2 => CffCharsets.ExpertSubset,
      _ => null,
    };
    if (predefined != null) {
      for (var gid = 0; gid < glyphCount; ++gid)
        names[gid] = gid < predefined.Length ? predefined[gid] : $"glyph{gid}";
      return names;
    }

    var sids = _ReadCharsetIds(data, offset, glyphCount);
    for (var gid = 0; gid < glyphCount; ++gid)
      names[gid] = gid == 0 ? ".notdef" : sids[gid] >= 0 ? _String(sids[gid], strings) : $"glyph{gid}";

    return names;
  }

  private static int[] _ReadCidCharset(byte[] data, int offset, int glyphCount) {
    // A CID font with a predefined charset makes no sense, but some producers write one; the
    // identity reading of it is what every viewer falls back on.
    if (offset is 0 or 1 or 2) {
      var identity = new int[glyphCount];
      for (var gid = 0; gid < glyphCount; ++gid)
        identity[gid] = gid;
      return identity;
    }

    var cids = _ReadCharsetIds(data, offset, glyphCount);
    for (var gid = 0; gid < glyphCount; ++gid)
      if (cids[gid] < 0)
        cids[gid] = gid == 0 ? 0 : -1;

    return cids;
  }

  // Charset formats 0, 1 and 2: the ids of glyphs 1 onward, glyph 0 always being .notdef / CID 0.
  private static int[] _ReadCharsetIds(byte[] data, int pos, int glyphCount) {
    var ids = new int[glyphCount];
    Array.Fill(ids, -1);
    if (glyphCount == 0 || pos <= 0 || pos >= data.Length)
      return ids;

    ids[0] = 0;
    var format = data[pos++];
    var gid = 1;
    switch (format) {
      case 0:
        while (gid < glyphCount && pos + 2 <= data.Length) {
          ids[gid++] = (data[pos] << 8) | data[pos + 1];
          pos += 2;
        }
        break;
      case 1:
      case 2:
        var countSize = format == 1 ? 1 : 2;
        while (gid < glyphCount && pos + 2 + countSize <= data.Length) {
          var first = (data[pos] << 8) | data[pos + 1];
          var left = countSize == 1 ? data[pos + 2] : (data[pos + 2] << 8) | data[pos + 3];
          pos += 2 + countSize;
          for (var i = 0; i <= left && gid < glyphCount; ++i)
            ids[gid++] = first + i;
        }
        break;
      default:
        throw new InvalidDataException($"Unknown CFF charset format {format}.");
    }

    return ids;
  }

  private static Dictionary<int, string> _ReadEncoding(byte[] data, int offset, string[] glyphNames, string[] strings) {
    var encoding = new Dictionary<int, string>();
    if (offset is 0 or 1) {
      // The predefined encodings name glyphs, and a code is mapped when the font has that glyph.
      var present = new HashSet<string>(glyphNames, StringComparer.Ordinal);
      for (var code = 0; code < 256; ++code) {
        var name = offset == 0 ? Type1StandardEncoding.NameOf(code) : CffCharsets.ExpertEncoding[code] is { Length: > 0 } n ? n : null;
        if (name != null && present.Contains(name))
          encoding[code] = name;
      }
      return encoding;
    }

    if (offset >= data.Length)
      return encoding;

    var pos = offset;
    var format = data[pos++];
    switch (format & 0x7F) {
      case 0: {
        var count = pos < data.Length ? data[pos++] : 0;
        for (var gid = 1; gid <= count && pos < data.Length; ++gid) {
          var code = data[pos++];
          // Writers fill the code of a glyph they leave unencoded with zero; nothing is mapped there.
          if (code != 0 && gid < glyphNames.Length)
            encoding[code] = glyphNames[gid];
        }
        break;
      }
      case 1: {
        var ranges = pos < data.Length ? data[pos++] : 0;
        var gid = 1;
        for (var r = 0; r < ranges && pos + 2 <= data.Length; ++r) {
          var first = data[pos];
          var left = data[pos + 1];
          pos += 2;
          for (int code = first; code <= first + left; ++code, ++gid)
            if (gid < glyphNames.Length && code < 256)
              encoding[code] = glyphNames[gid];
        }
        break;
      }
      default:
        throw new InvalidDataException($"Unknown CFF encoding format {format & 0x7F}.");
    }

    if ((format & 0x80) != 0 && pos < data.Length) {
      var supplements = data[pos++];
      for (var i = 0; i < supplements && pos + 3 <= data.Length; ++i) {
        var code = data[pos];
        var sid = (data[pos + 1] << 8) | data[pos + 2];
        pos += 3;
        encoding[code] = _String(sid, strings);
      }
    }

    return encoding;
  }

  /// <summary>
  /// Reads which font DICT each glyph uses: format 0 lists one per glyph, format 3 gives ranges of
  /// glyphs with 16-bit starts and a sentinel, and CFF2's format 4 the same with 32-bit starts and
  /// 16-bit font DICT indices.
  /// </summary>
  private static ushort[] _ReadFdSelect(byte[] data, int pos, int glyphCount, bool strict = false, int fdCount = _MaxCff2FdCount) {
    var select = new ushort[glyphCount];
    var format = data[pos++];
    switch (format) {
      case 0:
        if (strict && pos + glyphCount > data.Length)
          throw new InvalidDataException($"An FDSelect of format 0 for {glyphCount} glyphs runs past the end of the table.");
        for (var gid = 0; gid < glyphCount && pos < data.Length; ++gid)
          select[gid] = data[pos++];
        break;
      case 3:
      case 4: {
        var wide = format == 4;
        var countSize = wide ? 4 : 2;
        var rangeSize = wide ? 6 : 3;
        var startSize = wide ? 4 : 2;
        if (pos + countSize > data.Length) {
          if (strict)
            throw new InvalidDataException($"An FDSelect of format {format} is cut off before its range count.");
          break;
        }

        var ranges = (int)_ReadUnsigned(data, pos, countSize);
        pos += countSize;
        if (strict && (ranges < 1 || (long)pos + (long)ranges * rangeSize + startSize > data.Length))
          throw new InvalidDataException($"An FDSelect of format {format} states {ranges} ranges, which do not fit in the table.");

        for (var r = 0; r < ranges && pos + rangeSize + startSize <= data.Length; ++r) {
          var first = (int)_ReadUnsigned(data, pos, startSize);
          if (strict && r == 0 && first != 0)
            throw new InvalidDataException($"The first FDSelect range starts at glyph {first} rather than zero.");
          if (r == 0)
            first = 0; // the first range must start at glyph zero; pdf.js recovers the same way
          var fd = (int)_ReadUnsigned(data, pos + startSize, wide ? 2 : 1);
          var next = (int)_ReadUnsigned(data, pos + rangeSize, startSize);
          if (strict && (fd >= fdCount || next <= first))
            throw new InvalidDataException($"FDSelect range {r} gives glyphs {first} to {next} font DICT {fd} of {fdCount}, which is not a range of a font that has them.");
          pos += rangeSize;
          for (var gid = first; gid < next && gid < glyphCount; ++gid)
            select[gid] = (ushort)fd;
        }
        break;
      }
      default:
        throw new InvalidDataException($"Unknown CFF FDSelect format {format}.");
    }

    if (strict)
      for (var gid = 0; gid < glyphCount; ++gid)
        if (select[gid] >= fdCount)
          throw new InvalidDataException($"FDSelect gives glyph {gid} font DICT {select[gid]}, and there are {fdCount}.");

    return select;
  }

  private static uint _ReadUnsigned(byte[] data, int pos, int size) {
    uint value = 0;
    for (var i = 0; i < size; ++i)
      value = (value << 8) | data[pos + i];
    return value;
  }

  private static string _String(int sid, string[] strings) {
    if (sid < CffStandardStrings.Count)
      return CffStandardStrings.Names[sid];

    var index = sid - CffStandardStrings.Count;
    return index < strings.Length ? strings[index] : $"sid{sid}";
  }

  private static double _Number(Dictionary<int, double[]> dict, int op, double fallback)
    => dict.TryGetValue(op, out var values) && values.Length > 0 && double.IsFinite(values[0]) ? values[0] : fallback;

  private static double _ReadReal(ReadOnlySpan<byte> dict, ref int pos) {
    var text = new StringBuilder();
    while (pos < dict.Length) {
      var b = dict[pos++];
      var done = false;
      foreach (var nibble in (ReadOnlySpan<int>)[b >> 4, b & 15]) {
        switch (nibble) {
          case <= 9:
            text.Append((char)('0' + nibble));
            break;
          case 10:
            text.Append('.');
            break;
          case 11:
            text.Append('E');
            break;
          case 12:
            text.Append("E-");
            break;
          case 14:
            text.Append('-');
            break;
          case 15:
            done = true;
            break;
        }

        if (done)
          break;
      }

      if (done)
        break;
    }

    return double.TryParse(text.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
  }
}

/// <summary>What one font DICT contributes to drawing its glyphs.</summary>
internal sealed record CffFontDict(double[] Matrix, CffIndex Subrs, double DefaultWidthX, double NominalWidthX) {

  /// <summary>The variation data a CFF2 Private DICT's <c>vsindex</c> selects for its glyphs' blends.</summary>
  public int VsIndex { get; init; }
}

/// <summary>A CFF INDEX: a count of objects and where in the font each one lies.</summary>
internal sealed class CffIndex {

  private readonly int[] _offsets;

  /// <summary>An INDEX with nothing in it.</summary>
  public static CffIndex Empty { get; } = new([], 0);

  private CffIndex(int[] offsets, int end) {
    this._offsets = offsets;
    this.End = end;
  }

  /// <summary>How many objects it holds.</summary>
  public int Count => Math.Max(this._offsets.Length - 1, 0);

  /// <summary>The first byte after the INDEX.</summary>
  public int End { get; }

  /// <summary>One object's bytes; out-of-range indices give nothing.</summary>
  public ReadOnlySpan<byte> Get(byte[] data, int index) {
    if ((uint)index >= (uint)this.Count)
      return [];

    var start = this._offsets[index];
    var end = this._offsets[index + 1];
    return end > start ? data.AsSpan(start, end - start) : [];
  }

  /// <summary>Reads an INDEX at a position, clamping offsets that run outside the data.</summary>
  /// <param name="data">The whole CFF table.</param>
  /// <param name="pos">Where the INDEX starts.</param>
  /// <param name="cff2">Whether the count is CFF2's 32-bit one rather than CFF's 16-bit one.</param>
  /// <param name="strict">Refuse an INDEX that is cut off or whose offsets run backwards, rather than clamping it.</param>
  /// <param name="what">Which INDEX it is, for the message a refusal carries.</param>
  public static CffIndex Read(byte[] data, int pos, bool cff2 = false, bool strict = false, string what = "") {
    var name = what.Length == 0 ? "CFF INDEX" : $"CFF {what} INDEX";
    var countSize = cff2 ? 4 : 2;
    if (pos < 0 || pos + countSize > data.Length) {
      if (strict)
        throw new InvalidDataException($"The {name} at {pos} is truncated: the table ends at {data.Length} before its count.");
      return new([], Math.Min(Math.Max(pos, 0), data.Length));
    }

    long count = 0;
    for (var i = 0; i < countSize; ++i)
      count = (count << 8) | data[pos + i];
    pos += countSize;
    if (count == 0)
      return new([], pos);

    if (pos >= data.Length)
      throw new InvalidDataException($"The {name} is truncated after its count of {count}.");

    var offSize = data[pos++];
    if (offSize is < 1 or > 4)
      throw new InvalidDataException($"Invalid CFF INDEX offset size {offSize}.");

    // Offsets count from the byte before the object data.
    var dataStart = pos + (count + 1) * offSize - 1;
    if (strict && dataStart + 1 > data.Length)
      throw new InvalidDataException($"The {name} is truncated: {count} objects need {(count + 1) * offSize} bytes of offsets and the table ends at {data.Length}.");
    if (count >= int.MaxValue / 4 || dataStart > data.Length + (long)int.MaxValue / 2)
      throw new InvalidDataException($"The {name} states {count} objects, more than any table holds.");

    var offsets = new int[count + 1];
    var previous = (int)Math.Min(dataStart, data.Length);
    for (var i = 0; i <= count; ++i) {
      long offset = 0;
      for (var j = 0; j < offSize; ++j)
        offset = (offset << 8) | (uint)(pos < data.Length ? data[pos++] : 0);

      if (strict) {
        if (i == 0 && offset != 1)
          throw new InvalidDataException($"The {name}'s first offset is {offset}, where the specification has it 1.");
        if (dataStart + offset < previous)
          throw new InvalidDataException($"The {name}'s object {i - 1} ends at {dataStart + offset}, before it starts at {previous}.");
        if (dataStart + offset > data.Length)
          throw new InvalidDataException($"The {name} is truncated: object {Math.Max(i - 1, 0)} runs to {dataStart + offset} and the table ends at {data.Length}.");
      }

      previous = (int)Math.Clamp(dataStart + offset, previous, data.Length);
      offsets[i] = previous;
    }

    return new(offsets, offsets[count]);
  }
}
