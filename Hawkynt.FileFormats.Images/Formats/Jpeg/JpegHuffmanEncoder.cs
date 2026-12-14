using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace FileFormat.Jpeg;

/// <summary>Huffman encoding helpers: encode DC/AC coefficients and build optimal tables.</summary>
/// <remarks>
/// A block is walked by its non-zero coefficients only: a vector compare makes a 64-bit mask of
/// them and each step jumps to the next set bit, the zeros between two being the run. That is
/// libjpeg-turbo's approach in jchuff.c. Most coefficients of a quantised block are zero, so this
/// visits a handful where the plain loop visited all 63. The size category of a value is its bit
/// length, read off the leading-zero count rather than counted out a bit at a time.
/// </remarks>
internal static class JpegHuffmanEncoder {

  /// <summary>Encodes a single DC coefficient difference.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public static void EncodeDc(JpegBitWriter writer, JpegHuffmanTable table, int dcDiff) {
    var category = _CategoryOf(dcDiff);
    var length = table.EhufSi[category];
    var code = (uint)table.EhufCo[category];
    writer.WriteMaskedBits((code << category) | _EncodeValue(dcDiff, category), length + category);
  }

  /// <summary>Encodes AC coefficients for indices start..end from a coefficient block.</summary>
  public static void EncodeAcBlock(JpegBitWriter writer, JpegHuffmanTable table, ReadOnlySpan<short> coefficients, int start, int end) {
    var mask = NonZeroMask(coefficients) & _RangeMask(start, end);
    var codes = table.EhufCo;
    var lengths = table.EhufSi;
    var previous = start - 1;

    while (mask != 0) {
      var k = BitOperations.TrailingZeroCount(mask);
      mask &= mask - 1;
      var run = k - previous - 1;
      previous = k;

      for (; run > 15; run -= 16)
        writer.WriteMaskedBits((uint)codes[0xF0], lengths[0xF0]); // ZRL

      int value = coefficients[k];
      var category = _CategoryOf(value);
      var symbol = (run << 4) | category;
      writer.WriteMaskedBits(((uint)codes[symbol] << category) | _EncodeValue(value, category), lengths[symbol] + category);
    }

    // EOB if not at end
    if (previous < end)
      writer.WriteMaskedBits((uint)codes[0x00], lengths[0x00]);
  }

  /// <summary>Counts DC symbol frequencies for optimal Huffman table construction.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public static void CountDcFrequencies(long[] freq, int dcDiff) => ++freq[_CategoryOf(dcDiff)];

  /// <summary>Counts AC symbol frequencies for optimal Huffman table construction.</summary>
  public static void CountAcFrequencies(long[] freq, ReadOnlySpan<short> coefficients, int start, int end) {
    var mask = NonZeroMask(coefficients) & _RangeMask(start, end);
    var previous = start - 1;

    while (mask != 0) {
      var k = BitOperations.TrailingZeroCount(mask);
      mask &= mask - 1;
      var run = k - previous - 1;
      previous = k;

      for (; run > 15; run -= 16)
        ++freq[0xF0]; // ZRL

      ++freq[(run << 4) | _CategoryOf(coefficients[k])];
    }

    if (previous < end)
      ++freq[0x00]; // EOB
  }

  /// <summary>Bit k set where coefficient k of the 64 is not zero.</summary>
  public static ulong NonZeroMask(ReadOnlySpan<short> coefficients) {
    if (coefficients.Length < 64)
      throw new ArgumentException("A block has 64 coefficients.", nameof(coefficients));

    ref var first = ref MemoryMarshal.GetReference(coefficients);
    if (Vector256.IsHardwareAccelerated) {
      var zero = Vector256<short>.Zero;
      var q0 = Vector256.Equals(Vector256.LoadUnsafe(ref first, 0), zero).ExtractMostSignificantBits();
      var q1 = Vector256.Equals(Vector256.LoadUnsafe(ref first, 16), zero).ExtractMostSignificantBits();
      var q2 = Vector256.Equals(Vector256.LoadUnsafe(ref first, 32), zero).ExtractMostSignificantBits();
      var q3 = Vector256.Equals(Vector256.LoadUnsafe(ref first, 48), zero).ExtractMostSignificantBits();
      return ~(q0 | ((ulong)q1 << 16) | ((ulong)q2 << 32) | ((ulong)q3 << 48));
    }

    if (Vector128.IsHardwareAccelerated) {
      var zero = Vector128<short>.Zero;
      ulong zeros = 0;
      for (var i = 0; i < 8; ++i)
        zeros |= (ulong)Vector128.Equals(Vector128.LoadUnsafe(ref first, (nuint)(i * 8)), zero).ExtractMostSignificantBits() << (i * 8);
      return ~zeros;
    }

    ulong mask = 0;
    for (var k = 0; k < 64; ++k)
      if (coefficients[k] != 0)
        mask |= 1UL << k;
    return mask;
  }

  /// <summary>Bits start..end inclusive.</summary>
  private static ulong _RangeMask(int start, int end)
    => (end >= 63 ? ulong.MaxValue : (1UL << (end + 1)) - 1) & ~((1UL << start) - 1);

  /// <summary>Returns the JPEG bit category (number of bits needed) for a value.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static int _CategoryOf(int value) {
    var magnitude = value < 0 ? -value : value;
    return 32 - BitOperations.LeadingZeroCount((uint)magnitude);
  }

  /// <summary>Encodes a value for JPEG's bit representation (complement for negatives), masked to its category.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static uint _EncodeValue(int value, int category) {
    // A negative value is sent as value - 1 in its low category bits: (value >> 31) is -1 for those.
    var bits = (uint)(value + (value >> 31));
    return bits & (uint)((1UL << category) - 1);
  }
}
