using System;

namespace FileFormat.JpegXt;

/// <summary>
/// The fixed-point inverse DCT JPEG XT reconstruction is defined against (ISO/IEC 18477-3 and the
/// reference software of ISO/IEC 18477-5), bit for bit.
/// </summary>
/// <remarks>
/// <para>
/// The factorisation is the Loeffler–Ligtenberg–Moschytz one of the Independent JPEG Group's
/// <c>jidctint.c</c> (IJG licence, see THIRD-PARTY-NOTICE.IJG.txt beside the JPEG reader), with the
/// rotation constants rounded to nine fractional bits and no intermediate fraction between the two
/// passes. Rows go first, columns second; the first pass rounds away its nine bits, the second its
/// nine bits and the factor of eight of the two passes.
/// </para>
/// <para>
/// Exactness matters here and nowhere else in the package: a lossless JPEG XT file codes the
/// difference between the original and the legacy picture as this transform reconstructs it, so a
/// decoder rounding one sample differently loses the lossless property on that sample.
/// </para>
/// <para>
/// The output carries <c>preshift</c> fractional bits, which is how the colour transformation that
/// follows keeps its precision; a DC offset is folded into the first coefficient beforehand.
/// </para>
/// </remarks>
internal static class JpegXtIdct {

  private const int _FixBits = 9;

  private static long _Fix(double x) => (long)(short)(x * (1 << _FixBits) + 0.5);

  private static readonly long _C0541 = _Fix(0.541196100);
  private static readonly long _C1847 = _Fix(1.847759065);
  private static readonly long _C0765 = _Fix(0.765366865);
  private static readonly long _C1175 = _Fix(1.175875602);
  private static readonly long _C0298 = _Fix(0.298631336);
  private static readonly long _C2053 = _Fix(2.053119869);
  private static readonly long _C3072 = _Fix(3.072711026);
  private static readonly long _C1501 = _Fix(1.501321110);
  private static readonly long _C0899 = _Fix(0.899976223);
  private static readonly long _C2562 = _Fix(2.562915447);
  private static readonly long _C1961 = _Fix(1.961570560);
  private static readonly long _C0390 = _Fix(0.390180644);

  /// <summary>Dequantises and inverse-transforms one block.</summary>
  /// <param name="coefficients">Sixty-four coefficients, natural order.</param>
  /// <param name="quantizer">Sixty-four quantiser steps, natural order.</param>
  /// <param name="preshift">Fractional bits the output carries.</param>
  /// <param name="dcOffset">The level shift, in sample units.</param>
  /// <param name="output">Sixty-four samples, row by row.</param>
  public static void Inverse(ReadOnlySpan<int> coefficients, ReadOnlySpan<int> quantizer, int preshift, long dcOffset, Span<long> output) {
    Span<long> q = stackalloc long[64];
    for (var i = 0; i < 64; ++i)
      q[i] = (long)coefficients[i] * ((long)quantizer[i] << preshift);

    q[0] += dcOffset << (preshift + 3);

    // Rows: the horizontal frequencies of each row.
    for (var row = 0; row < 64; row += 8)
      _Pass(q, output, row, 1, 1 << (_FixBits - 1), _FixBits);

    // Columns, removing the transform's scaling of eight as well.
    for (var col = 0; col < 8; ++col)
      _Pass(output, output, col, 8, 1 << (_FixBits + 3 - 1), _FixBits + 3);
  }

  private static void _Pass(ReadOnlySpan<long> s, Span<long> d, int at, int step, long round, int shift) {
    // Even part.
    var tz2 = s[at + 2 * step];
    var tz3 = s[at + 6 * step];
    var z1 = (tz2 + tz3) * _C0541;
    var tmp2 = z1 + tz3 * -_C1847;
    var tmp3 = z1 + tz2 * _C0765;
    tz2 = s[at];
    tz3 = s[at + 4 * step];
    var tmp0 = (tz2 + tz3) << _FixBits;
    var tmp1 = (tz2 - tz3) << _FixBits;
    var tmp10 = tmp0 + tmp3;
    var tmp13 = tmp0 - tmp3;
    var tmp11 = tmp1 + tmp2;
    var tmp12 = tmp1 - tmp2;

    // Odd part.
    var t0 = s[at + 7 * step];
    var t1 = s[at + 5 * step];
    var t2 = s[at + 3 * step];
    var t3 = s[at + step];
    var u1 = t0 + t3;
    var u2 = t1 + t2;
    var u3 = t0 + t2;
    var u4 = t1 + t3;
    var z5 = (u3 + u4) * _C1175;
    tmp0 = t0 * _C0298;
    tmp1 = t1 * _C2053;
    tmp2 = t2 * _C3072;
    tmp3 = t3 * _C1501;
    z1 = u1 * -_C0899;
    var z2 = u2 * -_C2562;
    var z3 = u3 * -_C1961 + z5;
    var z4 = u4 * -_C0390 + z5;
    tmp0 += z1 + z3;
    tmp1 += z2 + z4;
    tmp2 += z2 + z3;
    tmp3 += z1 + z4;

    d[at] = (tmp10 + tmp3 + round) >> shift;
    d[at + 7 * step] = (tmp10 - tmp3 + round) >> shift;
    d[at + step] = (tmp11 + tmp2 + round) >> shift;
    d[at + 6 * step] = (tmp11 - tmp2 + round) >> shift;
    d[at + 2 * step] = (tmp12 + tmp1 + round) >> shift;
    d[at + 5 * step] = (tmp12 - tmp1 + round) >> shift;
    d[at + 3 * step] = (tmp13 + tmp0 + round) >> shift;
    d[at + 4 * step] = (tmp13 - tmp0 + round) >> shift;
  }
}
