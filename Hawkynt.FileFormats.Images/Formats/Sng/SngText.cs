using System;
using System.Buffers;
using System.Text;

namespace FileFormat.Sng;

/// <summary>The text of a <see cref="SngFile"/> while it is written.</summary>
internal sealed class SngText {

  private const int _BytesPerLine = 32;
  private const int _CharactersPerLine = 72;

  private readonly ArrayBufferWriter<byte> _bytes = new();

  public byte[] ToArray() => this._bytes.WrittenSpan.ToArray();

  public void Line(string line) {
    Encoding.Latin1.GetBytes(line, this._bytes);
    this._bytes.Write("\n"u8);
  }

  /// <summary>Writes a line of bytes below 64, a character each.</summary>
  public void Digits(ReadOnlySpan<byte> values) {
    var line = this._bytes.GetSpan(values.Length + 1);
    for (var i = 0; i < values.Length; ++i)
      line[i] = SngDigits.CharacterOf(values[i]);

    line[values.Length] = (byte)'\n';
    this._bytes.Advance(values.Length + 1);
  }

  /// <summary>Writes a line of bytes, two digits each, with a space behind every group.</summary>
  public void Hexadecimal(ReadOnlySpan<byte> values, int group) {
    var digits = "0123456789abcdef"u8;
    var line = this._bytes.GetSpan(checked(values.Length * 3 + 1));
    var at = 0;
    for (var i = 0; i < values.Length; ++i) {
      if (group > 0 && i > 0 && i % group == 0)
        line[at++] = (byte)' ';

      line[at++] = digits[values[i] >> 4];
      line[at++] = digits[values[i] & 15];
    }

    line[at++] = (byte)'\n';
    this._bytes.Advance(at);
  }

  /// <summary>Writes the content of a chunk: as strings where it is text, otherwise in hexadecimal digits.</summary>
  public void Data(string leader, ReadOnlySpan<byte> values) {
    if (values.ContainsAnyExceptInRange((byte)' ', (byte)'~')) {
      this.Line(leader + "hex");
      for (; values.Length > _BytesPerLine; values = values[_BytesPerLine..])
        this.Hexadecimal(values[.._BytesPerLine], 4);
      this.Hexadecimal(values, 4);
      return;
    }

    for (; values.Length > _CharactersPerLine; values = values[_CharactersPerLine..], leader = "    ")
      this.Line(leader + Quoted(values[.._CharactersPerLine]));
    this.Line(leader + Quoted(values));
  }

  /// <summary>Gives a string of these bytes.</summary>
  public static string Quoted(ReadOnlySpan<byte> values) {
    var result = new StringBuilder(values.Length + 2).Append('"');
    foreach (var value in values)
      _ = value switch {
        (byte)'"' or (byte)'\\' => result.Append('\\').Append((char)value),
        (byte)'\n' => result.Append("\\n"),
        (byte)'\r' => result.Append("\\r"),
        (byte)'\t' => result.Append("\\t"),
        (byte)'\b' => result.Append("\\b"),
        >= (byte)' ' and <= (byte)'~' => result.Append((char)value),
        _ => result.Append($"\\x{value:x2}"),
      };

    return result.Append('"').ToString();
  }
}
