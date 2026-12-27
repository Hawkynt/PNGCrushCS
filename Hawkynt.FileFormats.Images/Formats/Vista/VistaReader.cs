using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Vista;

/// <summary>Reads Vista data files (Vfile) and Vista plain files (Vplain).</summary>
public static class VistaReader {

  /// <summary>The longest attribute name Vista takes.</summary>
  private const int _LONGEST_NAME = 256;

  /// <summary>How deep lists may nest before the bytes are taken for something else.</summary>
  private const int _DEEPEST = 64;

  public static VistaFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Vista file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static VistaFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static VistaFile FromSpan(ReadOnlySpan<byte> data) {
    if (!data.StartsWith("V-data"u8))
      return _Plain(data);

    var cursor = new _Cursor(data);
    var tree = _Tree(ref cursor);
    var start = cursor.Position;
    var end = (long)start;
    var attributes = _Fill(tree, data, start, ref end);
    return new() { Attributes = attributes };
  }

  /// <summary>The top-level image objects of a Vfile's text, without their data; null where the text is not whole.</summary>
  internal static List<VistaImage>? HeaderImages(ReadOnlySpan<byte> data) {
    try {
      if (!data.StartsWith("V-data"u8))
        return [VistaImage.Of((VistaObject)_Plain(data).Attributes[0].Value)];

      var cursor = new _Cursor(data);
      var images = new List<VistaImage>();
      var end = 0L;
      foreach (var node in _Tree(ref cursor))
        if (node.Type == "image")
          images.Add(VistaImage.Of(new("image", _Fill(node.Children!, [], 0, ref end), []), checkData: false));

      return images;
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>An attribute or object as the text has it, before its data is fetched.</summary>
  private sealed record _Node(string Name, string? Text, string? Type, List<_Node>? Children, long Data = -1, long Length = -1);

  /// <summary>Reads the text tree up to and including the delimiter.</summary>
  private static List<_Node> _Tree(ref _Cursor cursor) {
    cursor.Expect("V-data"u8, "Vista data file header not found.");
    if (cursor.Number() is not { } version)
      throw new InvalidDataException("Vista data file header has no version.");

    if (version != 2)
      throw new InvalidDataException(version == 1 ? "Vista data file of version 1, obsolete; Vista's v1to2 converts it." : $"Vista data file of version {version}, not 2.");

    var tree = _List(ref cursor, 0);

    // The delimiter: white space up to a form feed, then a line feed.
    while (true) {
      var c = cursor.Next() ?? throw new InvalidDataException("Vista data file delimiter not found.");
      if (c == '\f')
        break;

      if (!char.IsWhiteSpace((char)(c & 0x7F)))
        throw new InvalidDataException("Vista data file delimiter not found.");
    }

    if (cursor.Next() != '\n')
      throw new InvalidDataException("Vista data file delimiter not found.");

    return tree;
  }

  private static List<_Node> _List(ref _Cursor cursor, int depth) {
    if (depth > _DEEPEST)
      throw new InvalidDataException("Vista attribute lists nest too deep.");

    if (cursor.NonSpace() != '{')
      throw new InvalidDataException("Vista attribute list: missing {.");

    var list = new List<_Node>();
    while (true) {
      cursor.SkipSpace();
      var name = cursor.Name(_LONGEST_NAME);
      if (name.Length == 0)
        break;

      if (cursor.NonSpace() != ':')
        throw new InvalidDataException($"Vista attribute {name} has no ':'.");

      var first = cursor.NonSpace() ?? throw new InvalidDataException($"Vista attribute {name} has no value.");
      if (first == '{') {
        cursor.Back();
        list.Add(new(name, null, null, _List(ref cursor, depth + 1)));
        continue;
      }

      var text = cursor.String(first, name);
      cursor.SkipBlanks();
      if (cursor.Peek() == '{') {
        var children = _List(ref cursor, depth + 1);
        long Take(string key) {
          var at = children.FindIndex(n => n.Name == key && n.Text != null);
          if (at < 0)
            return -1;

          var value = children[at].Text!;
          children.RemoveAt(at);
          return long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number >= 0
            ? number
            : throw new InvalidDataException($"Vista {name} attribute's {key} attribute incorrect.");
        }

        var data = Take("data");
        var length = Take("length");
        if ((data < 0) != (length < 0))
          throw new InvalidDataException($"Vista {name} attribute has {(data < 0 ? "length" : "data")} but not {(data < 0 ? "data" : "length")}.");

        list.Add(new(name, null, text, children, data, length));
      } else
        list.Add(new(name, text, null, null));
    }

    if (cursor.NonSpace() != '}')
      throw new InvalidDataException("Vista attribute list: missing }.");

    return list;
  }

  /// <summary>Turns the text tree into values, fetching every object's data in the order Vista does.</summary>
  private static List<VistaAttribute> _Fill(List<_Node> nodes, ReadOnlySpan<byte> file, int start, ref long end) {
    var result = new List<VistaAttribute>();
    foreach (var node in nodes) {
      if (node.Text != null) {
        result.Add(new(node.Name, new VistaText(node.Text)));
        continue;
      }

      if (node.Type == null) {
        result.Add(new(node.Name, new VistaList(_Fill(node.Children!, file, start, ref end))));
        continue;
      }

      byte[] data = [];
      if (node.Data >= 0) {
        if (node.Data < end - start)
          throw new InvalidDataException($"Vista {node.Name} attribute's data lies before the end of an earlier block.");

        if (node.Data + node.Length > file.Length - start)
          throw new InvalidDataException($"Vista {node.Name} data ({node.Length} bytes at {node.Data}) runs past the end of the file.");

        data = file.Slice((int)(start + node.Data), (int)node.Length).ToArray();
        end = start + node.Data + node.Length;
      }

      var children = _Fill(node.Children!, file, start, ref end);
      var value = new VistaObject(node.Type, children, data);
      if (node.Type == "image")
        VistaImage.Of(value);

      result.Add(new(node.Name, value));
    }

    return result;
  }

  /// <summary>Reads a Vplain file as <c>VReadPlain</c> does.</summary>
  private static VistaFile _Plain(ReadOnlySpan<byte> data) {
    var tokens = new _Tokens(data);
    var repnName = tokens.Next() ?? throw new InvalidDataException("Not a Vista file: empty.");
    var repn = VistaRepresentations.Parse(repnName) ?? throw new InvalidDataException($"Not a Vista file: \"{_Shown(repnName)}\" is neither V-data nor a representation.");
    var (bands, rows, columns) = (_Size(ref tokens, "bands"), _Size(ref tokens, "rows"), _Size(ref tokens, "columns"));
    var count = (long)bands * rows * columns;
    if (count > data.Length / 2 + 1)
      throw new InvalidDataException($"Vista plain file states {count} pixels, more than its {data.Length} bytes can hold.");

    var range = VistaRepresentations.Range(repn);
    var values = new double[count];
    for (var i = 0L; i < count; ++i) {
      var token = tokens.Next() ?? throw new InvalidDataException("Vista plain file: unexpected end.");
      if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        throw new InvalidDataException($"Vista plain file: bad pixel value: {_Shown(token)}.");

      // VConvertImageCopy: clamped, then rounded to the nearest integer, halves to even.
      values[i] = range is var (lowest, highest) ? Math.Round(Math.Clamp(value, lowest, highest), MidpointRounding.ToEven) : value;
    }

    if (tokens.Next() != null)
      throw new InvalidDataException("Vista plain file continues beyond expected end.");

    var image = new VistaObject("image", VistaImage.Attributes(bands, rows, columns, repn), VistaImage.Pack(repn, values));
    return new() { IsPlain = true, Attributes = [new("image", image)] };
  }

  private static int _Size(ref _Tokens tokens, string what) {
    var token = tokens.Next() ?? throw new InvalidDataException("Vista plain file ends in its header.");
    return int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) && value >= 1
      ? value
      : throw new InvalidDataException($"Vista plain file: bad number of {what}: {_Shown(token)}.");
  }

  private static string _Shown(string token) => token.Length > 32 ? token[..32] + "..." : token;

  /// <summary>Vplain's tokens: white space between, <c>#</c> to the end of a line a comment.</summary>
  private ref struct _Tokens(ReadOnlySpan<byte> data) {

    private readonly ReadOnlySpan<byte> _data = data;
    private int _at;

    public string? Next() {
      while (true) {
        while (this._at < this._data.Length && char.IsWhiteSpace((char)this._data[this._at]))
          ++this._at;

        if (this._at >= this._data.Length)
          return null;

        if (this._data[this._at] != '#')
          break;

        var end = this._data[this._at..].IndexOf((byte)'\n');
        if (end < 0)
          return null;

        this._at += end + 1;
      }

      var start = this._at;
      while (this._at < this._data.Length && !char.IsWhiteSpace((char)this._data[this._at]))
        ++this._at;

      // VReadPlain keeps 31 characters of a token.
      return Encoding.Latin1.GetString(this._data[start..Math.Min(this._at, start + 31)]);
    }
  }

  /// <summary>Reads bytes as Vista's <c>fscanf</c> calls do.</summary>
  internal ref struct _Cursor(ReadOnlySpan<byte> data) {

    private readonly ReadOnlySpan<byte> _data = data;

    public int Position;

    public readonly byte? Peek() => this.Position < this._data.Length ? this._data[this.Position] : null;

    public byte? Next() => this.Position < this._data.Length ? this._data[this.Position++] : null;

    public void Back() => --this.Position;

    public void SkipSpace() {
      while (this.Position < this._data.Length && char.IsWhiteSpace((char)this._data[this.Position]))
        ++this.Position;
    }

    public void SkipBlanks() {
      while (this.Position < this._data.Length && this._data[this.Position] is (byte)' ' or (byte)'\t')
        ++this.Position;
    }

    public byte? NonSpace() {
      this.SkipSpace();
      return this.Next();
    }

    public void Expect(ReadOnlySpan<byte> text, string error) {
      if (!this._data[this.Position..].StartsWith(text))
        throw new InvalidDataException(error);

      this.Position += text.Length;
    }

    public long? Number() {
      this.SkipSpace();
      var start = this.Position;
      if (this.Peek() is (byte)'-' or (byte)'+')
        ++this.Position;

      while (this.Peek() is { } c && char.IsAsciiDigit((char)c) && this.Position - start < 12)
        ++this.Position;

      return long.TryParse(this._data[start..this.Position], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>An attribute name: <c>%[^}: \t\n]</c>.</summary>
    public string Name(int longest) {
      var start = this.Position;
      while (this.Peek() is { } c && c is not ((byte)'}' or (byte)':' or (byte)' ' or (byte)'\t' or (byte)'\n'))
        if (++this.Position - start > longest)
          throw new InvalidDataException("Vista attribute name is too long.");

      return Encoding.Latin1.GetString(this._data[start..this.Position]);
    }

    /// <summary>A string whose first character has been read: quoted, with escapes, or up to white space.</summary>
    public string String(byte first, string name) {
      var text = new StringBuilder();
      if (first != '"') {
        text.Append((char)first);
        while (this.Peek() is { } c && !char.IsWhiteSpace((char)c)) {
          text.Append((char)c);
          ++this.Position;
        }

        return text.ToString();
      }

      while (true) {
        var c = this.Next() ?? throw new InvalidDataException($"Vista file ends in the {name} attribute.");
        if (c == '"')
          return text.ToString();

        if (c == '\\') {
          c = this.Next() ?? throw new InvalidDataException($"Vista file ends in the {name} attribute.");
          if (c == '\n')
            continue;

          if (c == 'n')
            c = (byte)'\n';
        }

        text.Append((char)c);
      }
    }
  }
}
