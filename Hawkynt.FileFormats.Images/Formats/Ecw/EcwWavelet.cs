using System;

namespace FileFormat.Ecw;

/// <summary>Takes a plane apart into the subbands of <see cref="EcwSynthesis"/>.</summary>
/// <remarks>
/// Along one axis, low values <c>L</c> and high values <c>H</c> give the samples
/// <c>x[2k] = L[k] - (H[k-1] + H[k]) / 2</c> and <c>x[2k+1] = (L[k] + L[k+1]) / 2 + H[k]</c>, with the first and last
/// value repeated beyond the ends. Putting the first into the second leaves three neighbouring <c>H</c> in every
/// equation, so the inverse is exact and takes one pass in each direction.
/// </remarks>
internal static class EcwWavelet {

  /// <summary>The equations for <c>H</c> along an axis, with the elimination done once for all lines.</summary>
  private readonly struct Axis {
    public readonly int Lows;
    public readonly int Highs;
    public readonly float[] Before;
    public readonly float[] After;
    public readonly float[] Scale;

    public Axis(int length) {
      this.Lows = (length + 1) / 2;
      this.Highs = length / 2;
      this.Before = new float[this.Highs];
      this.After = new float[this.Highs];
      this.Scale = new float[this.Highs];
      Span<float> factors = stackalloc float[3];
      for (var k = 0; k < this.Highs; ++k) {
        factors.Clear();
        factors[1] = 1;
        foreach (var low in (ReadOnlySpan<int>)[k, Math.Min(k + 1, this.Lows - 1)]) {
          factors[Math.Max(low - 1, 0) - k + 1] += 0.25f;
          factors[low - k + 1] += 0.25f;
        }

        // Behind an odd length there is one H more than there are samples for; it is zero.
        this.Before[k] = factors[0];
        this.Scale[k] = 1 / (factors[1] - (k > 0 ? factors[0] * this.After[k - 1] : 0));
        this.After[k] = k + 1 < this.Highs ? factors[2] * this.Scale[k] : 0;
      }
    }
  }

  /// <summary>Returns the base and the three planes of details, in the order of the file.</summary>
  public static float[][] Split(float[] plane, int width, int height) {
    var across = new Axis(width);
    var down = new Axis(height);
    var low = new float[across.Lows * height];
    var high = new float[across.Lows * height];
    for (var y = 0; y < height; ++y)
      _SplitRow(plane.AsSpan(y * width, width), low.AsSpan(y * across.Lows, across.Lows), high.AsSpan(y * across.Lows, across.Lows), across);

    var (lowLow, lowHigh) = _SplitColumns(low, across.Lows, down);
    var (highLow, highHigh) = _SplitColumns(high, across.Lows, down);
    return [lowLow, lowHigh, highLow, highHigh];
  }

  private static void _SplitRow(ReadOnlySpan<float> samples, Span<float> low, Span<float> high, in Axis axis) {
    for (var k = 0; k < axis.Highs; ++k) {
      var even = samples[2 * k] + samples[2 * Math.Min(k + 1, axis.Lows - 1)];
      var known = samples[2 * k + 1] - even * 0.5f;
      high[k] = (known - (k > 0 ? axis.Before[k] * high[k - 1] : 0)) * axis.Scale[k];
    }

    for (var k = axis.Highs - 2; k >= 0; --k)
      high[k] -= axis.After[k] * high[k + 1];

    for (var k = 0; k < axis.Lows; ++k)
      low[k] = samples[2 * k] + (high[Math.Max(k - 1, 0)] + high[k]) * 0.5f;
  }

  private static (float[] Low, float[] High) _SplitColumns(float[] plane, int width, in Axis axis) {
    var low = new float[width * axis.Lows];
    var high = new float[width * axis.Lows];
    for (var k = 0; k < axis.Highs; ++k) {
      var even = plane.AsSpan(2 * k * width, width);
      var next = plane.AsSpan(2 * Math.Min(k + 1, axis.Lows - 1) * width, width);
      var odd = plane.AsSpan((2 * k + 1) * width, width);
      var above = high.AsSpan(Math.Max(k - 1, 0) * width, width);
      var target = high.AsSpan(k * width, width);
      var before = k > 0 ? axis.Before[k] : 0;
      var scale = axis.Scale[k];
      for (var x = 0; x < target.Length; ++x)
        target[x] = (odd[x] - (even[x] + next[x]) * 0.5f - before * above[x]) * scale;
    }

    for (var k = axis.Highs - 2; k >= 0; --k) {
      var below = high.AsSpan((k + 1) * width, width);
      var target = high.AsSpan(k * width, width);
      var after = axis.After[k];
      for (var x = 0; x < target.Length; ++x)
        target[x] -= after * below[x];
    }

    for (var k = 0; k < axis.Lows; ++k) {
      var even = plane.AsSpan(2 * k * width, width);
      var above = high.AsSpan(Math.Max(k - 1, 0) * width, width);
      var beside = high.AsSpan(k * width, width);
      var target = low.AsSpan(k * width, width);
      for (var x = 0; x < target.Length; ++x)
        target[x] = even[x] + (above[x] + beside[x]) * 0.5f;
    }

    return (low, high);
  }
}
