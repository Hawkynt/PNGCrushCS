using System;

namespace FileFormat.Lottie;

/// <summary>A curve through the plane or through space that is travelled at a steady pace.</summary>
internal sealed class LottieMotion {

  private const int _Steps = 150;

  private readonly double[][] _places;
  private readonly double[] _lengths;

  public LottieMotion(double[] from, double[] to, double[] leaving, double[] arriving) {
    var size = Math.Min(from.Length, to.Length);
    this._places = new double[_Steps][];
    this._lengths = new double[_Steps];
    for (var i = 0; i < _Steps; ++i) {
      var t = i / (_Steps - 1.0);
      var place = this._places[i] = new double[size];
      var square = 0.0;
      for (var k = 0; k < size; ++k) {
        var (a, d) = (from[k], to[k]);
        var (b, c) = (a + Of(leaving, k), d + Of(arriving, k));
        place[k] = (1 - t) * (1 - t) * (1 - t) * a + 3 * (1 - t) * (1 - t) * t * b + 3 * (1 - t) * t * t * c + t * t * t * d;
        if (i > 0)
          square += (place[k] - this._places[i - 1][k]) * (place[k] - this._places[i - 1][k]);
      }

      this._lengths[i] = (i > 0 ? this._lengths[i - 1] : 0) + Math.Sqrt(square);
    }

    return;

    static double Of(double[] values, int index) => index < values.Length ? values[index] : 0;
  }

  public double[] At(double share) {
    var length = this._lengths[^1] * Math.Clamp(share, 0, 1);
    var next = Array.BinarySearch(this._lengths, length);
    if (next < 0)
      next = ~next;
    if (next == 0)
      return this._places[0];
    if (next >= _Steps)
      return this._places[^1];

    var step = this._lengths[next] - this._lengths[next - 1];
    var part = step > 0 ? (length - this._lengths[next - 1]) / step : 0;
    var result = new double[this._places[next].Length];
    for (var i = 0; i < result.Length; ++i)
      result[i] = this._places[next - 1][i] + (this._places[next][i] - this._places[next - 1][i]) * part;
    return result;
  }
}
