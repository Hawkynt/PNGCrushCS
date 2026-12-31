using System;
using System.Collections.Generic;
using FileFormat.Codecs.Av2;
using FileFormat.Core;

namespace FileFormat.Av2Video;

/// <summary>Finds the temporal units of a bare AV2 stream.</summary>
internal static class Av2VideoReader {

  /// <summary>True when a temporal delimiter without payload starts the data and a unit that may follow it comes next.</summary>
  internal static bool LooksLikeStream(ReadOnlySpan<byte> data) {
    var position = 0;
    if (!Av2UnitReader.TryReadLength(data, ref position, out var length) || length is not (1 or 2) || position + length > data.Length)
      return false;

    // The first header bit announces a second header byte.
    if ((data[position] & 0x7C) >> 2 != Av2UnitReader.TemporalDelimiter || data[position] >= 0x80 != (length == 2))
      return false;

    position += length;
    if (!Av2UnitReader.TryReadLength(data, ref position, out length) || length < 2 || position >= data.Length)
      return false;

    // sequence and frame headers, metadata, layer descriptions, quantiser matrices, film grain, content description, padding
    var type = (data[position] & 0x7C) >> 2;
    return type is 1 or 3 or (>= 8 and <= 9) or (>= 15 and <= 18) or 20 or (>= 22 and <= 25);
  }

  internal static IEnumerable<CodedPacket> Split(ReadOnlyMemory<byte> data) {
    var first = 0;
    var next = 0;
    long ordinal = 0;
    foreach (var (start, end) in Av2UnitReader.Split(data)) {
      if (next > first && Av2UnitReader.ReadHeader(data.Span, start, end).Type == Av2UnitReader.TemporalDelimiter) {
        yield return new(0, data[first..next], null, ordinal++);
        first = next;
      }

      next = end;
    }

    if (next > first)
      yield return new(0, data[first..next], null, ordinal);
  }

  /// <summary>Checks that the data holds whole units of one temporal unit; tells whether its delimiter is there.</summary>
  internal static bool HasDelimiter(ReadOnlyMemory<byte> data) {
    var isFirst = true;
    var result = false;
    var hasContent = false;
    foreach (var (start, end) in Av2UnitReader.Split(data)) {
      if (Av2UnitReader.ReadHeader(data.Span, start, end).Type != Av2UnitReader.TemporalDelimiter)
        hasContent = true;
      else if (isFirst)
        result = true;
      else
        throw new System.IO.InvalidDataException("An AV2 packet holds more than one temporal unit.");

      isFirst = false;
    }

    return hasContent ? result : throw new System.IO.InvalidDataException("An AV2 packet holds no picture data.");
  }
}
