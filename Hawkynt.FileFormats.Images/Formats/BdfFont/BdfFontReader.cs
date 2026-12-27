using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.PcScreenFont;

namespace FileFormat.BdfFont;

/// <summary>Reads BDF fonts of versions 2.1 and 2.2.</summary>
/// <remarks>
/// Text is taken as Latin-1, so every byte of a name or comment survives being written again.
/// <para/>
/// Readers disagree on damaged files. As in the X server, the number of glyphs has to be the stated one and a
/// glyph has to have as many rows as its box is high, since either way something is missing or misplaced; the
/// short example in Adobe's own specification fails that. A row may be longer or shorter than the box is wide,
/// as both FreeType and the X server allow: what is missing is blank.
/// </remarks>
public static class BdfFontReader {

  /// <summary>Bitmaps up to this many bytes are drawn however short the file is.</summary>
  private const int _AlwaysAllowed = 1 << 20;

  /// <summary>Beyond that, how many bytes of bitmap one byte of the file may ask for.</summary>
  /// <remarks>A glyph takes some hundred bytes of text even when blank, so real fonts stay far below one.</remarks>
  private const int _MaximumExpansion = 16;

  public static BdfFontFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("BDF font not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static BdfFontFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static BdfFontFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static BdfFontFile FromSpan(ReadOnlySpan<byte> data) {
    var file = Parse(data, allowPartial: false, out var count);
    try {
      var cell = file.Cell;
      if (cell.IsEmpty)
        throw new InvalidDataException("No glyph of this font has a single pixel.");

      var (width, height) = PcScreenFontHeader.Sheet(cell.Width, cell.Height, count);
      if ((long)width * height / 8 * file.BitsPerPixel > _MaximumBitmap(data.Length))
        throw new InvalidDataException($"{count} glyphs in cells of {cell.Width}x{cell.Height} are more than {data.Length} bytes can describe.");
    } catch (OverflowException) {
      throw new InvalidDataException($"{count} glyphs with these boxes make a sheet too large to draw.");
    }

    return file;
  }

  private static long _MaximumBitmap(int fileSize) => Math.Max(_AlwaysAllowed, (long)fileSize * _MaximumExpansion);

  /// <summary>Reads a font, or as much of one as there is.</summary>
  /// <param name="data">The file or, with <paramref name="allowPartial"/>, its start.</param>
  /// <param name="allowPartial">Whether the data may end anywhere after the number of glyphs.</param>
  /// <param name="count">How many glyphs the file states.</param>
  internal static BdfFontFile Parse(ReadOnlySpan<byte> data, bool allowPartial, out int count) {
    var lines = new _Lines(data, allowPartial);
    if (!lines.Next() || !lines.Is("STARTFONT"u8))
      throw new InvalidDataException("A BDF font starts with STARTFONT and this does not.");

    var file = _ReadHeader(ref lines, out count);
    var glyphs = new List<BdfFontGlyph>();
    var budget = _MaximumBitmap(data.Length);
    for (;;) {
      if (!lines.Next()) {
        if (allowPartial)
          break;

        throw new InvalidDataException($"The font ends after {glyphs.Count} of {count} glyphs without ENDFONT.");
      }

      if (lines.Is("ENDFONT"u8)) {
        if (glyphs.Count != count)
          throw new InvalidDataException($"The font states {count} glyphs and holds {glyphs.Count}.");

        break;
      }

      if (!lines.Is("STARTCHAR"u8))
        throw lines.Unexpected("STARTCHAR or ENDFONT");
      if (glyphs.Count == count)
        throw new InvalidDataException($"The font holds more than the {count} glyphs it states.");
      if (_ReadGlyph(ref lines, file.BitsPerPixel, ref budget) is not { } glyph) {
        if (allowPartial)
          break;

        throw new InvalidDataException($"The font ends within glyph {glyphs.Count} of {count}.");
      }

      glyphs.Add(glyph);
    }

    return file with { Glyphs = glyphs, Comments = lines.Comments };
  }

  private static BdfFontFile _ReadHeader(ref _Lines lines, out int count) {
    var file = new BdfFontFile { Version = lines.Text() };
    var metrics = default(BdfFontMetrics);
    var (hasName, hasSize, hasBox) = (false, false, false);

    while (lines.Next())
      if (lines.Is("FONT"u8)) {
        file = file with { FontName = lines.Text() };
        hasName = true;
      } else if (lines.Is("SIZE"u8)) {
        file = file with {
          PointSize = lines.Number(),
          ResolutionX = lines.Integer(),
          ResolutionY = lines.Integer(),
          BitsPerPixel = lines.HasMore ? lines.Integer() : 1,
        };
        if (file.BitsPerPixel is not (1 or 2 or 4 or 8))
          throw new InvalidDataException($"A BDF font has 1, 2, 4 or 8 bits to a pixel, not {file.BitsPerPixel}.");

        hasSize = true;
      } else if (lines.Is("FONTBOUNDINGBOX"u8)) {
        file = file with { BoundingBox = lines.Box() };
        hasBox = true;
      } else if (lines.Is("CONTENTVERSION"u8))
        file = file with { ContentVersion = lines.Integer() };
      else if (lines.Is("METRICSSET"u8)) {
        file = file with { MetricsSet = lines.Integer() };
        if (file.MetricsSet is not (0 or 1 or 2))
          throw new InvalidDataException($"METRICSSET is 0, 1 or 2, not {file.MetricsSet}.");
      } else if (lines.Is("STARTPROPERTIES"u8))
        file = file with { Properties = _ReadProperties(ref lines) };
      else if (lines.Is("CHARS"u8)) {
        if (!hasName || !hasSize || !hasBox)
          throw new InvalidDataException($"The font has no {(!hasName ? "FONT" : !hasSize ? "SIZE" : "FONTBOUNDINGBOX")} line.");

        count = lines.Integer();
        if (count < 1)
          throw new InvalidDataException($"A font of {count} glyphs cannot be drawn.");

        return file with { Metrics = metrics };
      } else if (!_ReadMetric(ref lines, ref metrics))
        throw lines.Unexpected("a line about the whole font");

    throw new InvalidDataException("The font ends before its glyphs.");
  }

  private static List<BdfFontProperty> _ReadProperties(ref _Lines lines) {
    // The number of properties is stated too, but they have an end of their own and files miscount them.
    var properties = new List<BdfFontProperty>();
    while (lines.Next()) {
      if (lines.Is("ENDPROPERTIES"u8))
        return properties;

      var name = lines.Keyword;
      var value = lines.Text();
      if (!value.StartsWith('"')) {
        properties.Add(new(name, value, false));
        continue;
      }

      if (value.Length < 2 || !value.EndsWith('"'))
        throw new InvalidDataException($"The value of property {name} has no closing quotation mark.");

      properties.Add(new(name, value[1..^1].Replace("\"\"", "\""), true));
    }

    throw new InvalidDataException("The font ends before ENDPROPERTIES.");
  }

  private static bool _ReadMetric(ref _Lines lines, ref BdfFontMetrics metrics) {
    if (lines.Is("SWIDTH"u8))
      metrics = metrics with { ScalableWidth = lines.Vector() };
    else if (lines.Is("DWIDTH"u8))
      metrics = metrics with { DeviceWidth = lines.Vector() };
    else if (lines.Is("SWIDTH1"u8))
      metrics = metrics with { VerticalScalableWidth = lines.Vector() };
    else if (lines.Is("DWIDTH1"u8))
      metrics = metrics with { VerticalDeviceWidth = lines.Vector() };
    else if (lines.Is("VVECTOR"u8))
      metrics = metrics with { VerticalOrigin = lines.Vector() };
    else
      return false;

    return true;
  }

  /// <summary>Reads one glyph up to its <c>ENDCHAR</c>, or returns <c>null</c> where the data ends first.</summary>
  private static BdfFontGlyph? _ReadGlyph(ref _Lines lines, int bitsPerPixel, ref long budget) {
    var name = lines.Text();
    var metrics = default(BdfFontMetrics);
    int? encoding = null, alternate = null;
    ushort? attributes = null;
    BdfFontBox? box = null;

    while (lines.Next()) {
      if (lines.Is("ENCODING"u8)) {
        encoding = lines.Integer();
        alternate = lines.HasMore ? lines.Integer() : null;
      } else if (lines.Is("BBX"u8))
        box = lines.Box();
      else if (lines.Is("ATTRIBUTES"u8))
        attributes = lines.Hexadecimal();
      else if (lines.Is("BITMAP"u8) || lines.Is("ENDCHAR"u8)) {
        if (encoding is not { } character)
          throw new InvalidDataException($"Glyph '{name}' has no ENCODING.");
        if (box is not { } size)
          throw new InvalidDataException($"Glyph '{name}' has no BBX.");

        var length = size.IsEmpty ? 0 : (long)size.Stride(bitsPerPixel) * size.Height;
        budget -= length;
        if (budget < 0)
          throw new InvalidDataException($"Glyph '{name}' of {size.Width}x{size.Height} is more than the file can describe.");

        var bitmap = length == 0 ? [] : new byte[length];
        if (lines.Is("BITMAP"u8)) {
          if (!_ReadBitmap(ref lines, name, size, bitsPerPixel, bitmap))
            return null;
        } else if (length != 0)
          throw new InvalidDataException($"Glyph '{name}' has no BITMAP.");

        return new() {
          Name = name,
          Encoding = character,
          AlternateEncoding = alternate,
          Metrics = metrics,
          Box = size,
          Attributes = attributes,
          Bitmap = bitmap,
        };
      } else if (!_ReadMetric(ref lines, ref metrics))
        throw lines.Unexpected($"a line about glyph '{name}'");
    }

    return null;
  }

  private static bool _ReadBitmap(ref _Lines lines, string name, BdfFontBox box, int bitsPerPixel, byte[] bitmap) {
    var stride = box.IsEmpty ? 0 : box.Stride(bitsPerPixel);
    var spare = stride * 8 - (long)box.Width * bitsPerPixel;
    for (var row = 0; lines.Next(); ++row) {
      if (lines.Is("ENDCHAR"u8)) {
        if (bitmap.Length != 0 && row != box.Height)
          throw new InvalidDataException($"Glyph '{name}' is {box.Height} rows high and has {row}.");

        return true;
      }

      // A glyph without pixels may still be given rows; there is nothing in them.
      if (bitmap.Length == 0)
        continue;
      if (row >= box.Height)
        throw new InvalidDataException($"Glyph '{name}' has more than its {box.Height} rows.");

      var target = bitmap.AsSpan(row * stride, stride);
      if (!lines.Row(target))
        throw new InvalidDataException($"Row {row} of glyph '{name}' is not hexadecimal.");

      target[^1] &= (byte)(0xFF << (int)spare);
    }

    return false;
  }

  /// <summary>Walks the lines, and the values within the one it stands on.</summary>
  private ref struct _Lines(ReadOnlySpan<byte> data, bool allowPartial) {
    private readonly bool _allowPartial = allowPartial;
    private ReadOnlySpan<byte> _data = data;
    private ReadOnlySpan<byte> _keyword;
    private ReadOnlySpan<byte> _rest;
    private readonly List<string> _comments = [];

    /// <summary>The comments met so far.</summary>
    public readonly IReadOnlyList<string> Comments => this._comments;

    public readonly string Keyword => Encoding.Latin1.GetString(this._keyword);

    public readonly bool HasMore => !this._rest.IsEmpty;

    public readonly bool Is(ReadOnlySpan<byte> keyword) => this._keyword.SequenceEqual(keyword);

    /// <summary>Moves on to the next line that says something, keeping comments.</summary>
    /// <remarks>FreeType also passes over lines that start with a number sign.</remarks>
    public bool Next() {
      while (!this._data.IsEmpty) {
        var end = this._data.IndexOfAny((byte)'\n', (byte)'\r');
        if (end < 0 && this._allowPartial)
          return false;

        var line = _Trim(end < 0 ? this._data : this._data[..end]);
        this._data = end < 0 ? [] : this._data[(end + 1)..];
        if (line.IsEmpty || line[0] == '#')
          continue;

        if (line.StartsWith("COMMENT"u8)) {
          var text = line["COMMENT".Length..];
          this._comments.Add(Encoding.Latin1.GetString(text.IsEmpty || !_IsBlank(text[0]) ? text : text[1..]));
          continue;
        }

        this._rest = line;
        this._keyword = this._Token();
        return true;
      }

      return false;
    }

    /// <summary>All of the line behind its keyword.</summary>
    public readonly string Text() => Encoding.Latin1.GetString(this._rest);

    public int Integer() {
      var token = this._Token();
      return int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
        ? value
        : throw this._NotANumber(token);
    }

    public double Number() {
      var token = this._Token();
      return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
        ? value
        : throw this._NotANumber(token);
    }

    public ushort Hexadecimal() {
      var token = this._Token();
      return ushort.TryParse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
        ? value
        : throw this._NotANumber(token);
    }

    public BdfFontVector Vector() => new(this.Number(), this.Number());

    public BdfFontBox Box() {
      var box = new BdfFontBox(this.Integer(), this.Integer(), this.Integer(), this.Integer());
      if (box.Width < 0 || box.Height < 0)
        throw new InvalidDataException($"{this.Keyword} states a size of {box.Width}x{box.Height}.");

      return box;
    }

    /// <summary>Reads the line as one row of a bitmap, or says that it is not hexadecimal.</summary>
    public readonly bool Row(Span<byte> target) {
      var digits = this._keyword;
      if (this.HasMore)
        return false;

      for (var i = 0; i < digits.Length; ++i) {
        var digit = _Digit(digits[i]);
        if (digit < 0)
          return false;

        if (i >> 1 < target.Length)
          target[i >> 1] |= (byte)((i & 1) == 0 ? digit << 4 : digit);
      }

      return true;
    }

    public readonly InvalidDataException Unexpected(string expected)
      => new($"The font has '{this.Keyword}' where {expected} belongs.");

    private static int _Digit(byte character) => character switch {
      >= (byte)'0' and <= (byte)'9' => character - '0',
      >= (byte)'A' and <= (byte)'F' => character - 'A' + 10,
      >= (byte)'a' and <= (byte)'f' => character - 'a' + 10,
      _ => -1,
    };

    private readonly InvalidDataException _NotANumber(ReadOnlySpan<byte> token)
      => new($"{this.Keyword} has '{Encoding.Latin1.GetString(token)}' where a number belongs.");

    private ReadOnlySpan<byte> _Token() {
      var end = this._rest.IndexOfAny((byte)' ', (byte)'\t');
      var token = end < 0 ? this._rest : this._rest[..end];
      this._rest = end < 0 ? [] : _Trim(this._rest[end..]);
      return token;
    }

    private static bool _IsBlank(byte character) => character is (byte)' ' or (byte)'\t';

    private static ReadOnlySpan<byte> _Trim(ReadOnlySpan<byte> text) => text.Trim(" \t"u8);
  }
}
