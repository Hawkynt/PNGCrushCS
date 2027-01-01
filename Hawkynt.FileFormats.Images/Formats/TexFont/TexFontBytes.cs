using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.TexFont;

/// <summary>Reads the numbers both formats are made of, most significant byte first.</summary>
internal ref struct TexFontBytes(ReadOnlySpan<byte> data, string format) {

  private readonly ReadOnlySpan<byte> _data = data;

  public int Position { get; private set; }

  public ReadOnlySpan<byte> Take(long count) {
    if (count < 0 || count > this._data.Length - this.Position)
      throw this.Bad("the file ends too early");

    var result = this._data.Slice(this.Position, (int)count);
    this.Position += (int)count;
    return result;
  }

  public byte Byte() => this.Take(1)[0];
  public int Signed8() => (sbyte)this.Byte();
  public int Signed16() => BinaryPrimitives.ReadInt16BigEndian(this.Take(2));
  public int Signed32() => BinaryPrimitives.ReadInt32BigEndian(this.Take(4));

  /// <summary>An unsigned number of up to three bytes, or a signed one of four.</summary>
  public int Number(int bytes) {
    if (bytes == 4)
      return this.Signed32();

    var result = 0;
    foreach (var value in this.Take(bytes))
      result = result << 8 | value;

    return result;
  }

  public string Text(int length) => Encoding.Latin1.GetString(this.Take(length));

  /// <summary>Reads a command for other programs: a text of a length of 1 to 4 bytes, or a number.</summary>
  public TexFontSpecial Special(int lengthBytes) => lengthBytes == 0 ? new(null, this.Signed32()) : new(this.Text(this.Number(lengthBytes)));

  public readonly InvalidDataException Bad(string what) => new($"{format}: {what} (at byte {this.Position}).");
}

/// <summary>Writes them.</summary>
internal sealed class TexFontOutput {

  private readonly MemoryStream _bytes = new();

  public int Position => (int)this._bytes.Length;
  public void Byte(int value) => this._bytes.WriteByte((byte)value);

  public void Number(int value, int bytes) {
    for (var shift = (bytes - 1) * 8; shift >= 0; shift -= 8)
      this._bytes.WriteByte((byte)(value >> shift));
  }

  public void Bytes(ReadOnlySpan<byte> bytes) => this._bytes.Write(bytes);

  public void Text(string text) {
    foreach (var character in text)
      this._bytes.WriteByte(character <= 0xFF ? (byte)character : throw new ArgumentException("Texts in TeX fonts have a byte a character."));
  }

  /// <summary>Writes the start of a file: what it is, its version and the note.</summary>
  public void Preamble(byte version, string comment) {
    if (comment.Length > byte.MaxValue)
      throw new ArgumentException($"The note of a TeX font has at most 255 characters and this has {comment.Length}.");

    this.Byte(TexFontCommand.Preamble);
    this.Byte(version);
    this.Byte(comment.Length);
    this.Text(comment);
  }

  /// <summary>Writes commands for other programs; the one for a number follows the four for texts.</summary>
  /// <remarks>Lengths of two bytes are never used, as Metafont never does.</remarks>
  public void Specials(IReadOnlyList<TexFontSpecial> specials, int firstCommand) {
    foreach (var (text, number) in specials) {
      if (text == null) {
        this.Byte(firstCommand + 4);
        this.Number(number, 4);
        continue;
      }

      var lengthBytes = text.Length switch { <= 0xFF => 1, <= 0xFFFFFF => 3, _ => 4 };
      this.Byte(firstCommand + lengthBytes - 1);
      this.Number(text.Length, lengthBytes);
      this.Text(text);
    }
  }

  public byte[] ToArray() => this._bytes.ToArray();
}

/// <summary>The command both formats open with.</summary>
internal static class TexFontCommand {
  internal const byte Preamble = 247;
}
