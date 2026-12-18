using System;
using System.IO;

namespace FileFormat.Codecs.Lza;

/// <summary>Produces the LZO1C token grammar specified in Formats/Lza/SPEC.md.</summary>
/// <remarks>
/// A hash-chain matcher with one step of lazy evaluation picks the matches; the emitter writes each
/// one in the shortest token the grammar allows: the two-byte form for three to eight bytes within
/// 8 KiB, otherwise the three-byte form (with zero-extended lengths past 34) that reaches 16 KiB and
/// can carry up to three following literals in its distance byte. Literal runs longer than 279 bytes
/// are split at the 280 and power-of-two lengths that return the decoder to its ordinary state, so a
/// further run can follow. Any token stream obeying the grammar decodes with LZO1C, whatever
/// compression level the original converter used.
/// </remarks>
internal static class Lzo1cCompressor {

  private const int _MIN_MATCH = 3;
  private const int _SHORT_DISTANCE = 8192;
  private const int _LONG_DISTANCE = 16383;
  private const int _WINDOW = 16384;
  private const int _HASH_BITS = 14;
  private const int _MAX_CHAIN = 128;

  internal static byte[] Compress(ReadOnlySpan<byte> source) {
    var output = new MemoryStream(source.Length / 2 + 16);
    var head = new int[1 << _HASH_BITS];
    Array.Fill(head, -1);
    var previous = new int[_WINDOW];
    var literalStart = 0;
    var pendingTrail = -1;
    var at = 0;
    while (at < source.Length) {
      var (length, distance) = _Find(source, at, head, previous);
      if (length >= _MIN_MATCH && at + 1 < source.Length) {
        _Insert(source, at, head, previous);
        var (nextLength, _) = _Find(source, at + 1, head, previous);
        if (nextLength > length + 1) {
          ++at;
          continue;
        }
        _Emit(output, source[literalStart..at], ref pendingTrail);
        _Match(output, length, distance, ref pendingTrail);
        for (var i = 1; i < length; ++i)
          _Insert(source, at + i, head, previous);
        at += length;
        literalStart = at;
        continue;
      }

      _Insert(source, at, head, previous);
      ++at;
    }

    _Emit(output, source[literalStart..], ref pendingTrail);
    output.WriteByte(33);
    output.WriteByte(0);
    output.WriteByte(0);
    return output.ToArray();
  }

  private static int _Hash(ReadOnlySpan<byte> source, int at)
    => ((source[at] << 10) ^ (source[at + 1] << 5) ^ source[at + 2]) & ((1 << _HASH_BITS) - 1);

  private static void _Insert(ReadOnlySpan<byte> source, int at, int[] head, int[] previous) {
    if (at + _MIN_MATCH > source.Length)
      return;
    var hash = _Hash(source, at);
    previous[at & (_WINDOW - 1)] = head[hash];
    head[hash] = at;
  }

  private static (int Length, int Distance) _Find(ReadOnlySpan<byte> source, int at, int[] head, int[] previous) {
    if (at + _MIN_MATCH > source.Length)
      return (0, 0);
    var bestLength = 0;
    var bestDistance = 0;
    var candidate = head[_Hash(source, at)];
    for (var chain = 0; candidate >= 0 && chain < _MAX_CHAIN; ++chain) {
      var distance = at - candidate;
      if (distance <= 0 || distance > _LONG_DISTANCE)
        break;
      var length = 0;
      var limit = source.Length - at;
      while (length < limit && source[candidate + length] == source[at + length])
        ++length;
      // Three bytes only pay in the two-byte token, which reaches 8 KiB.
      var usable = length > _MIN_MATCH || distance <= _SHORT_DISTANCE;
      if (usable && length >= _MIN_MATCH && (length > bestLength || length == bestLength && distance < bestDistance)) {
        bestLength = length;
        bestDistance = distance;
        if (length == limit)
          break;
      }
      var next = previous[candidate & (_WINDOW - 1)];
      if (next >= candidate)
        break;
      candidate = next;
    }

    return (bestLength, bestDistance);
  }

  private static void _Emit(MemoryStream output, ReadOnlySpan<byte> literals, ref int pendingTrail) {
    if (literals.IsEmpty)
      return;

    // Up to three literals ride in the distance byte of the preceding three-byte match token.
    if (pendingTrail >= 0 && literals.Length <= 3) {
      output.GetBuffer()[pendingTrail] |= (byte)(literals.Length << 6);
      output.Write(literals);
      pendingTrail = -1;
      return;
    }

    pendingTrail = -1;
    while (!literals.IsEmpty) {
      int count;
      if (literals.Length <= 31) {
        count = literals.Length;
        output.WriteByte((byte)count);
      } else if (literals.Length <= 279) {
        count = literals.Length;
        output.WriteByte(0);
        output.WriteByte((byte)(count - 32));
      } else if (literals.Length < 512) {
        count = 280;
        output.WriteByte(0);
        output.WriteByte(248);
      } else {
        var shift = 1;
        while (shift < 7 && 256 << (shift + 1) <= literals.Length)
          ++shift;
        count = 256 << shift;
        output.WriteByte(0);
        output.WriteByte((byte)(248 + shift));
      }
      output.Write(literals[..count]);
      literals = literals[count..];
    }
  }

  private static void _Match(MemoryStream output, int length, int distance, ref int pendingTrail) {
    if (length <= 8 && distance <= _SHORT_DISTANCE) {
      output.WriteByte((byte)(((length - 1) << 5) | ((distance - 1) & 31)));
      output.WriteByte((byte)((distance - 1) >> 5));
      pendingTrail = -1;
      return;
    }

    if (length <= 34)
      output.WriteByte((byte)(32 + length - 3));
    else {
      output.WriteByte(32);
      var remaining = length - 34;
      while (remaining > 255) {
        output.WriteByte(0);
        remaining -= 255;
      }
      output.WriteByte((byte)remaining);
    }
    pendingTrail = (int)output.Length;
    output.WriteByte((byte)(distance & 63));
    output.WriteByte((byte)(distance >> 6));
  }

  /// <summary>Raises when the output would not decode back to the input; used by the encoder as a guard.</summary>
  internal static void Verify(ReadOnlySpan<byte> source, ReadOnlySpan<byte> compressed) {
    var check = new byte[source.Length];
    if (Lzo1c.Decode(compressed, check) != source.Length || !check.AsSpan().SequenceEqual(source))
      throw new InvalidDataException("LZO1C compressor produced a stream that does not reproduce its input.");
  }
}
