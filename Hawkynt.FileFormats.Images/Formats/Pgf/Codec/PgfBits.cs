using System;

namespace FileFormat.Pgf.Codec;

/// <summary>Bit access in an array of 32-bit words, least significant bit first, as libpgf's BitStream.h lays it out.</summary>
internal static class PgfBits {

  public const int WordWidth = 32;
  public const int WordWidthLog = 5;
  private const uint _FILLED = 0xFFFFFFFF;

  public static void Set(uint[] stream, uint pos) => stream[pos >> WordWidthLog] |= 1u << (int)(pos % WordWidth);

  public static void Clear(uint[] stream, uint pos) => stream[pos >> WordWidthLog] &= ~(1u << (int)(pos % WordWidth));

  public static bool Get(uint[] stream, uint pos) => (stream[pos >> WordWidthLog] & (1u << (int)(pos % WordWidth))) != 0;

  /// <summary>Writes the low <paramref name="k"/> bits of <paramref name="value"/> at <paramref name="pos"/>.</summary>
  public static void SetValue(uint[] stream, uint pos, uint value, uint k) {
    var offset = (int)(pos % WordWidth);
    var lo = pos >> WordWidthLog;
    var hi = (pos + k - 1) >> WordWidthLog;
    var loMask = _FILLED << offset;
    var hiMask = _FILLED >> (int)(WordWidth - 1 - (pos + k - 1) % WordWidth);
    if (lo == hi) {
      stream[lo] &= ~(loMask & hiMask);
      stream[lo] |= value << offset;
    } else {
      stream[lo] &= ~loMask;
      stream[lo] |= value << offset;
      stream[hi] &= ~hiMask;
      stream[hi] |= value >> (WordWidth - offset);
    }
  }

  /// <summary>Reads <paramref name="k"/> bits (1 to 32) at <paramref name="pos"/>.</summary>
  public static uint GetValue(uint[] stream, uint pos, uint k) {
    var offset = (int)(pos % WordWidth);
    var lo = pos >> WordWidthLog;
    var hi = (pos + k - 1) >> WordWidthLog;
    var loMask = _FILLED << offset;
    var hiMask = _FILLED >> (int)(WordWidth - 1 - (pos + k - 1) % WordWidth);
    if (lo == hi)
      return (stream[lo] & loMask & hiMask) >> offset;

    return ((stream[lo] & loMask) >> offset) | ((stream[hi] & hiMask) << (WordWidth - offset));
  }

  /// <summary>Counts the zero bits from <paramref name="pos"/>, at most <paramref name="length"/>.</summary>
  public static uint CountZeros(uint[] stream, uint pos, uint length) => _Count(stream, pos, length, false);

  /// <summary>Counts the one bits from <paramref name="pos"/>, at most <paramref name="length"/>.</summary>
  public static uint CountOnes(uint[] stream, uint pos, uint length) => _Count(stream, pos, length, true);

  private static uint _Count(uint[] stream, uint pos, uint length, bool ones) {
    var count = 0u;
    while (count < length) {
      var at = pos + count;
      var word = stream[at >> WordWidthLog];
      if (!ones)
        word = ~word;

      var bit = (int)(at % WordWidth);
      var run = (uint)System.Numerics.BitOperations.TrailingZeroCount(~word >> bit | (bit == 0 ? 0 : _FILLED << (WordWidth - bit)));
      count += Math.Min(run, (uint)(WordWidth - bit));
      if (run < WordWidth - bit)
        break;
    }

    return Math.Min(count, length);
  }

  /// <summary>Rounds a bit position up to the next word boundary.</summary>
  public static uint AlignWord(uint pos) => (pos + WordWidth - 1) & 0xFFFFFFE0;

  /// <summary>Words needed to hold <paramref name="bits"/> bits.</summary>
  public static uint Words(uint bits) => (bits + WordWidth - 1) >> WordWidthLog;
}
