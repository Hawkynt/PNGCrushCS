using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace FileFormat.Jpeg;

/// <summary><see cref="JpegDct.InverseDct"/> with eight columns, then eight rows, at a time.</summary>
/// <remarks>
/// <para>
/// The same integer transform — libjpeg's <c>jidctint</c>, which the scalar version follows — in
/// 32-bit lanes: the first pass runs down all eight columns together with the block's rows as
/// vectors, the block is transposed, and the second pass runs along all eight rows together. The
/// arithmetic is the scalar version's operation for operation, wrapping where it wraps, so the
/// samples are the same.
/// </para>
/// <para>
/// The scalar version short-cuts a column, and a row, whose AC terms are all zero. The short cuts
/// are not the general formula in disguise: on coefficients large enough to overflow it (which a
/// damaged file can hold) they give a different number. So both are worked out here and each lane
/// takes the one the scalar version would have used. A block with no AC terms at all, common in
/// flat areas, is filled with its one value directly.
/// </para>
/// </remarks>
internal static class JpegDctVector {

  private const int FIX_0_298631336 = 2446;
  private const int FIX_0_390180644 = 3196;
  private const int FIX_0_541196100 = 4433;
  private const int FIX_0_765366865 = 6270;
  private const int FIX_0_899976223 = 7373;
  private const int FIX_1_175875602 = 9633;
  private const int FIX_1_501321110 = 12299;
  private const int FIX_1_847759065 = 15137;
  private const int FIX_1_961570560 = 16069;
  private const int FIX_2_053119869 = 16819;
  private const int FIX_2_562915447 = 20995;
  private const int FIX_3_072711026 = 25172;

  private const int CONST_BITS = 13;
  private const int PASS1_BITS = 2;

  public static bool IsSupported => Avx2.IsSupported;

  public static void InverseDct(ReadOnlySpan<short> coefficients, int[] quantTable, byte[] output, int outputOffset, int outputStride) {
    // A block with nothing but DC: every sample is the one value the scalar version's short cuts give.
    if (_AcIsZero(coefficients)) {
      var dc = coefficients[0] * quantTable[0];
      var value = (byte)(Math.Clamp(((dc << PASS1_BITS) + (1 << (PASS1_BITS + 2))) >> (PASS1_BITS + 3), -128, 127) + 128);
      for (var row = 0; row < 8; ++row)
        output.AsSpan(outputOffset + row * outputStride, 8).Fill(value);

      return;
    }

    Span<int> workspace = stackalloc int[64];
    var order = JpegZigZag.Order;
    for (var i = 0; i < 64; ++i)
      workspace[order[i]] = coefficients[i] * quantTable[i];

    ref var w = ref MemoryMarshal.GetReference(workspace);
    var r0 = Vector256.LoadUnsafe(ref w, 0);
    var r1 = Vector256.LoadUnsafe(ref w, 8);
    var r2 = Vector256.LoadUnsafe(ref w, 16);
    var r3 = Vector256.LoadUnsafe(ref w, 24);
    var r4 = Vector256.LoadUnsafe(ref w, 32);
    var r5 = Vector256.LoadUnsafe(ref w, 40);
    var r6 = Vector256.LoadUnsafe(ref w, 48);
    var r7 = Vector256.LoadUnsafe(ref w, 56);

    // Pass 1, down the columns; a column with no AC terms is its DC term scaled up.
    {
      var flat = Vector256.Equals(r1 | r2 | r3 | r4 | r5 | r6 | r7, Vector256<int>.Zero);
      var dc = Vector256.ShiftLeft(r0, PASS1_BITS);
      _Pass(r0, r1, r2, r3, r4, r5, r6, r7, CONST_BITS - PASS1_BITS,
        out var y0, out var y1, out var y2, out var y3, out var y4, out var y5, out var y6, out var y7);
      r0 = Vector256.ConditionalSelect(flat, dc, y0);
      r1 = Vector256.ConditionalSelect(flat, dc, y1);
      r2 = Vector256.ConditionalSelect(flat, dc, y2);
      r3 = Vector256.ConditionalSelect(flat, dc, y3);
      r4 = Vector256.ConditionalSelect(flat, dc, y4);
      r5 = Vector256.ConditionalSelect(flat, dc, y5);
      r6 = Vector256.ConditionalSelect(flat, dc, y6);
      r7 = Vector256.ConditionalSelect(flat, dc, y7);
    }

    // Pass 2, along the rows: lane r of t[j] is row r's j-th term.
    _Transpose(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
    {
      var flat = Vector256.Equals(r1 | r2 | r3 | r4 | r5 | r6 | r7, Vector256<int>.Zero);
      var level = Vector256.Create(128);
      var top = Vector256.Create(255);
      var flatValue = Vector256.Min(Vector256.Max(
        Vector256.ShiftRightArithmetic(r0 + Vector256.Create(1 << (PASS1_BITS + 2)), PASS1_BITS + 3) + level,
        Vector256<int>.Zero), top);
      _Pass(r0, r1, r2, r3, r4, r5, r6, r7, CONST_BITS + PASS1_BITS + 3,
        out var y0, out var y1, out var y2, out var y3, out var y4, out var y5, out var y6, out var y7);
      Vector256<int> Sample(Vector256<int> y) => Vector256.ConditionalSelect(flat, flatValue, Vector256.Min(Vector256.Max(y + level, Vector256<int>.Zero), top));
      r0 = Sample(y0);
      r1 = Sample(y1);
      r2 = Sample(y2);
      r3 = Sample(y3);
      r4 = Sample(y4);
      r5 = Sample(y5);
      r6 = Sample(y6);
      r7 = Sample(y7);
    }

    // Back to rows of samples, and down to bytes.
    _Transpose(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
    var rows01 = Vector256.Narrow(r0, r1);
    var rows23 = Vector256.Narrow(r2, r3);
    var rows45 = Vector256.Narrow(r4, r5);
    var rows67 = Vector256.Narrow(r6, r7);
    var rows0123 = Vector256.Narrow(rows01, rows23).AsUInt64();
    var rows4567 = Vector256.Narrow(rows45, rows67).AsUInt64();
    ref var target = ref MemoryMarshal.GetArrayDataReference(output);
    for (var row = 0; row < 4; ++row) {
      Unsafe.WriteUnaligned(ref Unsafe.Add(ref target, outputOffset + row * outputStride), rows0123.GetElement(row));
      Unsafe.WriteUnaligned(ref Unsafe.Add(ref target, outputOffset + (row + 4) * outputStride), rows4567.GetElement(row));
    }
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static bool _AcIsZero(ReadOnlySpan<short> coefficients) {
    ref var c = ref MemoryMarshal.GetReference(coefficients);
    var first = Vector256.LoadUnsafe(ref c, 0) & Vector256.Create((short)0, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1);
    var rest = Vector256.LoadUnsafe(ref c, 16) | Vector256.LoadUnsafe(ref c, 32) | Vector256.LoadUnsafe(ref c, 48);
    return (first | rest) == Vector256<short>.Zero;
  }

  /// <summary>One pass of the transform on eight lanes, rounded and shifted down by <paramref name="shift"/>.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static void _Pass(
    Vector256<int> x0, Vector256<int> x1, Vector256<int> x2, Vector256<int> x3,
    Vector256<int> x4, Vector256<int> x5, Vector256<int> x6, Vector256<int> x7, int shift,
    out Vector256<int> y0, out Vector256<int> y1, out Vector256<int> y2, out Vector256<int> y3,
    out Vector256<int> y4, out Vector256<int> y5, out Vector256<int> y6, out Vector256<int> y7) {
    // Even part.
    var z1 = (x2 + x6) * FIX_0_541196100;
    var tmp2 = z1 - x6 * FIX_1_847759065;
    var tmp3 = z1 + x2 * FIX_0_765366865;

    var tmp0 = Vector256.ShiftLeft(x0 + x4, CONST_BITS);
    var tmp1 = Vector256.ShiftLeft(x0 - x4, CONST_BITS);

    var tmp10 = tmp0 + tmp3;
    var tmp13 = tmp0 - tmp3;
    var tmp11 = tmp1 + tmp2;
    var tmp12 = tmp1 - tmp2;

    // Odd part.
    tmp0 = x7;
    tmp1 = x5;
    tmp2 = x3;
    tmp3 = x1;

    z1 = tmp0 + tmp3;
    var z2 = tmp1 + tmp2;
    var z3 = tmp0 + tmp2;
    var z4 = tmp1 + tmp3;
    var z5 = (z3 + z4) * FIX_1_175875602;

    tmp0 *= FIX_0_298631336;
    tmp1 *= FIX_2_053119869;
    tmp2 *= FIX_3_072711026;
    tmp3 *= FIX_1_501321110;
    z1 = -z1 * FIX_0_899976223;
    z2 = -z2 * FIX_2_562915447;
    z3 = -z3 * FIX_1_961570560;
    z4 = -z4 * FIX_0_390180644;

    z3 += z5;
    z4 += z5;

    tmp0 += z1 + z3;
    tmp1 += z2 + z4;
    tmp2 += z2 + z3;
    tmp3 += z1 + z4;

    var round = Vector256.Create(1 << (shift - 1));
    y0 = Vector256.ShiftRightArithmetic(tmp10 + tmp3 + round, shift);
    y7 = Vector256.ShiftRightArithmetic(tmp10 - tmp3 + round, shift);
    y1 = Vector256.ShiftRightArithmetic(tmp11 + tmp2 + round, shift);
    y6 = Vector256.ShiftRightArithmetic(tmp11 - tmp2 + round, shift);
    y2 = Vector256.ShiftRightArithmetic(tmp12 + tmp1 + round, shift);
    y5 = Vector256.ShiftRightArithmetic(tmp12 - tmp1 + round, shift);
    y3 = Vector256.ShiftRightArithmetic(tmp13 + tmp0 + round, shift);
    y4 = Vector256.ShiftRightArithmetic(tmp13 - tmp0 + round, shift);
  }

  /// <summary>Transposes eight vectors of eight lanes in place.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static void _Transpose(
    ref Vector256<int> r0, ref Vector256<int> r1, ref Vector256<int> r2, ref Vector256<int> r3,
    ref Vector256<int> r4, ref Vector256<int> r5, ref Vector256<int> r6, ref Vector256<int> r7) {
    var t0 = Avx2.UnpackLow(r0, r1);
    var t1 = Avx2.UnpackHigh(r0, r1);
    var t2 = Avx2.UnpackLow(r2, r3);
    var t3 = Avx2.UnpackHigh(r2, r3);
    var t4 = Avx2.UnpackLow(r4, r5);
    var t5 = Avx2.UnpackHigh(r4, r5);
    var t6 = Avx2.UnpackLow(r6, r7);
    var t7 = Avx2.UnpackHigh(r6, r7);

    var u0 = Avx2.UnpackLow(t0.AsInt64(), t2.AsInt64()).AsInt32();
    var u1 = Avx2.UnpackHigh(t0.AsInt64(), t2.AsInt64()).AsInt32();
    var u2 = Avx2.UnpackLow(t1.AsInt64(), t3.AsInt64()).AsInt32();
    var u3 = Avx2.UnpackHigh(t1.AsInt64(), t3.AsInt64()).AsInt32();
    var u4 = Avx2.UnpackLow(t4.AsInt64(), t6.AsInt64()).AsInt32();
    var u5 = Avx2.UnpackHigh(t4.AsInt64(), t6.AsInt64()).AsInt32();
    var u6 = Avx2.UnpackLow(t5.AsInt64(), t7.AsInt64()).AsInt32();
    var u7 = Avx2.UnpackHigh(t5.AsInt64(), t7.AsInt64()).AsInt32();

    r0 = Avx2.Permute2x128(u0, u4, 0x20);
    r1 = Avx2.Permute2x128(u1, u5, 0x20);
    r2 = Avx2.Permute2x128(u2, u6, 0x20);
    r3 = Avx2.Permute2x128(u3, u7, 0x20);
    r4 = Avx2.Permute2x128(u0, u4, 0x31);
    r5 = Avx2.Permute2x128(u1, u5, 0x31);
    r6 = Avx2.Permute2x128(u2, u6, 0x31);
    r7 = Avx2.Permute2x128(u3, u7, 0x31);
  }
}
