using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.AmiraMesh;

/// <summary>One node of the <c>Parameters</c> tree: a name with either a value or nested children.</summary>
internal sealed record AmiraMeshParameter(string Name, string Value, IReadOnlyList<AmiraMeshParameter> Children) {

  /// <summary>The value without its surrounding quotes.</summary>
  public string Unquoted => this.Value.Trim().Trim('"').Trim();

  public AmiraMeshParameter? Find(string name) {
    foreach (var child in this.Children)
      if (string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
        return child;

    return null;
  }
}

/// <summary>One data definition line, e.g. <c>Lattice { float[3] Data } @1(HxZip,1234)</c>.</summary>
internal sealed record AmiraMeshDataDefinition(
  string Location,
  string TypeName,
  int Components,
  string Name,
  int Index,
  string? CompressionName,
  long CompressedLength
) {

  /// <summary>Bytes per component, or 0 for a type this reader does not know the width of.</summary>
  public int ComponentSize => AmiraMeshHeader.SizeOf(this.TypeName);
}

/// <summary>The parsed text header of an AmiraMesh/Avizo file: the designation line, the locations, the parameters and the data definitions.</summary>
/// <remarks>
/// The grammar is taken from ahds' <c>grammar.py</c> (Apache-2.0) and T. Weinkauf's AmiraMesh notes
/// (public domain), recast as a hand-written scanner: the header runs from the designation line to the
/// first line that is just <c>@n</c>, which starts the first data section.
/// </remarks>
internal sealed class AmiraMeshHeader {

  /// <summary>How deeply <c>Parameters</c> may nest before the header is refused as malformed.</summary>
  private const int _MAX_DEPTH = 64;

  /// <summary>The program name on the designation line: <c>AmiraMesh</c> or <c>Avizo</c>.</summary>
  public string FileType { get; private init; } = "";

  public AmiraMeshEncoding Encoding { get; private init; }
  public string Version { get; private init; } = "";

  /// <summary>Whether the designation line carries <c>&lt;hxsurface&gt;</c>.</summary>
  public bool IsHxSurface { get; private init; }

  /// <summary>Every <c>define</c> (and <c>nName</c>) with its sizes, in header order.</summary>
  public Dictionary<string, long[]> Locations { get; } = new(StringComparer.Ordinal);

  public List<AmiraMeshParameter> Parameters { get; } = [];
  public List<AmiraMeshDataDefinition> Data { get; } = [];

  /// <summary>Offset of the <c>@</c> that opens the first data section, or -1 when the header was not followed by one.</summary>
  public int DataStart { get; private set; } = -1;

  /// <summary>Whether <paramref name="header"/> starts with <c># AmiraMesh</c> or <c># Avizo</c>.</summary>
  public static bool HasSignature(ReadOnlySpan<byte> header)
    => header.StartsWith("# AmiraMesh"u8) || header.StartsWith("# Avizo"u8);

  /// <summary>Bytes per component of a header type name; 0 when unknown.</summary>
  public static int SizeOf(string typeName) => typeName switch {
    "byte" or "ubyte" or "char" => 1,
    "short" or "ushort" => 2,
    "int" or "uint" or "float" => 4,
    "double" or "long" or "ulong" or "uint64" or "complex" => 8,
    _ => 0,
  };

  public static AmiraMeshDataType? TypeOf(string typeName) => typeName switch {
    "byte" or "ubyte" => AmiraMeshDataType.Byte,
    "short" => AmiraMeshDataType.Short,
    "ushort" => AmiraMeshDataType.UShort,
    "int" => AmiraMeshDataType.Int,
    "uint" => AmiraMeshDataType.UInt,
    "float" => AmiraMeshDataType.Float,
    "double" => AmiraMeshDataType.Double,
    _ => null,
  };

  /// <summary>Finds the first line that is just <c>@n</c>; -1 when there is none.</summary>
  public static int FindDataStart(ReadOnlySpan<byte> data) {
    var from = 0;
    while (from < data.Length) {
      var at = data[from..].IndexOf("\n@"u8);
      if (at < 0)
        return -1;

      var candidate = from + at + 1;
      var digits = candidate + 1;
      while (digits < data.Length && data[digits] is >= (byte)'0' and <= (byte)'9')
        ++digits;

      if (digits > candidate + 1 && (digits == data.Length || data[digits] is (byte)'\n' or (byte)'\r'))
        return candidate;

      from = candidate;
    }

    return -1;
  }

  /// <summary>Parses the header at the start of <paramref name="data"/>; a buffer holding only the header is enough.</summary>
  public static AmiraMeshHeader Parse(ReadOnlySpan<byte> data) {
    if (!HasSignature(data))
      throw new InvalidDataException("Not an AmiraMesh file: it does not start with '# AmiraMesh' or '# Avizo'.");

    var dataStart = FindDataStart(data);
    var text = System.Text.Encoding.Latin1.GetString(dataStart < 0 ? data : data[..dataStart]);
    var firstLineEnd = text.IndexOf('\n');
    var designation = (firstLineEnd < 0 ? text : text[..firstLineEnd]).Trim();

    AmiraMeshEncoding? encoding = null;
    var version = "";
    var hxSurface = false;
    var tokens = designation[1..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
    foreach (var token in tokens)
      switch (token) {
        case "BINARY-LITTLE-ENDIAN": encoding = AmiraMeshEncoding.BinaryLittleEndian; break;
        case "BINARY": encoding = AmiraMeshEncoding.BinaryBigEndian; break;
        case "ASCII": encoding = AmiraMeshEncoding.Ascii; break;
        case "<hxsurface>": hxSurface = true; break;
        default:
          if (version.Length == 0 && double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            version = token;
          break;
      }

    if (encoding is not { } known)
      throw new InvalidDataException($"AmiraMesh designation line names no BINARY, BINARY-LITTLE-ENDIAN or ASCII format: '{designation}'.");

    var header = new AmiraMeshHeader {
      FileType = tokens[0],
      Encoding = known,
      Version = version,
      IsHxSurface = hxSurface,
      DataStart = dataStart,
    };

    var scanner = new Scanner(text, firstLineEnd < 0 ? text.Length : firstLineEnd + 1);
    header._ParseBody(ref scanner);
    return header;
  }

  private void _ParseBody(ref Scanner s) {
    while (true) {
      s.SkipWhitespace();
      if (s.AtEnd)
        return;

      if (s.Peek == '#') {
        s.SkipLine();
        continue;
      }

      var word = s.ReadWord();
      if (word.Length == 0) {
        s.SkipLine();
        continue;
      }

      switch (word) {
        case "define": {
          s.SkipSpaces();
          var name = s.ReadWord();
          var sizes = s.ReadNumbersOnLine();
          if (name.Length > 0 && sizes.Count > 0)
            this.Locations.TryAdd(name, sizes.ToArray());
          continue;
        }
        case "Parameters":
        case "Materials": {
          s.SkipWhitespace();
          if (s.AtEnd || s.Peek != '{')
            throw new InvalidDataException($"AmiraMesh '{word}' is not followed by '{{'.");

          s.Advance();
          var children = _ParseList(ref s, 1);
          if (word == "Parameters")
            this.Parameters.AddRange(children);
          else
            this.Parameters.Add(new(word, "", children));
          continue;
        }
      }

      s.SkipSpaces();
      if (!s.AtEnd && s.Peek == '{') {
        s.Advance();
        this._ParseDataDefinition(ref s, word);
        continue;
      }

      // "nNodes 40499": the older spelling of a one-dimensional define.
      if (word.Length > 1 && word[0] == 'n') {
        var sizes = s.ReadNumbersOnLine();
        if (sizes.Count == 1)
          this.Locations.TryAdd(word[1..], sizes.ToArray());
        continue;
      }

      s.SkipLine();
    }
  }

  private void _ParseDataDefinition(ref Scanner s, string location) {
    s.SkipWhitespace();
    var type = s.ReadWord();
    var components = 1;
    var bracket = type.IndexOf('[');
    string? count = null;
    if (bracket >= 0) {
      count = type[(bracket + 1)..].TrimEnd(']');
      type = type[..bracket];
    } else {
      s.SkipSpaces();
      if (!s.AtEnd && s.Peek == '[') {
        s.Advance();
        count = s.ReadUntil(']');
        s.Advance();
      }
    }

    if (count != null && (!int.TryParse(count.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out components) || components < 1))
      throw new InvalidDataException($"AmiraMesh data definition on '{location}' has an invalid component count '{count}'.");

    s.SkipWhitespace();
    var name = s.ReadWord();
    s.SkipWhitespace();
    if (s.AtEnd || s.Peek != '}')
      throw new InvalidDataException($"AmiraMesh data definition on '{location}' is not closed by '}}'.");

    s.Advance();
    var rest = s.ReadLine();
    var at = rest.IndexOf('@');
    if (at < 0)
      return;

    var end = at + 1;
    while (end < rest.Length && char.IsAsciiDigit(rest[end]))
      ++end;

    if (end == at + 1 || !int.TryParse(rest.AsSpan(at + 1, end - at - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
      return;

    string? compression = null;
    long compressedLength = -1;
    var open = rest.IndexOf('(', end);
    if (open >= 0) {
      var close = rest.IndexOf(')', open);
      var inner = (close < 0 ? rest[(open + 1)..] : rest[(open + 1)..close]).Split(',');
      compression = inner[0].Trim();
      if (inner.Length < 2 || !long.TryParse(inner[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out compressedLength))
        throw new InvalidDataException($"AmiraMesh data pointer '@{index}({compression}…)' carries no compressed length.");
    }

    this.Data.Add(new(location, type, components, name, index, compression, compressedLength));
  }

  private static List<AmiraMeshParameter> _ParseList(ref Scanner s, int depth) {
    if (depth > _MAX_DEPTH)
      throw new InvalidDataException("AmiraMesh Parameters nest too deeply.");

    var result = new List<AmiraMeshParameter>();
    while (true) {
      s.SkipWhitespace();
      while (!s.AtEnd && s.Peek == ',') {
        s.Advance();
        s.SkipWhitespace();
      }

      if (s.AtEnd)
        throw new InvalidDataException("AmiraMesh Parameters block is not closed.");

      switch (s.Peek) {
        case '}':
          s.Advance();
          return result;
        case '#':
          s.SkipLine();
          continue;
      }

      var name = s.Peek == '"' ? s.ReadQuoted() : s.ReadWord();
      if (name.Length == 0) {
        s.Advance();
        continue;
      }

      s.SkipSpaces();
      if (!s.AtEnd && s.Peek == '{') {
        s.Advance();
        result.Add(new(name, "", _ParseList(ref s, depth + 1)));
        continue;
      }

      result.Add(new(name, s.ReadValue(), []));
    }
  }

  /// <summary>A forward-only cursor over the header text.</summary>
  private ref struct Scanner(string text, int position) {
    private readonly string _text = text;
    private int _position = position;

    public readonly bool AtEnd => this._position >= this._text.Length;
    public readonly char Peek => this._text[this._position];
    public void Advance() => ++this._position;

    public void SkipSpaces() {
      while (!this.AtEnd && this.Peek is ' ' or '\t')
        ++this._position;
    }

    public void SkipWhitespace() {
      while (!this.AtEnd && char.IsWhiteSpace(this.Peek))
        ++this._position;
    }

    public void SkipLine() {
      var end = this._text.IndexOf('\n', this._position);
      this._position = end < 0 ? this._text.Length : end + 1;
    }

    public string ReadLine() {
      var end = this._text.IndexOf('\n', this._position);
      if (end < 0)
        end = this._text.Length;

      var line = this._text[this._position..end];
      this._position = Math.Min(this._text.Length, end + 1);
      return line;
    }

    public string ReadUntil(char stop) {
      var start = this._position;
      while (!this.AtEnd && this.Peek != stop && this.Peek != '\n')
        ++this._position;

      return this._text[start..this._position];
    }

    public string ReadWord() {
      var start = this._position;
      while (!this.AtEnd && !char.IsWhiteSpace(this.Peek) && this.Peek is not ('{' or '}' or '"' or ',' or '=' or '(' or ')' or '@'))
        ++this._position;

      return this._text[start..this._position];
    }

    public string ReadQuoted() {
      var start = ++this._position;
      while (!this.AtEnd && this.Peek != '"')
        ++this._position;

      var value = this._text[start..this._position];
      if (!this.AtEnd)
        ++this._position;

      return value;
    }

    /// <summary>A parameter value: everything up to a comma, a line end or a closing brace, honouring quotes.</summary>
    public string ReadValue() {
      var builder = new StringBuilder();
      while (!this.AtEnd) {
        var c = this.Peek;
        if (c is ',' or '\n' or '}')
          break;

        if (c == '"') {
          builder.Append('"').Append(this.ReadQuoted()).Append('"');
          continue;
        }

        builder.Append(c);
        ++this._position;
      }

      return builder.ToString().Trim();
    }

    public List<long> ReadNumbersOnLine() {
      var result = new List<long>();
      while (true) {
        this.SkipSpaces();
        if (this.AtEnd || this.Peek is '\n' or '\r')
          break;

        var word = this.ReadWord();
        if (word.Length == 0 || !long.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)) {
          this.SkipLine();
          return [];
        }

        result.Add(value);
      }

      this.SkipLine();
      return result;
    }
  }
}
