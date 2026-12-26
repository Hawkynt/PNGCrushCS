using System;

namespace FileFormat.Codecs.Dirac;

/// <summary>
/// Inverse quantisation, ST 2042-1:2022 13.3.1 <c>inverse_quant</c>: the magnitude times the quantisation
/// factor, plus the offset and two, divided by four, with the sign restored.
/// </summary>
/// <remarks>
/// The arithmetic is carried wide and the result saturated to 32 bits. FFmpeg computes the same value
/// in 32-bit (and, at eight bits, stores it in 16-bit) arithmetic and so wraps where this saturates; the
/// two agree for every coefficient a conforming stream can hold, which is bounded by the sample depth.
/// </remarks>
internal static class DiracQuantiser {

  /// <summary>The highest quantisation index any syntax can state: an eight-bit high-quality slice index.</summary>
  internal const int MaximumIndex = 255;

  private static readonly long[] _Factors = _Build(static index => DiracTables.QuantFactor(index));
  private static readonly long[] _IntraOffsets = _Build(static index => DiracTables.IntraQuantOffset(index) + 2);
  private static readonly long[] _InterOffsets = _Build(static index => DiracTables.InterQuantOffset(index) + 2);

  private static long[] _Build(Func<int, Int128> compute) {
    var values = new long[MaximumIndex + 1];
    for (var i = 0; i <= MaximumIndex; ++i) {
      var value = compute(i);
      values[i] = value > long.MaxValue ? long.MaxValue : (long)value;
    }

    return values;
  }

  /// <summary>Dequantises a coefficient magnitude read from the stream; zero stays zero.</summary>
  internal static int Magnitude(uint magnitude, int index, bool intra) {
    if (magnitude == 0)
      return 0;

    var factor = _Factors[index];
    var offset = intra ? _IntraOffsets[index] : _InterOffsets[index];
    if (factor > int.MaxValue || offset > int.MaxValue)
      return int.MaxValue;

    var value = (magnitude * factor + offset) >> 2;
    return value > int.MaxValue ? int.MaxValue : (int)value;
  }

  /// <summary>Dequantises a signed coefficient value.</summary>
  internal static int Signed(long value, int index, bool intra) {
    if (value == 0)
      return 0;

    var magnitude = value < 0 ? -value : value;
    var result = Magnitude(magnitude > uint.MaxValue ? uint.MaxValue : (uint)magnitude, index, intra);
    return value < 0 ? -result : result;
  }
}
