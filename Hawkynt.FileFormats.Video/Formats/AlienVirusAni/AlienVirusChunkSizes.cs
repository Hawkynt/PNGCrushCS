using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.AlienVirusAni;

/// <summary>Independently derived, bounded recovery of the documented plus/minus one size discrepancy.</summary>
internal static class AlienVirusChunkSizes {

  private const int _MAX_STATES = 65536;

  private sealed record _Boundary(int Offset, _Boundary? Previous, int Ways);

  internal static ReadOnlyMemory<byte> Normalize(ReadOnlyMemory<byte> data, int count) {
    var bytes = data.Span;
    if (_Exact(bytes, count))
      return data;

    if (count > bytes.Length / 6)
      throw new InvalidDataException("Alien Virus ANI subchunk count exceeds the frame payload.");

    // A layer holds only distinct offsets reached after the same number of subchunks.
    // Count paths up to two, because a shared endpoint does not imply a unique partition.
    Dictionary<int, _Boundary> layer = new() { [0] = new(0, null, 1) };
    var states = 1;
    for (var index = 0; index < count; ++index) {
      Dictionary<int, _Boundary> next = new();
      foreach (var (offset, boundary) in layer) {
        if (bytes.Length - offset < 6)
          continue;
        var declared = BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
        for (var delta = -1; delta <= 1; ++delta) {
          var size = (long)declared + delta;
          if (size < 6 || size > bytes.Length - offset - 6L * (count - index - 1))
            continue;

          var end = offset + (int)size;
          if (next.TryGetValue(end, out var existing)) {
            next[end] = existing with { Ways = Math.Min(2, existing.Ways + boundary.Ways) };
            continue;
          }

          if (++states > _MAX_STATES)
            throw new InvalidDataException("Alien Virus ANI subchunk recovery exceeds its state limit.");
          next.Add(end, new(end, boundary, boundary.Ways));
        }
      }

      if (next.Count == 0)
        throw new InvalidDataException("Alien Virus ANI subchunk sizes do not fit the frame.");
      layer = next;
    }

    if (!layer.TryGetValue(bytes.Length, out var last) || last.Ways != 1)
      throw new InvalidDataException("Alien Virus ANI subchunk layout is invalid or ambiguous.");

    var corrected = data.ToArray();
    for (var current = last; current.Previous is { } previous; current = previous)
      BinaryPrimitives.WriteUInt32LittleEndian(corrected.AsSpan(previous.Offset), (uint)(current.Offset - previous.Offset));
    return corrected;
  }

  private static bool _Exact(ReadOnlySpan<byte> bytes, int count) {
    var offset = 0;
    for (var i = 0; i < count; ++i) {
      if (bytes.Length - offset < 6)
        return false;
      var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
      if (size < 6 || size > bytes.Length - offset)
        return false;
      offset += (int)size;
    }

    return offset == bytes.Length;
  }
}
