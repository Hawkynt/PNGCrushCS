using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Av2;

/// <summary>Takes a stream apart into open bitstream units, each with its length in base 128 before it.</summary>
internal static class Av2UnitReader {
  /// <summary>Type of the unit that starts a temporal unit.</summary>
  public const int TemporalDelimiter = 2;

  /// <summary>Start and end of every unit, header included, length excluded.</summary>
  public static IEnumerable<(int Start, int End)> Split(ReadOnlyMemory<byte> data) {
    for (var position = 0; position < data.Length;) {
      if (!TryReadLength(data.Span, ref position, out var length) || length == 0 || length > data.Length - position)
        throw new InvalidDataException("An AV2 unit is longer than the data.");

      yield return (position, position + length);
      position += length;
    }
  }

  public static bool TryReadLength(ReadOnlySpan<byte> data, ref int position, out int length) {
    long value = 0;
    length = 0;
    for (var shift = 0; shift < 56; shift += 7) {
      if (position >= data.Length)
        return false;

      var next = data[position++];
      value |= (long)(next & 0x7F) << shift;
      if (next >= 0x80)
        continue;

      length = (int)value;
      return value <= int.MaxValue;
    }

    return false;
  }

  /// <summary>Type and extended layer of the unit.</summary>
  public static (int Type, int Layer) ReadHeader(ReadOnlySpan<byte> data, int start, int end) {
    var hasExtension = data[start] >= 0x80;
    if (hasExtension && end - start < 2)
      throw new InvalidDataException("An AV2 unit ends inside its header.");

    return ((data[start] >> 2) & 0x1F, hasExtension ? data[start + 1] & 0x1F : 0);
  }

  internal static bool IsFrame(int type) => type is >= 4 and <= 7 or >= 10 and <= 14 or Av2Constants.ObuBridgeFrame or 21;
}
