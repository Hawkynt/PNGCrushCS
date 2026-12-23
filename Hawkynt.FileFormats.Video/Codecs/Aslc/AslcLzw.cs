using System;
using System.IO;

namespace FileFormat.Codecs.Aslc;

/// <summary>
/// The ASLC LZW plane record: MSB-first variable-width codes from 9 bits up to a 12- or 16-bit limit,
/// clear code 256, end code 257, first free code 258. The growth rule is in SPEC.md.
/// </summary>
internal static class AslcLzw {
  private const int _CLEAR = 256;
  private const int _END = 257;
  private const int _FIRST = 258;
  private const int _INITIAL_WIDTH = 9;

  /// <summary>Decodes one record into <paramref name="residuals"/> and returns the bytes it occupies.</summary>
  internal static int Decode(ReadOnlySpan<byte> data, Span<byte> residuals, int parameter) {
    var limit = parameter == 1 ? 12 : 16;
    var size = 1 << limit;
    var prefix = new int[size];
    var suffix = new byte[size];
    var stack = new byte[size];

    long bit = 0;
    var totalBits = (long)data.Length * 8;
    var width = _INITIAL_WIDTH;
    var nextCode = _FIRST;
    var literal = true;
    var previous = 0;
    var produced = 0;

    while (true) {
      if (bit + width > totalBits)
        throw new InvalidDataException("ASLC LZW record ends without its end code.");
      var code = 0;
      for (var i = 0; i < width; ++i, ++bit)
        code = (code << 1) | ((data[(int)(bit >> 3)] >> (7 - (int)(bit & 7))) & 1);

      if (code == _END)
        break;
      if (code == _CLEAR) {
        width = _INITIAL_WIDTH;
        nextCode = _FIRST;
        literal = true;
        continue;
      }
      if (literal) {
        if (code > 255)
          throw new InvalidDataException($"ASLC LZW code {code} follows a reset, where only a literal byte may.");
        _Emit(residuals, ref produced, (byte)code);
        previous = code;
        literal = false;
        continue;
      }
      if (code > nextCode || code >= size)
        throw new InvalidDataException($"ASLC LZW code {code} refers past the dictionary (next free code {nextCode}).");

      // Unwind the string of the code (or of the previous code for the not-yet-defined code).
      var depth = 0;
      var walk = code == nextCode ? previous : code;
      while (walk > 255) {
        if (depth >= size)
          throw new InvalidDataException("ASLC LZW dictionary chain is cyclic.");
        stack[depth++] = suffix[walk];
        walk = prefix[walk];
      }
      var first = (byte)walk;
      if (code == nextCode) {
        // String of previous followed by its own first byte: emit first, the stacked bytes, then first again.
        _Emit(residuals, ref produced, first);
        for (var i = depth - 1; i >= 0; --i)
          _Emit(residuals, ref produced, stack[i]);
        _Emit(residuals, ref produced, first);
      } else {
        _Emit(residuals, ref produced, first);
        for (var i = depth - 1; i >= 0; --i)
          _Emit(residuals, ref produced, stack[i]);
      }

      var maximum = (1 << width) - 1;
      if (nextCode <= maximum && nextCode < size) {
        prefix[nextCode] = previous;
        suffix[nextCode] = first;
        ++nextCode;
        if (nextCode == maximum && width < limit)
          ++width;
      }
      previous = code;
    }
    return (int)((bit + 7) >> 3);
  }

  private static void _Emit(Span<byte> residuals, ref int produced, byte value) {
    if (produced >= residuals.Length)
      throw new InvalidDataException("ASLC LZW record yields more bytes than its plane holds.");
    residuals[produced++] = value;
  }
}
