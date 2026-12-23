using System;
using X = FileFormat.Codecs.Pvw2.Pvw2Extended;

namespace FileFormat.Codecs.Pvw2;

/// <summary>
/// The inverse "b09" wavelet (the CDF 9/7 pair) exactly as the vendor decoder rounds it (<c>SPEC.md</c>
/// section 8): edge samples and most lines in 64-bit-significand arithmetic stored as single precision,
/// and the middle of long, aligned line groups in a fixed tree of single-precision operations.
/// </summary>
internal static class Pvw2Synthesis {

  // Synthesis low-pass taps, applied to the low band: centre, then distance 1, 2, 3.
  private const float _LOW_0 = 0.788486004f;
  private const float _LOW_1 = 0.418092012f;
  private const float _LOW_2 = -0.040688999f;
  private const float _LOW_3 = -0.064539f;

  // Synthesis high-pass taps, applied to the high band: centre, then distance 1 to 4.
  private const float _HIGH_0 = 0.852698982f;
  private const float _HIGH_1 = -0.377402991f;
  private const float _HIGH_2 = -0.110624f;
  private const float _HIGH_3 = 0.023848999f;
  private const float _HIGH_4 = 0.037827998f;

  /// <summary>Lines are taken eight at a time, and only a full group of eight runs the single-precision tree.</summary>
  private const int _GROUP = 8;

  private static readonly X _low0 = _LOW_0, _low1 = _LOW_1, _low2 = _LOW_2, _low3 = _LOW_3;
  private static readonly X _high0 = _HIGH_0, _high1 = _HIGH_1, _high2 = _HIGH_2, _high3 = _HIGH_3, _high4 = _HIGH_4;
  private static readonly X _two = 2f;

  /// <summary>
  /// Rebuilds a plane in place from its band buffer: <paramref name="levels"/> levels, coarsest first, over
  /// a <paramref name="width"/> x <paramref name="height"/> padded plane.
  /// </summary>
  public static void Inverse(float[] buffer, int width, int height, int levels) {
    var scratch = new float[width * height / 2];
    var other = new float[width * height / 2];
    for (var level = levels - 1; level >= 0; --level) {
      var w = width >> level;
      var h = height >> level;
      var halfW = w / 2;
      var halfH = h / 2;
      var quarter = halfW * halfH;

      // Rows: each row of the low and high horizontal bands becomes one column of a column-major temporary.
      _Lines(buffer, 0, buffer, 2 * quarter, halfW, halfH, halfW, scratch, 1, halfH, halfH);
      _Lines(buffer, quarter, buffer, 3 * quarter, halfW, halfH, halfW, other, 1, halfH, halfH);

      // Columns: each column of the two temporaries becomes one column of the region, row-major at stride w.
      _Lines(scratch, 0, other, 0, halfH, w, halfH, buffer, 1, w, w);
    }
  }

  /// <summary>
  /// Synthesises <paramref name="lines"/> lines of <paramref name="count"/> low and <paramref name="count"/>
  /// high samples each. Line i's inputs start <paramref name="inputStep"/> * i into each source, its output
  /// sample x lands at <paramref name="outputLine"/> * i + <paramref name="outputStride"/> * x.
  /// </summary>
  private static void _Lines(
    float[] lowSource, int lowStart, float[] highSource, int highStart, int count, int lines, int inputStep,
    float[] output, int outputLine, int outputStride, int alignmentStride) {
    var vectorCount = count - 4 >= _GROUP && count % 4 == 0 && alignmentStride % 4 == 0 ? _GROUP * ((count - 4) / _GROUP) : 0;
    var fullGroupLines = lines / _GROUP * _GROUP;
    var result = new float[2 * count];
    var low = new float[count];
    var high = new float[count];
    for (var line = 0; line < lines; ++line) {
      Array.Copy(lowSource, lowStart + line * inputStep, low, 0, count);
      Array.Copy(highSource, highStart + line * inputStep, high, 0, count);
      _Line(low, high, result, line < fullGroupLines ? vectorCount : 0);
      var at = line * outputLine;
      for (var x = 0; x < result.Length; ++x)
        output[at + x * outputStride] = result[x];
    }
  }

  /// <summary>One line; the middle outputs k = 2 .. 1 + <paramref name="vectorCount"/> take the single-precision tree.</summary>
  private static void _Line(float[] low, float[] high, float[] result, int vectorCount) {
    var n = low.Length;
    if (n == 2) {
      _Two(low, high, result);
      return;
    }

    if (n < 4)
      throw new InvalidOperationException($"A PVW2 synthesis line of {n} samples cannot occur.");

    _Edges(low, high, result);
    for (var k = 2; k < n - 2; ++k)
      if (k < 2 + vectorCount)
        _MiddleSingle(low, high, result, k);
      else
        _MiddleExtended(low, high, result, k);
  }

  private static void _Two(float[] lowSamples, float[] highSamples, float[] result) {
    X l0 = lowSamples[0], l1 = lowSamples[1], h0 = highSamples[0], h1 = highSamples[1];
    var highPair = _high2 + _high4;

    var even = _low0 * l0 + _two * (_low2 * l1);
    X odd = ((l0 + l1) * _low1 + _two * l1 * _low3).ToSingle();
    result[0] = (even + _two * (_high3 * h1 + _high1 * h0)).ToSingle();
    result[1] = (highPair * (h0 + h1) + _high0 * h0 + odd).ToSingle();

    even = (l0 + l1) * _low2 + _low0 * l1;
    odd = (_two * l0 * _low3 + _two * l1 * _low1).ToSingle();
    var twiceH0 = _two * h0;
    result[2] = (even + ((h0 + h1) * _high1 + twiceH0 * _high3)).ToSingle();
    result[3] = (highPair * twiceH0 + _high0 * h1 + odd).ToSingle();
  }

  private static void _Edges(float[] lowSamples, float[] highSamples, float[] result) {
    var n = lowSamples.Length;
    X L(int i) => lowSamples[i];
    X H(int i) => highSamples[i];

    // k = 0, mirrored about the first sample.
    var even = _low0 * L(0) + _two * (_low2 * L(1));
    X odd = ((L(2) + L(1)) * _low3 + (L(0) + L(1)) * _low1).ToSingle();
    result[0] = (even + _two * (_high3 * H(1) + _high1 * H(0))).ToSingle();
    result[1] = (((H(0) + H(1)) * _high2 + (H(2) + H(1)) * _high4) + _high0 * H(0) + odd).ToSingle();

    // k = 1.
    even = (L(0) + L(2)) * _low2 + _low0 * L(1);
    odd = ((L(0) + L(3)) * _low3 + (L(1) + L(2)) * _low1).ToSingle();
    result[2] = (even + ((H(0) + H(1)) * _high1 + (H(0) + H(2)) * _high3)).ToSingle();
    result[3] = (((H(0) + H(3)) * _high4 + _high0 * H(1)) + (H(0) + H(2)) * _high2 + odd).ToSingle();

    // k = n - 2.
    X outer = (L(n - 3) + L(n - 1)).ToSingle();
    even = _low0 * L(n - 2) + outer * _low2;
    odd = ((L(n - 2) + L(n - 1)) * _low1 + outer * _low3).ToSingle();
    result[2 * n - 4] = (even + ((H(n - 3) + H(n - 2)) * _high1 + (H(n - 4) + H(n - 1)) * _high3)).ToSingle();
    result[2 * n - 3] = (((H(n - 3) + H(n - 1)) * _high2 + (H(n - 4) + H(n - 2)) * _high4) + _high0 * H(n - 2) + odd).ToSingle();

    // k = n - 1, mirrored about the last sample.
    even = (L(n - 1) + L(n - 2)) * _low2 + _low0 * L(n - 1);
    odd = (_two * L(n - 1) * _low1 + _two * L(n - 2) * _low3).ToSingle();
    result[2 * n - 2] = (even + ((H(n - 2) + H(n - 1)) * _high1 + (H(n - 2) + H(n - 3)) * _high3)).ToSingle();
    result[2 * n - 1] = ((_two * H(n - 2)) * _high2 + (_two * H(n - 3)) * _high4 + _high0 * H(n - 1) + odd).ToSingle();
  }

  private static void _MiddleExtended(float[] lowSamples, float[] highSamples, float[] result, int k) {
    X L(int i) => lowSamples[k + i];
    X H(int i) => highSamples[k + i];
    result[2 * k] = (_low0 * L(0) + _low2 * (L(-1) + L(1)) + _high1 * (H(-1) + H(0)) + _high3 * (H(-2) + H(1))).ToSingle();
    result[2 * k + 1] = (_low1 * (L(0) + L(1)) + _low3 * (L(-1) + L(2)) + _high0 * H(0) + _high2 * (H(-1) + H(1))
      + _high4 * (H(-2) + H(2))).ToSingle();
  }

  private static void _MiddleSingle(float[] low, float[] high, float[] result, int k) {
    // Every operation here is a single-precision operation, each result stored before the next.
    float a = (low[k - 1] + low[k + 1]) * _LOW_2;
    float b = low[k] * _LOW_0;
    float c = (high[k - 2] + high[k + 1]) * _HIGH_3;
    float d = (high[k - 1] + high[k]) * _HIGH_1;
    float ab = a + b;
    float abc = ab + c;
    result[2 * k] = abc + d;

    float e = (low[k - 1] + low[k + 2]) * _LOW_3;
    float f = (low[k] + low[k + 1]) * _LOW_1;
    float g = high[k] * _HIGH_0;
    float p = (high[k - 2] + high[k + 2]) * _HIGH_4;
    float q = (high[k - 1] + high[k + 1]) * _HIGH_2;
    float ef = e + f;
    float efg = ef + g;
    float pq = p + q;
    result[2 * k + 1] = efg + pq;
  }
}
