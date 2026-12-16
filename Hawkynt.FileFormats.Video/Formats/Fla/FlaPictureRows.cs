using System;
using System.IO;

namespace FileFormat.Fla;

/// <summary>Bounded FLA scanline interpretation, shared by key-frame detection and decoding.</summary>
internal static class FlaPictureRows {

  // An empty canvas walks the runs without writing pixels. Return whether every pixel in
  // the specified rows was supplied by this operation rather than inherited.
  internal static bool Process(ReadOnlySpan<byte> source, Span<byte> canvas, int width, int first, int rows, bool delta) {
    var complete = true;
    for (var y = first; y < first + rows; ++y) {
      var row = canvas.IsEmpty ? Span<byte>.Empty : canvas.Slice(y * width, width);
      var blocks = _ReadByte(ref source);
      var x = 0;
      for (var block = 0; block < blocks; ++block) {
        if (delta) {
          var skip = _ReadByte(ref source);
          complete &= skip == 0;
          x += skip;
        }

        var signedLength = (int)unchecked((sbyte)_ReadByte(ref source));
        var literal = delta ? signedLength >= 0 : signedLength < 0;
        var length = Math.Abs(signedLength);
        if (x > width || length > width - x)
          throw new InvalidDataException("FLA run exceeds its scanline.");

        if (literal) {
          if (length > source.Length)
            throw new InvalidDataException("Truncated FLA literal run.");
          if (!row.IsEmpty)
            source[..length].CopyTo(row.Slice(x, length));
          source = source[length..];
        } else {
          var value = _ReadByte(ref source);
          if (!row.IsEmpty)
            row.Slice(x, length).Fill(value);
        }

        x += length;
      }
      complete &= x == width;
    }

    return complete;
  }

  private static byte _ReadByte(ref ReadOnlySpan<byte> source) {
    if (source.IsEmpty)
      throw new InvalidDataException("Truncated FLA scanline.");
    var value = source[0];
    source = source[1..];
    return value;
  }
}
