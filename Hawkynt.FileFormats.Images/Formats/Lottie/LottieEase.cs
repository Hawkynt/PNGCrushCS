using System;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>How a value gets from one keyframe to the next: a cubic curve from (0, 0) to (1, 1).</summary>
internal readonly record struct LottieEase(double OutX, double OutY, double InX, double InY) {

  public static LottieEase Linear => new(0, 0, 1, 1);

  /// <summary>Reads the curves of a keyframe, one for all components or one for each.</summary>
  public static LottieEase[] Read(JsonElement keyframe) {
    var (leaving, arriving) = (keyframe.Member("o"), keyframe.Member("i"));
    var (outX, outY) = (leaving.Member("x").Numbers(), leaving.Member("y").Numbers());
    var (inX, inY) = (arriving.Member("x").Numbers(), arriving.Member("y").Numbers());
    if (outX == null || outY == null || inX == null || inY == null)
      return [Linear];

    var result = new LottieEase[Math.Min(4, Math.Max(Math.Max(outX.Length, outY.Length), Math.Max(inX.Length, inY.Length)))];
    for (var i = 0; i < result.Length; ++i)
      result[i] = new(Math.Clamp(Of(outX, i), 0, 1), Of(outY, i), Math.Clamp(Of(inX, i), 0, 1), Of(inY, i));
    return result;

    static double Of(double[] values, int index) => index < values.Length ? values[index] : values[0];
  }

  /// <summary>How far the value has come after a share of the time.</summary>
  public double At(double time) {
    if (this.OutX == this.OutY && this.InX == this.InY || time <= 0 || time >= 1)
      return Math.Clamp(time, 0, 1);

    var (low, high, t) = (0.0, 1.0, time);
    for (var i = 0; i < 60; ++i) {
      var miss = _Curve(this.OutX, this.InX, t) - time;
      if (Math.Abs(miss) < 1e-9)
        break;

      if (miss > 0)
        high = t;
      else
        low = t;

      var slope = 3 * (1 - t) * (1 - t) * this.OutX + 6 * (1 - t) * t * (this.InX - this.OutX) + 3 * t * t * (1 - this.InX);
      var next = slope > 1e-9 ? t - miss / slope : -1;
      t = next > low && next < high ? next : (low + high) / 2;
    }

    return _Curve(this.OutY, this.InY, t);
  }

  private static double _Curve(double first, double second, double t) => 3 * (1 - t) * (1 - t) * t * first + 3 * (1 - t) * t * t * second + t * t * t;
}
