using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Bal;

/// <summary>Documented BAL syntax primitives, independent of the still-unverified container framing.</summary>
internal static class BalSyntax {

  internal static bool MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 10 && header[..4].SequenceEqual("INAE"u8) && header.Slice(6, 4).SequenceEqual("RLOC"u8);

  /// <summary>Applies an already delimited RLE block to a non-overlapping destination.</summary>
  /// <remarks>On failure the destination may have been partially updated; discard it.</remarks>
  /// <returns>The number of output positions traversed, including skips.</returns>
  internal static int ApplyRle(ReadOnlySpan<byte> commands, Span<byte> pixels, bool inter)
    => ApplyRleCore(commands, pixels, inter, false, out _);

  /// <summary>Decodes exactly one intra image prefix and returns the compressed bytes consumed.</summary>
  /// <remarks>The output extent is supplied by the caller; bytes following the final command are not inspected.</remarks>
  internal static int ApplyIntraPrefix(ReadOnlySpan<byte> commands, Span<byte> pixels) {
    ApplyRleCore(commands, pixels, false, true, out var consumed);
    return consumed;
  }

  private static int ApplyRleCore(ReadOnlySpan<byte> commands, Span<byte> pixels, bool inter, bool stopAtFull, out int consumed) {
    var inputLength = commands.Length;
    var written = 0;
    while (!commands.IsEmpty && (!stopAtFull || written < pixels.Length)) {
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

    consumed = inputLength - commands.Length;
    return written;
  }

  /// <summary>Applies an already delimited differential payload using caller-supplied geometry and field byte order.</summary>
  /// <remarks>On failure discard the partially updated destination. Input and destination must not alias.</remarks>
  internal static void ApplyInterRows(ReadOnlySpan<byte> payload, Span<byte> pixels, int width, int height, bool littleEndian) {
    if (width <= 0 || height <= 0 || (long)width * height != pixels.Length)
      throw new InvalidDataException("BAL differential image dimensions do not match the output buffer.");
    if (payload.Length < 2)
      throw new InvalidDataException("BAL differential row skip is truncated.");

    var row = (int)ReadField(payload, littleEndian);
    payload = payload[2..];
    if (row > height)
      throw new InvalidDataException("BAL differential row skip exceeds the image.");

    while (!payload.IsEmpty) {
      if (row >= height || payload.Length < 4)
        throw new InvalidDataException("BAL differential row exceeds the image or has a truncated header.");

      var skip = ReadField(payload, littleEndian);
      var size = ReadField(payload[2..], littleEndian);
      payload = payload[4..];
      if (skip > width || size > payload.Length)
        throw new InvalidDataException("BAL differential row skip or data size exceeds its bounds.");

      ApplyRle(payload[..size], pixels.Slice(row * width + skip, width - skip), true);
      payload = payload[size..];
      ++row;
    }
  }

  private static ushort ReadField(ReadOnlySpan<byte> data, bool littleEndian)
    => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);
}
