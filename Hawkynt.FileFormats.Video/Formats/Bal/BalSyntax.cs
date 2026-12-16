using System;
using System.IO;

namespace FileFormat.Bal;

/// <summary>Documented BAL syntax primitives, independent of the still-unverified container framing.</summary>
internal static class BalSyntax {

  internal static bool MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 10 && header[..4].SequenceEqual("INAE"u8) && header.Slice(6, 4).SequenceEqual("RLOC"u8);

  /// <summary>Applies an already delimited RLE block to a non-overlapping destination.</summary>
  /// <remarks>On failure the destination may have been partially updated; discard it.</remarks>
  /// <returns>The number of output positions traversed, including skips.</returns>
  internal static int ApplyRle(ReadOnlySpan<byte> commands, Span<byte> pixels, bool inter) {
    var written = 0;
    while (!commands.IsEmpty) {
      var operation = unchecked((sbyte)commands[0]);
      commands = commands[1..];

      if (operation > 0) {
        var count = (int)operation;
        if (count > commands.Length || count > pixels.Length - written)
          throw new InvalidDataException("BAL literal exceeds its input or output block.");

        commands[..count].CopyTo(pixels[written..]);
        commands = commands[count..];
        written += count;
      } else if (operation < 0) {
        var count = -(int)operation;
        if (commands.IsEmpty || count > pixels.Length - written)
          throw new InvalidDataException("BAL run exceeds its input or output block.");

        pixels.Slice(written, count).Fill(commands[0]);
        commands = commands[1..];
        written += count;
      } else {
        if (!inter)
          throw new InvalidDataException("BAL intra RLE cannot skip pixels.");
        if (commands.IsEmpty || commands[0] > pixels.Length - written)
          throw new InvalidDataException("BAL skip exceeds its input or output block.");

        written += commands[0];
        commands = commands[1..];
      }
    }

    if (!inter && written != pixels.Length)
      throw new InvalidDataException("BAL intra RLE does not cover its complete output block.");

    return written;
  }
}
