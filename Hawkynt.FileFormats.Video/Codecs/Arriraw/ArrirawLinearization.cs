using System;

namespace FileFormat.Codecs.Arriraw;

/// <summary>Expands stored AL codes according to SMPTE RDD 54:2022, section 6.2.3.</summary>
/// <remarks>
/// The result is a photosite response, not a white-balanced, demosaiced or LogC-encoded colour.
/// An int preserves the result of the disclosed equation even for code values outside the nominal
/// 18-bit sensor response range; no undocumented saturation is applied.
/// </remarks>
internal static class ArrirawLinearization {
  internal static int Expand(int code, int precision) {
    if (precision is not (12 or 13))
      throw new ArgumentOutOfRangeException(nameof(precision));
    if (code < 0 || code >= (1 << precision))
      throw new ArgumentOutOfRangeException(nameof(code));

    if (code < 1024)
      return code;

    var exponent = code >> 9;
    var mantissa = code & 511;
    return ((1025 + 2 * mantissa) << (exponent - 2)) - 1;
  }
}
