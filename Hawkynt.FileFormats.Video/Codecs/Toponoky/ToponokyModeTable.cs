using System;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>
/// Reads and writes the slow lossless path's list of 4x4-block predictor indices: segments of 22 eight-bit
/// counts followed by the segment's indices through a carry-less range coder.
/// </summary>
internal static class ToponokyModeTable {

  /// <summary>The number of block predictors.</summary>
  internal const int PREDICTORS = 22;

  private const uint _TOP = 1u << 24;
  private const uint _BOTTOM = 1u << 16;

  /// <summary>
  /// Fills <paramref name="modes"/> with exactly its length of indices. The encoder always writes at
  /// least one segment, an empty one when there are no blocks, and this reads it.
  /// </summary>
  public static void Decode(ref ToponokyBitReader reader, Span<byte> modes) {
    Span<int> frequencies = stackalloc int[PREDICTORS];
    var count = 0;
    do {
      var total = 0;
      for (var i = 0; i < PREDICTORS; ++i) {
        frequencies[i] = (int)reader.Get(8);
        total += frequencies[i];
      }

      if (count + total > modes.Length)
        throw new InvalidDataException(
          $"A Toponoky predictor table segment brings the block count to {count + total}; the frame has {modes.Length} blocks.");

      var code = 0u;
      for (var i = 0; i < 4; ++i)
        code = (code << 8) | reader.Get(8);

      var low = 0u;
      var range = 0xFFFFFFFFu;
      for (; total > 0; --total) {
        range /= (uint)total;
        if (range == 0)
          throw new InvalidDataException("The Toponoky predictor table's range collapsed.");

        var target = (code - low) / range;
        var symbol = 0;
        var cumulative = (uint)frequencies[0];
        while (cumulative <= target) {
          if (++symbol == PREDICTORS)
            throw new InvalidDataException($"A Toponoky predictor table value {target} lies outside its {total} counts.");

          cumulative += (uint)frequencies[symbol];
        }

        low += (cumulative - (uint)frequencies[symbol]) * range;
        range *= (uint)frequencies[symbol];
        while (true) {
          if (((low + range) ^ low) >= _TOP) {
            if (range >= _BOTTOM)
              break;

            range = (0u - low) & (_BOTTOM - 1);
          }

          code = (code << 8) | reader.Get(8);
          range <<= 8;
          low <<= 8;
        }

        modes[count++] = (byte)symbol;
        --frequencies[symbol];
      }
    } while (count < modes.Length);
  }
  /// <summary>
  /// Writes <paramref name="modes"/> as the vendor does: a new segment starts whenever a predictor's
  /// count would pass 255, and the last segment is written even when it is empty.
  /// </summary>
  public static void Encode(ToponokyBitWriter writer, ReadOnlySpan<byte> modes) {
    Span<int> counts = stackalloc int[PREDICTORS];
    var start = 0;
    for (var i = 0; i < modes.Length; ++i) {
      if (counts[modes[i]] == byte.MaxValue) {
        _EncodeSegment(writer, counts, modes[start..i]);
        start = i;
        counts.Clear();
      }

      ++counts[modes[i]];
    }

    _EncodeSegment(writer, counts, modes[start..]);
  }

  private static void _EncodeSegment(ToponokyBitWriter writer, ReadOnlySpan<int> counts, ReadOnlySpan<byte> symbols) {
    Span<int> frequencies = stackalloc int[PREDICTORS];
    var total = 0;
    for (var i = 0; i < PREDICTORS; ++i) {
      writer.Put(8, (uint)counts[i]);
      frequencies[i] = counts[i];
      total += counts[i];
    }

    var low = 0u;
    var range = 0xFFFFFFFFu;
    foreach (var symbol in symbols) {
      var cumulative = 0u;
      for (var k = 0; k < symbol; ++k)
        cumulative += (uint)frequencies[k];

      range /= (uint)total;
      low += range * cumulative;
      range *= (uint)frequencies[symbol];
      while (true) {
        if (((low + range) ^ low) >= _TOP) {
          if (range >= _BOTTOM)
            break;

          range = (0u - low) & (_BOTTOM - 1);
        }

        writer.Put(8, low >> 24);
        low <<= 8;
        range <<= 8;
      }

      --frequencies[symbol];
      --total;
    }

    for (var shift = 24; shift >= 0; shift -= 8)
      writer.Put(8, (low >> shift) & 0xFF);
  }
}
