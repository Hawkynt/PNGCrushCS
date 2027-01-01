using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Sng;

internal enum SngTokenKind { End, Word, Punctuation, String }

/// <summary>A token of the text. Its characters are the bytes of the file, Latin-1.</summary>
internal readonly record struct SngToken(SngTokenKind Kind, string Text) {

  public bool IsString => this.Kind == SngTokenKind.String;

  public bool Is(string text) => this.Kind is SngTokenKind.Word or SngTokenKind.Punctuation && this.Text == text;
}

/// <summary>Cuts the text of a <see cref="SngFile"/> into tokens, and reads the data between them.</summary>
internal ref struct SngTokenizer(ReadOnlySpan<byte> text) {

  private readonly ReadOnlySpan<byte> _text = text;
  private int _at;

  /// <summary>Takes the next token.</summary>
  public SngToken Next() {
    this._SkipBlanks(punctuation: true);
    if (this._at >= this._text.Length)
      return new(SngTokenKind.End, "");

    var start = this._at;
    var first = this._text[this._at++];
    if (first is (byte)'"' or (byte)'\'')
      return new(SngTokenKind.String, this._ReadString(first));

    var isSign = first is (byte)'-' or (byte)'+';
    if (!_IsWord(first) && !(isSign && this._at < this._text.Length && (char.IsAsciiDigit((char)this._text[this._at]) || this._text[this._at] == '.')))
      return new(SngTokenKind.Punctuation, ((char)first).ToString());

    // A number may have a sign behind its exponent.
    var isNumber = isSign || char.IsAsciiDigit((char)first) || first == '.';
    var isHex = first == '0' && this._at < this._text.Length && this._text[this._at] is (byte)'x' or (byte)'X';
    while (this._at < this._text.Length) {
      var next = this._text[this._at];
      if (!_IsWord(next) && !(isNumber && !isHex && next is (byte)'-' or (byte)'+' && this._text[this._at - 1] is (byte)'e' or (byte)'E'))
        break;

      ++this._at;
    }

    return new(SngTokenKind.Word, Encoding.Latin1.GetString(this._text[start..this._at]));
  }

  /// <summary>Looks at the next token without taking it.</summary>
  public readonly SngToken Peek() {
    var copy = this;
    return copy.Next();
  }

  /// <summary>Takes a token that has to be there.</summary>
  public void Require(string text) {
    var token = this.Next();
    if (!token.Is(text))
      throw new InvalidDataException($"SNG: '{token.Text}' where '{text}' is expected.");
  }

  /// <summary>Takes one or more strings and joins them.</summary>
  public string NextString() {
    var token = this.Next();
    if (!token.IsString)
      throw new InvalidDataException($"SNG: '{token.Text}' where a string is expected.");
    if (!this.Peek().IsString)
      return token.Text;

    var result = new StringBuilder(token.Text);
    while (this.Peek().IsString)
      result.Append(this.Next().Text);

    return result.ToString();
  }

  /// <summary>Takes a whole number.</summary>
  public long NextInteger(long low, long high) => ParseInteger(this.Next(), low, high);

  /// <summary>Takes a number that may have a fraction.</summary>
  public double NextReal() {
    var token = this.Next();
    return token.Kind == SngTokenKind.Word && double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
      ? value
      : throw new InvalidDataException($"SNG: '{token.Text}' is not a number.");
  }

  /// <summary>Reads a number as C writes it: decimal, <c>0x</c> hexadecimal, or octal behind a <c>0</c>.</summary>
  public static long ParseInteger(SngToken token, long low, long high) {
    var digits = token.Text.AsSpan();
    var isNegative = digits.StartsWith("-");
    if (isNegative || digits.StartsWith("+"))
      digits = digits[1..];

    var radix = digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? 16 : digits.StartsWith("0") ? 8 : 10;
    if (radix == 16)
      digits = digits[2..];

    var value = 0L;
    var isValid = token.Kind == SngTokenKind.Word && !digits.IsEmpty;
    foreach (var c in digits) {
      var digit = char.IsAsciiHexDigit(c) ? Convert.ToInt32(c.ToString(), 16) : 16;
      isValid &= digit < radix && value <= uint.MaxValue;
      if (!isValid)
        break;

      value = value * radix + digit;
    }

    if (isNegative)
      value = -value;

    return isValid && value >= low && value <= high ? value : throw new InvalidDataException($"SNG: '{token.Text}' is not a whole number from {low} to {high}.");
  }

  /// <summary>Takes data in any of its forms, up to the sign that ends it.</summary>
  /// <param name="width">The width <c>P1</c> and <c>P3</c> have to state.</param>
  /// <param name="height">The height they have to state.</param>
  /// <param name="isWide">Whether a number of <c>P3</c> takes two bytes.</param>
  public byte[] NextData(int width, int height, bool isWide) {
    if (this.Peek().IsString)
      return Encoding.Latin1.GetBytes(this.NextString());

    var form = this.Next();
    switch (form.Text) {
      case "base64":
        return this._ReadDigits(SngDigits.ValueOf, perByte: 1);
      case "hex":
        return this._ReadDigits(static c => char.IsAsciiHexDigit((char)c) ? (c & 15) + (c > '9' ? 9 : 0) : -1, perByte: 2);
      case "P1":
        this._RequireSize(width, height);
        return this._ReadDigits(static c => c is (byte)'0' or (byte)'1' ? c - '0' : -1, perByte: 1);
      case "P3":
        this._RequireSize(width, height);
        return this._ReadNumbers((int)this.NextInteger(0, ushort.MaxValue), isWide);
      default:
        throw new InvalidDataException($"SNG: '{form.Text}' is not a form of data.");
    }
  }

  private void _RequireSize(int width, int height) {
    if (this.NextInteger(0, int.MaxValue) != width || this.NextInteger(0, int.MaxValue) != height)
      throw new InvalidDataException("SNG: the size in the data is not that of IHDR.");
  }

  private byte[] _ReadDigits(Func<byte, int> valueOf, int perByte) {
    var result = new List<byte>();
    var (value, count) = (0, 0);
    while (this._NextInData() is { } c) {
      ++this._at;
      var digit = valueOf(c);
      if (digit < 0)
        throw new InvalidDataException($"SNG: '{(char)c}' is not a digit of this form of data.");

      value = value << 4 | digit;
      if (++count < perByte)
        continue;

      result.Add((byte)value);
      (value, count) = (0, 0);
    }

    return [.. result];
  }

  private byte[] _ReadNumbers(int maximum, bool isWide) {
    var result = new List<byte>();
    while (this._NextInData() is not null) {
      var value = this.NextInteger(0, maximum);
      if (isWide)
        result.Add((byte)(value >> 8));
      result.Add((byte)value);
    }

    return [.. result];
  }

  /// <summary>The next byte that is neither blank nor comment, or nothing at the end of the data. The <c>;</c> is taken.</summary>
  private byte? _NextInData() {
    this._SkipBlanks(punctuation: false);
    if (this._at >= this._text.Length)
      throw new InvalidDataException("SNG: the file ends within data.");

    var c = this._text[this._at];
    if (c == ';')
      ++this._at;

    return c is (byte)';' or (byte)'}' ? null : c;
  }

  private void _SkipBlanks(bool punctuation) {
    for (; this._at < this._text.Length; ++this._at) {
      var c = this._text[this._at];
      if (c == '#') {
        var length = this._text[this._at..].IndexOf((byte)'\n');
        this._at = length < 0 ? this._text.Length - 1 : this._at + length;
      } else if (c is not ((byte)' ' or >= 9 and <= 13) && !(punctuation && c is (byte)',' or (byte)';' or (byte)':'))
        break;
    }
  }

  private static bool _IsWord(byte c) => char.IsAsciiLetterOrDigit((char)c) || c is (byte)'.' or (byte)'_' or > 126;

  private string _ReadString(byte quote) {
    var result = new StringBuilder();
    while (this._at < this._text.Length) {
      var c = this._text[this._at++];
      if (c == quote)
        return result.ToString();
      if (c == '\n')
        throw new InvalidDataException("SNG: a string does not end on its line.");

      result.Append(c == '\\' ? this._ReadEscape() : (char)c);
    }

    throw new InvalidDataException("SNG: the file ends within a string.");
  }

  private char _ReadEscape() {
    if (this._at >= this._text.Length)
      throw new InvalidDataException("SNG: the file ends within a string.");

    var c = this._text[this._at++];
    switch (c) {
      case (byte)'n': return '\n';
      case (byte)'t': return '\t';
      case (byte)'b': return '\b';
      case (byte)'r': return '\r';
      case (byte)'^' when this._at < this._text.Length && this._text[this._at] is >= (byte)'@' and <= (byte)'_':
        return (char)(this._text[this._at++] - '@');
      case (byte)'x' or (byte)'X':
        return this._ReadCode(0, 16, 2);
      case (byte)'0':
        return this._ReadCode(0, 8, 2);
      case >= (byte)'1' and <= (byte)'9':
        return this._ReadCode(c - '0', 10, 2);
      default:
        return (char)c;
    }
  }

  private char _ReadCode(int value, int radix, int digits) {
    for (; digits > 0 && this._at < this._text.Length; --digits, ++this._at) {
      var c = (char)this._text[this._at];
      var digit = char.IsAsciiHexDigit(c) ? (c & 15) + (c > '9' ? 9 : 0) : 16;
      if (digit >= radix)
        break;

      value = value * radix + digit;
    }

    return (char)(byte)value;
  }
}
