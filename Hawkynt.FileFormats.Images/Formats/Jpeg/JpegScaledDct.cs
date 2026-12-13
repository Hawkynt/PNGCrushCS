using System;

namespace FileFormat.Jpeg;

/// <summary>Inverse DCTs that produce a quarter, a sixteenth or a sixty-fourth of a block's samples.</summary>
/// <remarks>
/// <para>
/// Converted from <c>jidctred.c</c> of the Independent JPEG Group's libjpeg as carried by
/// libjpeg-turbo (IJG licence; see THIRD_PARTY_NOTICES.md). The 8-to-4 and 8-to-2 steps there are
/// the Loeffler–Ligtenberg–Moschytz butterflies of the full inverse DCT with every pair (or quad) of
/// adjacent outputs averaged and the algebra simplified, so a 4x4 result is what the full 8x8 one
/// would give box-filtered by two — at a fraction of the arithmetic, and without the full-size
/// planes, upsampling and colour conversion that would follow it. 1x1 is the block's mean, which is
/// the DC coefficient over eight.
/// </para>
/// <para>
/// The constants are the library's own 13-bit fixed-point values, copied rather than recomputed.
/// Coefficients and quantisation table arrive in zigzag order, as everywhere else in this decoder;
/// the routines read them through <see cref="JpegZigZag.Order"/> into natural order.
/// </para>
/// </remarks>
internal static class JpegScaledDct {

  private const int CONST_BITS = 13;
  private const int PASS1_BITS = 2;

  private const int FIX_0_211164243 = 1730;
  private const int FIX_0_509795579 = 4176;
  private const int FIX_0_601344887 = 4926;
  private const int FIX_0_720959822 = 5906;
  private const int FIX_0_765366865 = 6270;
  private const int FIX_0_850430095 = 6967;
  private const int FIX_0_899976223 = 7373;
  private const int FIX_1_061594337 = 8697;
  private const int FIX_1_272758580 = 10426;
  private const int FIX_1_451774981 = 11893;
  private const int FIX_1_847759065 = 15137;
  private const int FIX_2_172734803 = 17799;
  private const int FIX_2_562915447 = 20995;
  private const int FIX_3_624509785 = 29692;

  /// <summary>Writes the <paramref name="size"/>-by-<paramref name="size"/> reduction of one block (size 4, 2 or 1).</summary>
  internal static void InverseDct(int size, ReadOnlySpan<short> coefficients, int[] quantTable, byte[] output, int outputOffset, int outputStride) {
    switch (size) {
      case 4:
        _Idct4x4(coefficients, quantTable, output, outputOffset, outputStride);
        break;
      case 2:
        _Idct2x2(coefficients, quantTable, output, outputOffset, outputStride);
        break;
      default:
        output[outputOffset] = _Clamp((int)_Descale(coefficients[0] * quantTable[0], 3) + 128);
        break;
    }
  }

  private static void _Idct4x4(ReadOnlySpan<short> coefficients, int[] quantTable, byte[] output, int outputOffset, int outputStride) {
    Span<int> input = stackalloc int[64];
    _Dequantize(coefficients, quantTable, input);
    Span<int> workspace = stackalloc int[8 * 4];

    // Pass 1: columns into the workspace. Column 4 is not needed by the second pass.
    for (var col = 0; col < 8; ++col) {
      if (col == 4)
        continue;

      if (input[8 + col] == 0 && input[16 + col] == 0 && input[24 + col] == 0
          && input[40 + col] == 0 && input[48 + col] == 0 && input[56 + col] == 0) {
        var dc = input[col] << PASS1_BITS;
        workspace[col] = dc;
        workspace[8 + col] = dc;
        workspace[16 + col] = dc;
        workspace[24 + col] = dc;
        continue;
      }

      long tmp0 = (long)input[col] << (CONST_BITS + 1);
      long z2 = input[16 + col];
      long z3 = input[48 + col];
      var tmp2 = z2 * FIX_1_847759065 + z3 * -FIX_0_765366865;
      var tmp10 = tmp0 + tmp2;
      var tmp12 = tmp0 - tmp2;

      long z1 = input[56 + col];
      z2 = input[40 + col];
      z3 = input[24 + col];
      long z4 = input[8 + col];

      tmp0 = z1 * -FIX_0_211164243 + z2 * FIX_1_451774981 + z3 * -FIX_2_172734803 + z4 * FIX_1_061594337;
      tmp2 = z1 * -FIX_0_509795579 + z2 * -FIX_0_601344887 + z3 * FIX_0_899976223 + z4 * FIX_2_562915447;

      workspace[col] = (int)_Descale(tmp10 + tmp2, CONST_BITS - PASS1_BITS + 1);
      workspace[24 + col] = (int)_Descale(tmp10 - tmp2, CONST_BITS - PASS1_BITS + 1);
      workspace[8 + col] = (int)_Descale(tmp12 + tmp0, CONST_BITS - PASS1_BITS + 1);
      workspace[16 + col] = (int)_Descale(tmp12 - tmp0, CONST_BITS - PASS1_BITS + 1);
    }

    // Pass 2: the four rows of the workspace into the output.
    for (var row = 0; row < 4; ++row) {
      var w = row * 8;
      var o = outputOffset + row * outputStride;
      if (workspace[w + 1] == 0 && workspace[w + 2] == 0 && workspace[w + 3] == 0
          && workspace[w + 5] == 0 && workspace[w + 6] == 0 && workspace[w + 7] == 0) {
        var dc = _Clamp((int)_Descale(workspace[w], PASS1_BITS + 3) + 128);
        output[o] = dc;
        output[o + 1] = dc;
        output[o + 2] = dc;
        output[o + 3] = dc;
        continue;
      }

      long tmp0 = (long)workspace[w] << (CONST_BITS + 1);
      var tmp2 = (long)workspace[w + 2] * FIX_1_847759065 + (long)workspace[w + 6] * -FIX_0_765366865;
      var tmp10 = tmp0 + tmp2;
      var tmp12 = tmp0 - tmp2;

      long z1 = workspace[w + 7];
      long z2 = workspace[w + 5];
      long z3 = workspace[w + 3];
      long z4 = workspace[w + 1];

      tmp0 = z1 * -FIX_0_211164243 + z2 * FIX_1_451774981 + z3 * -FIX_2_172734803 + z4 * FIX_1_061594337;
      tmp2 = z1 * -FIX_0_509795579 + z2 * -FIX_0_601344887 + z3 * FIX_0_899976223 + z4 * FIX_2_562915447;

      const int shift = CONST_BITS + PASS1_BITS + 3 + 1;
      output[o] = _Clamp((int)_Descale(tmp10 + tmp2, shift) + 128);
      output[o + 3] = _Clamp((int)_Descale(tmp10 - tmp2, shift) + 128);
      output[o + 1] = _Clamp((int)_Descale(tmp12 + tmp0, shift) + 128);
      output[o + 2] = _Clamp((int)_Descale(tmp12 - tmp0, shift) + 128);
    }
  }

  private static void _Idct2x2(ReadOnlySpan<short> coefficients, int[] quantTable, byte[] output, int outputOffset, int outputStride) {
    Span<int> input = stackalloc int[64];
    _Dequantize(coefficients, quantTable, input);
    Span<int> workspace = stackalloc int[8 * 2];

    // Pass 1: columns 0, 1, 3, 5 and 7; the even ones past the first do not reach a 2x2 result.
    for (var col = 0; col < 8; ++col) {
      if (col is 2 or 4 or 6)
        continue;

      if (input[8 + col] == 0 && input[24 + col] == 0 && input[40 + col] == 0 && input[56 + col] == 0) {
        var dc = input[col] << PASS1_BITS;
        workspace[col] = dc;
        workspace[8 + col] = dc;
        continue;
      }

      var tmp10 = (long)input[col] << (CONST_BITS + 2);
      var tmp0 = (long)input[56 + col] * -FIX_0_720959822
                 + (long)input[40 + col] * FIX_0_850430095
                 + (long)input[24 + col] * -FIX_1_272758580
                 + (long)input[8 + col] * FIX_3_624509785;

      workspace[col] = (int)_Descale(tmp10 + tmp0, CONST_BITS - PASS1_BITS + 2);
      workspace[8 + col] = (int)_Descale(tmp10 - tmp0, CONST_BITS - PASS1_BITS + 2);
    }

    // Pass 2: the two rows.
    for (var row = 0; row < 2; ++row) {
      var w = row * 8;
      var o = outputOffset + row * outputStride;
      if (workspace[w + 1] == 0 && workspace[w + 3] == 0 && workspace[w + 5] == 0 && workspace[w + 7] == 0) {
        var dc = _Clamp((int)_Descale(workspace[w], PASS1_BITS + 3) + 128);
        output[o] = dc;
        output[o + 1] = dc;
        continue;
      }

      var tmp10 = (long)workspace[w] << (CONST_BITS + 2);
      var tmp0 = (long)workspace[w + 7] * -FIX_0_720959822
                 + (long)workspace[w + 5] * FIX_0_850430095
                 + (long)workspace[w + 3] * -FIX_1_272758580
                 + (long)workspace[w + 1] * FIX_3_624509785;

      const int shift = CONST_BITS + PASS1_BITS + 3 + 2;
      output[o] = _Clamp((int)_Descale(tmp10 + tmp0, shift) + 128);
      output[o + 1] = _Clamp((int)_Descale(tmp10 - tmp0, shift) + 128);
    }
  }

  /// <summary>Dequantises the zigzag-ordered block into natural order.</summary>
  private static void _Dequantize(ReadOnlySpan<short> coefficients, int[] quantTable, Span<int> natural) {
    for (var i = 0; i < 64; ++i)
      natural[JpegZigZag.Order[i]] = coefficients[i] * quantTable[i];
  }

  /// <summary>IJG's DESCALE: a right shift that rounds to nearest.</summary>
  private static long _Descale(long value, int shift) => (value + (1L << (shift - 1))) >> shift;

  private static byte _Clamp(int value) => (byte)Math.Clamp(value, 0, 255);
}
