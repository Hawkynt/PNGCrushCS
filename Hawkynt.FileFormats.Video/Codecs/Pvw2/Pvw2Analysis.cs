namespace FileFormat.Codecs.Pvw2;

/// <summary>
/// The forward 9/7 wavelet the encoder uses, in double precision with whole-point mirroring at both ends.
/// Any analysis that inverts under <see cref="Pvw2Synthesis"/> makes a valid stream; this one is the
/// biorthogonal partner of the b09 synthesis pair, so it reconstructs to within rounding.
/// </summary>
internal static class Pvw2Analysis {

  /// <summary>Analysis low-pass, centred on sample 2k.</summary>
  private static readonly double[] _low = [
    0.037827998, -0.023848999, -0.110624, 0.377402991, 0.852698982, 0.377402991, -0.110624, -0.023848999, 0.037827998,
  ];

  /// <summary>Analysis high-pass, centred on sample 2k + 1.</summary>
  private static readonly double[] _high = [
    0.064539, -0.040688999, -0.418092012, 0.788486004, -0.418092012, -0.040688999, 0.064539,
  ];

  /// <summary>
  /// Decomposes a padded <paramref name="width"/> x <paramref name="height"/> plane, row-major in
  /// <paramref name="buffer"/>, into the band layout <see cref="Pvw2Synthesis.Inverse"/> reads back.
  /// </summary>
  public static void Forward(double[] buffer, int width, int height, int levels) {
    for (var level = 0; level < levels; ++level) {
      var w = width >> level;
      var h = height >> level;
      var halfW = w / 2;
      var halfH = h / 2;
      var quarter = halfW * halfH;

      // Columns first: vertical low and high halves, each w wide and h/2 tall.
      var verticalLow = new double[halfH * w];
      var verticalHigh = new double[halfH * w];
      var line = new double[h];
      for (var x = 0; x < w; ++x) {
        for (var y = 0; y < h; ++y)
          line[y] = buffer[y * w + x];
        for (var k = 0; k < halfH; ++k) {
          verticalLow[k * w + x] = _LowAt(line, k);
          verticalHigh[k * w + x] = _HighAt(line, k);
        }
      }

      // Then rows: the vertical-low half gives bands 0 and 2, the vertical-high half bands 1 and 3.
      var output = new double[w * h];
      _Rows(verticalLow, w, halfH, output, 0, 2 * quarter);
      _Rows(verticalHigh, w, halfH, output, quarter, 3 * quarter);
      System.Array.Copy(output, buffer, w * h);
    }
  }

  private static void _Rows(double[] source, int w, int rows, double[] output, int lowBand, int highBand) {
    var halfW = w / 2;
    var line = new double[w];
    for (var y = 0; y < rows; ++y) {
      System.Array.Copy(source, y * w, line, 0, w);
      for (var k = 0; k < halfW; ++k) {
        output[lowBand + y * halfW + k] = _LowAt(line, k);
        output[highBand + y * halfW + k] = _HighAt(line, k);
      }
    }
  }

  private static double _LowAt(double[] line, int k) {
    var sum = 0d;
    for (var t = -4; t <= 4; ++t)
      sum += _low[t + 4] * line[_Mirror(2 * k + t, line.Length)];
    return sum;
  }

  private static double _HighAt(double[] line, int k) {
    var sum = 0d;
    for (var t = -3; t <= 3; ++t)
      sum += _high[t + 3] * line[_Mirror(2 * k + 1 + t, line.Length)];
    return sum;
  }

  /// <summary>Reflects an index about the first and last samples until it lies inside a line of <paramref name="length"/>.</summary>
  private static int _Mirror(int index, int length) {
    while (index < 0 || index >= length) {
      if (index < 0)
        index = -index;
      if (index >= length)
        index = 2 * (length - 1) - index;
    }

    return index;
  }
}
