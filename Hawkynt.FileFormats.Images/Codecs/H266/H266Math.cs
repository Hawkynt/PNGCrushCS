using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FileFormat.Codecs.H266;

/// <summary>The mathematical functions of clause 5.8 the runtime has no name for.</summary>
internal static class H266Math {

  internal static int Log2(int value) => BitOperations.Log2((uint)value);

  internal static int CeilLog2(int value) => value <= 1 ? 0 : BitOperations.Log2((uint)(value - 1)) + 1;

  internal static int CeilShift(int value, int shift) => (value + (1 << shift) - 1) >> shift;

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  internal static int Clip(int value, int minimum, int maximum) => value < minimum ? minimum : value > maximum ? maximum : value;

  /// <summary>Limits a value to a sample's range, whose highest value is <paramref name="maximum"/>.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  internal static int ClipSample(int value, int maximum) => (uint)value <= (uint)maximum ? value : value < 0 ? 0 : maximum;

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  internal static int Sign(int value) => (value >> 31) | (int)((uint)-value >> 31);

  /// <summary>Adds the products of a line of values and a factor to another line.</summary>
  internal static void AddScaled(Span<int> target, ReadOnlySpan<int> source, int factor) {
    var i = 0;
    if (Vector.IsHardwareAccelerated && target.Length >= Vector<int>.Count) {
      var wideTarget = MemoryMarshal.Cast<int, Vector<int>>(target);
      var wideSource = MemoryMarshal.Cast<int, Vector<int>>(source);
      for (var j = 0; j < wideTarget.Length; ++j)
        wideTarget[j] += wideSource[j] * factor;

      i = wideTarget.Length * Vector<int>.Count;
    }

    for (; i < target.Length; ++i)
      target[i] += source[i] * factor;
  }

  /// <summary>Copies samples into a line of wider values.</summary>
  internal static void Widen(ReadOnlySpan<ushort> source, Span<int> target) {
    var i = 0;
    if (Vector.IsHardwareAccelerated)
      for (; i <= source.Length - Vector<ushort>.Count; i += Vector<ushort>.Count) {
        Vector.Widen(new Vector<ushort>(source[i..]), out var low, out var high);
        Vector.AsVectorInt32(low).CopyTo(target[i..]);
        Vector.AsVectorInt32(high).CopyTo(target[(i + Vector<int>.Count)..]);
      }

    for (; i < source.Length; ++i)
      target[i] = source[i];
  }
}
