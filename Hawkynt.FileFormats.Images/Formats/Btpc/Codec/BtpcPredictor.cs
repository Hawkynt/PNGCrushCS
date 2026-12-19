namespace FileFormat.Btpc.Codec;

/// <summary>
/// The shape-adaptive predictor shared by BTPC's encoder and decoder: the four neighbours P, Q, R,
/// S of a pel (clockwise from top left) are ranked, the ordering picks one of fifteen estimators,
/// and after the pel is known the first component may switch to a better one for the others.
/// </summary>
/// <remarks>Converted from BTPC 5's macro.cpp and order.h (J. A. Robinson, IJG-style licence).</remarks>
internal static class BtpcPredictor {

  /// <summary>Predictor for each of the 81 sign patterns of Q-P, R-Q, S-R, P-S (order.h; copied exactly).</summary>
  private static readonly byte[] _Order = [
    0, 0, 7, 0, 0, 1, 10, 1, 1,
    0, 0, 12, 0, 0, 12, 2, 3, 8,
    9, 11, 6, 2, 14, 12, 2, 2, 8,
    0, 0, 2, 0, 0, 4, 11, 11, 1,
    0, 0, 13, 0, 5, 0, 13, 0, 0,
    1, 11, 11, 4, 0, 0, 2, 0, 0,
    8, 2, 2, 12, 12, 2, 6, 11, 9,
    8, 3, 2, 12, 0, 0, 12, 0, 0,
    1, 1, 10, 1, 0, 0, 7, 0, 0,
  ];

  /// <summary>The ridge threshold of a quantizer spacing: a log-like curve without the maths library.</summary>
  public static int RidgeThreshold(int spacing) {
    var value = 2 * spacing + 5;
    if (value > 16)
      value = 16 + (value - 16) / 2;

    if (value > 32)
      value = 32 + (value - 32) / 8;

    if (value < 8)
      value = 1;

    return value;
  }

  /// <summary>The neighbourhood of one pel; shape estimates are only meaningful where their OK flag holds.</summary>
  public struct Context {
    public int P, Q, R, S;
    public bool HOk, VOk, HTest, VTest;
    public int HEstimate, VEstimate;
    public int RidgeThreshold;
  }

  /// <summary>The first component picks the predictor from the neighbours' ordering.</summary>
  public static int Choose(in Context c) {
    int order = 0, biggest, smallest, temp;
    if ((temp = c.Q - c.P) > 0) {
      order = 2 * 27;
      biggest = c.Q;
      smallest = c.P;
    } else {
      if (temp == 0)
        order = 27;

      biggest = c.P;
      smallest = c.Q;
    }

    if ((temp = c.R - c.Q) > 0)
      order += 2 * 9;
    else if (temp == 0)
      order += 9;

    if ((temp = c.S - c.R) > 0)
      order += 2 * 3;
    else if (temp == 0)
      order += 3;

    if ((temp = c.P - c.S) > 0)
      order += 2;
    else if (temp == 0)
      order += 1;

    int predictor = _Order[order];
    if (c.R > biggest)
      biggest = c.R;
    else if (c.R < smallest)
      smallest = c.R;

    if (c.S > biggest)
      biggest = c.S;
    else if (c.S < smallest)
      smallest = c.S;

    // Flat areas and graphic lines keep their shape predictors.
    if (biggest - smallest < c.RidgeThreshold && (predictor < 3 || predictor > 5))
      predictor = 0;

    return predictor;
  }

  /// <summary>The estimate of a predictor other than the ridge (6), which the caller resolves first.</summary>
  public static int Estimate(int predictor, in Context c) => predictor switch {
    0 => (c.P + c.Q + c.R + c.S + 2) >> 2,
    1 => (c.Q + c.S) >> 1,
    2 => (c.P + c.R) >> 1,
    3 => c.VOk ? c.VEstimate : (c.P + c.Q) >> 1,
    4 => c.HOk ? c.HEstimate : (c.P + c.S) >> 1,
    5 => c.VTest ? c.VEstimate : c.HTest ? c.HEstimate : c.P,
    7 => (c.Q + c.R) >> 1,
    8 => (c.S + c.R) >> 1,
    9 => (c.P + c.S) >> 1,
    10 => (c.Q + c.P) >> 1,
    11 => c.P,
    12 => c.R,
    13 => c.Q,
    _ => c.S,
  };

  /// <summary>After the first component's pel is known, switches to whichever simple estimator would have hit it closest.</summary>
  public static int Refine(int predictor, int value, int estimate, in Context c) {
    var error = System.Math.Abs(value - estimate);
    if (error == 0)
      return predictor;

    int temp;
    if ((temp = System.Math.Abs(c.P - value)) < error) {
      error = temp;
      predictor = 11;
    }

    if ((temp = System.Math.Abs(c.R - value)) < error) {
      error = temp;
      predictor = 12;
    }

    if ((temp = System.Math.Abs(c.Q - value)) < error) {
      error = temp;
      predictor = 13;
    }

    if ((temp = System.Math.Abs(c.S - value)) < error) {
      error = temp;
      predictor = 14;
    }

    if (c.VOk && (temp = System.Math.Abs(c.VEstimate - value)) < error) {
      error = temp;
      predictor = 3;
    }

    if (c.HOk && System.Math.Abs(c.HEstimate - value) < error)
      predictor = 4;

    return predictor;
  }
}
