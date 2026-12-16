using System;
using System.IO;

namespace FileFormat.Flk;

internal enum FlkOperation {
  Literal,
  Repeat,
  Restore,
  SkipPixels,
  EndLine,
  SkipLines,
  EndFrame,
}

internal readonly record struct FlkCommand(FlkOperation Operation, int Count);

/// <summary>Reads the documented FLK opcode grammar from an already unpacked command stream.</summary>
internal static class FlkCommandReader {

  public static bool TryRead(ReadOnlySpan<byte> data, ref int offset, out FlkCommand command) {
    if ((uint)offset > (uint)data.Length)
      throw new ArgumentOutOfRangeException(nameof(offset));

    command = default;
    if (offset == data.Length)
      return false;

    var first = data[offset];
    var operationClass = first >> 5;
    var count = first & 31;
    var length = 1;

    if ((operationClass & 1) != 0 || first == 0xC0) {
      if (data.Length - offset < 2)
        throw new InvalidDataException("Truncated FLK command operand.");

      length = 2;
      count = (count << 8) | data[offset + 1];
    }

    command = first == 0xC0
      ? count switch {
        0 => new(FlkOperation.EndLine, 0),
        255 => new(FlkOperation.EndFrame, 0),
        _ => new(FlkOperation.SkipLines, count),
      }
      : new((operationClass >> 1) switch {
        0 => FlkOperation.Literal,
        1 => FlkOperation.Repeat,
        2 => FlkOperation.Restore,
        _ => FlkOperation.SkipPixels,
      }, count);

    offset += length;
    return true;
  }
}
