using System;
using System.IO;

namespace FileFormat.Codecs.Lza;

/// <summary>Decodes the LZO1C token grammar specified in Formats/Lza/SPEC.md into a bounded destination.</summary>
internal static class Lzo1c {

  internal static int Decode(ReadOnlySpan<byte> source, Span<byte> destination) {
    var cursor = new _Cursor(source, destination);
    var afterLiteral = false;
    while (true) {
      var token = cursor.Byte();
      switch (token) {
        case < 32 when afterLiteral:
          cursor.Match(1 + token + 32 * cursor.Byte(), 3);
          cursor.Literals(1);
          break;
        case < 32:
          var length = (int)token;
          if (length == 0) {
            var extension = cursor.Byte();
            length = extension switch {
              < 248 => 32 + extension,
              248 => 280,
              _ => 256 << (extension - 248),
            };
          }

          cursor.Literals(length);
          afterLiteral = length < 280;
          break;
        case >= 64:
          cursor.Match(1 + (token & 31) + 32 * cursor.Byte(), (token >> 5) + 1);
          afterLiteral = false;
          break;
        default:
          var matchLength = (token & 31) + 3;
          if (token == 32)
            matchLength = cursor.ExtendedLength();

          var low = cursor.Byte();
          var distance = (low & 63) + 64 * cursor.Byte();
          if (distance == 0) {
            if (token != 33 || low != 0 || !cursor.AtEnd)
              throw new InvalidDataException("Invalid LZO1C end marker or trailing compressed bytes.");
            return cursor.Written;
          }

          cursor.Match(distance, matchLength);
          var trailing = low >> 6;
          cursor.Literals(trailing);
          afterLiteral = trailing != 0;
          break;
      }
    }
  }

  private ref struct _Cursor(ReadOnlySpan<byte> source, Span<byte> destination) {

    private int _read;
    private int _written;

    public readonly bool AtEnd => this._read == source.Length;
    public readonly int Written => this._written;

    public byte Byte() {
      if (this.AtEnd)
        throw new InvalidDataException("Truncated LZO1C token or missing end marker.");
      return source[this._read++];
    }

    public int ExtendedLength() {
      var length = 34L;
      while (true) {
        var part = this.Byte();
        length += part == 0 ? 255 : part;
        if (length > destination.Length - this._written)
          throw new InvalidDataException("LZO1C extended match exceeds destination.");
        if (part != 0)
          return (int)length;
      }
    }

    public void Literals(int count) {
      if (count > source.Length - this._read || count > destination.Length - this._written)
        throw new InvalidDataException("LZO1C literal run exceeds input or destination.");
      source.Slice(this._read, count).CopyTo(destination[this._written..]);
      this._read += count;
      this._written += count;
    }

    public void Match(int distance, int length) {
      if (distance <= 0 || distance > this._written || length > destination.Length - this._written)
        throw new InvalidDataException("LZO1C match exceeds the decoded block.");
      var end = this._written + length;
      while (this._written < end) {
        destination[this._written] = destination[this._written - distance];
        ++this._written;
      }
    }
  }
}
