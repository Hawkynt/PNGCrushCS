using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Vmd;

/// <summary>Writes the LZSS stream that <see cref="VmdLzDecoder"/> expands (Sierra VMD, Coktel IMD).</summary>
/// <remarks>
/// The layout follows the decoder beside this file: a 32-bit little-endian output length, the optional
/// <c>34 12 78 56</c> marker, then groups of eight items led by a flag byte (set bit = literal, low bit
/// first). A match is two bytes giving an absolute twelve-bit ring position and a length of three to
/// eighteen; with the marker, length eighteen takes one more byte that is added to it.
/// <para/>
/// Matches only ever point at bytes this encoder has itself written, never at the initial fill of the
/// ring: ScummVM's Coktel reader fills just the part of the ring before the first write position, so
/// anything else would decode differently there. All matches lie at most 4095 bytes back.
/// </remarks>
internal static class VmdLzEncoder {

  private const int _WINDOW_SIZE = 4096;
  private const int _WINDOW_MASK = _WINDOW_SIZE - 1;
  private const int _MAX_DISTANCE = _WINDOW_SIZE - 1;
  private const int _MINIMUM_MATCH = 3;
  private const int _PLAIN_MAXIMUM = 18;
  private const int _EXTENDED_MAXIMUM = 18 + 255;
  private const int _PRELOAD_POSITION = 0x111;
  private const int _PLAIN_POSITION = 0xFEE;
  private const int _HASH_BITS = 15;
  private const int _MAX_CHAIN = 96;

  /// <summary>Compresses <paramref name="data"/>.</summary>
  /// <param name="data">The bytes to compress.</param>
  /// <param name="extended">Whether to write the marker that selects the extended-length variant.</param>
  internal static byte[] Encode(ReadOnlySpan<byte> data, bool extended = true) {
    var output = new MemoryStream(data.Length / 2 + 16);
    Span<byte> word = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(word, (uint)data.Length);
    output.Write(word);
    if (extended)
      output.Write([0x34, 0x12, 0x78, 0x56]);

    var ringStart = extended ? _PRELOAD_POSITION : _PLAIN_POSITION;
    var maximum = extended ? _EXTENDED_MAXIMUM : _PLAIN_MAXIMUM;
    var head = new int[1 << _HASH_BITS];
    Array.Fill(head, -1);
    var previous = new int[data.Length];

    var group = new byte[1 + 8 * 3];
    var groupLength = 1;
    var items = 0;
    var position = 0;
    while (position < data.Length) {
      var (length, distance) = _Longest(data, position, maximum, head, previous);
      if (length >= _MINIMUM_MATCH && position + 1 < data.Length) {
        // One step of lazy evaluation: a longer match starting at the next byte wins over this one.
        _Insert(data, position, head, previous);
        var (next, _) = _Longest(data, position + 1, maximum, head, previous);
        if (next > length + 1)
          length = 0;
      } else
        _Insert(data, position, head, previous);

      if (length < _MINIMUM_MATCH) {
        group[0] |= (byte)(1 << items);
        group[groupLength++] = data[position++];
      } else {
        var source = (ringStart + position - distance) & _WINDOW_MASK;
        var code = Math.Min(length, _PLAIN_MAXIMUM) - _MINIMUM_MATCH;
        group[groupLength++] = (byte)source;
        group[groupLength++] = (byte)(((source >> 8) << 4) | code);
        if (extended && length >= _PLAIN_MAXIMUM)
          group[groupLength++] = (byte)(length - _PLAIN_MAXIMUM);
        for (var i = 1; i < length; ++i)
          _Insert(data, position + i, head, previous);
        position += length;
      }

      if (++items == 8) {
        output.Write(group, 0, groupLength);
        Array.Clear(group);
        groupLength = 1;
        items = 0;
      }
    }

    if (items != 0)
      output.Write(group, 0, groupLength);
    return output.ToArray();
  }

  private static (int Length, int Distance) _Longest(ReadOnlySpan<byte> data, int position, int maximum, int[] head, int[] previous) {
    var limit = Math.Min(maximum, data.Length - position);
    if (limit < _MINIMUM_MATCH)
      return (0, 0);

    var bestLength = 0;
    var bestDistance = 0;
    var candidate = head[_Hash(data, position)];
    for (var chain = 0; candidate >= 0 && chain < _MAX_CHAIN; ++chain, candidate = previous[candidate]) {
      var distance = position - candidate;
      if (distance > _MAX_DISTANCE)
        break;
      if (data[candidate + bestLength] != data[position + bestLength])
        continue;

      var length = 0;
      // Overlapping copies are fine: the decoder moves byte by byte through the ring.
      while (length < limit && data[candidate + length] == data[position + length])
        ++length;
      if (length <= bestLength)
        continue;

      bestLength = length;
      bestDistance = distance;
      if (length == limit)
        break;
    }

    return (bestLength, bestDistance);
  }

  private static void _Insert(ReadOnlySpan<byte> data, int position, int[] head, int[] previous) {
    if (position + _MINIMUM_MATCH > data.Length)
      return;
    var hash = _Hash(data, position);
    previous[position] = head[hash];
    head[hash] = position;
  }

  private static int _Hash(ReadOnlySpan<byte> data, int position)
    => ((data[position] << 10) ^ (data[position + 1] << 5) ^ data[position + 2]) & ((1 << _HASH_BITS) - 1);
}
