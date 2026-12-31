using System;

namespace FileFormat.Codecs.Av2;

/// <summary>Integer helpers the decoding process is written in.</summary>
internal static class Av2Math {
  internal static int Clip3(int low, int high, int value) => value < low ? low : value > high ? high : value;
  internal static long Clip3(long low, long high, long value) => value < low ? low : value > high ? high : value;

  /// <summary>Divides by a power of two and rounds half up.</summary>
  internal static int Round2(int value, int bits) => bits == 0 ? value : (value + (1 << (bits - 1))) >> bits;
  internal static long Round2(long value, int bits) => bits == 0 ? value : (value + (1L << (bits - 1))) >> bits;

  /// <summary>Divides by a power of two and rounds half away from zero.</summary>
  internal static int Round2Signed(int value, int bits) => value >= 0 ? Round2(value, bits) : -Round2(-value, bits);
  internal static long Round2Signed(long value, int bits) => value >= 0 ? Round2(value, bits) : -Round2(-value, bits);

  internal static int FloorLog2(int value) => value <= 0 ? 0 : 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)value);
  internal static int FloorLog2(long value) => value <= 0 ? 0 : 63 - System.Numerics.BitOperations.LeadingZeroCount((ulong)value);
  internal static int CeilLog2(long value) => value < 2 ? 0 : FloorLog2(value - 1) + 1;
  internal static int CeilLog2(int value) => value < 2 ? 0 : FloorLog2(value - 1) + 1;

  internal static void Copy(ReadOnlySpan<int> source, Span<int> target) => source.CopyTo(target);
  internal static void Copy(ReadOnlySpan<Av2Mv> source, Span<Av2Mv> target) => source.CopyTo(target);
  internal static void Copy(int[][] source, int[][] target) {
    for (var i = 0; i < source.Length; ++i)
      Copy(source[i], target[i]);
  }

  internal static T[][] Grid<T>(int rows, int columns) {
    var result = new T[rows][];
    for (var i = 0; i < rows; ++i)
      result[i] = new T[columns];
    return result;
  }

  internal static T[] Fill<T>(int count, Func<T> create) {
    var result = new T[count];
    for (var i = 0; i < count; ++i)
      result[i] = create();
    return result;
  }
}
