using System;
using System.Collections.Generic;

namespace FileFormat.Lottie;

/// <summary>A cubic curve.</summary>
internal readonly record struct LottieCurve(LottiePoint From, LottiePoint First, LottiePoint Second, LottiePoint To) {

  private const int _Steps = 48;

  private bool _IsStraight => this.From == this.First && this.Second == this.To;

  public LottiePoint At(double t) {
    var u = 1 - t;
    return this.From * (u * u * u) + this.First * (3 * u * u * t) + this.Second * (3 * u * t * t) + this.To * (t * t * t);
  }

  /// <summary>The direction it runs in.</summary>
  public LottiePoint Slope(double t) {
    var u = 1 - t;
    return (this.First - this.From) * (3 * u * u) + (this.Second - this.First) * (6 * u * t) + (this.To - this.Second) * (3 * t * t);
  }

  /// <summary>The curve the other way round.</summary>
  public LottieCurve Reversed => new(this.To, this.Second, this.First, this.From);

  /// <summary>The curve with handles that lie on their ends pulled out, so that it has a direction there.</summary>
  public LottieCurve WithHandles => this with {
    First = LottiePoint.AreClose(this.From, this.First) ? LottiePoint.Lerp(this.From, this.To, 1 / 3.0) : this.First,
    Second = LottiePoint.AreClose(this.Second, this.To) ? LottiePoint.Lerp(this.From, this.To, 2 / 3.0) : this.Second
  };

  public (LottieCurve Before, LottieCurve After) Split(double t) {
    if (t <= 0)
      return (new(this.From, this.From, this.From, this.From), this);
    if (t >= 1)
      return (this, new(this.To, this.To, this.To, this.To));

    var (a, b, c) = (LottiePoint.Lerp(this.From, this.First, t), LottiePoint.Lerp(this.First, this.Second, t), LottiePoint.Lerp(this.Second, this.To, t));
    var (d, e) = (LottiePoint.Lerp(a, b, t), LottiePoint.Lerp(b, c, t));
    var middle = LottiePoint.Lerp(d, e, t);
    return (new(this.From, a, d, middle), new(middle, e, c, this.To));
  }

  /// <summary>How long it is up to each of a number of evenly spaced steps.</summary>
  public double[] Lengths() {
    if (this._IsStraight)
      return [0, LottiePoint.Distance(this.From, this.To)];

    var lengths = new double[_Steps + 1];
    var before = this.From;
    for (var i = 1; i <= _Steps; ++i) {
      var at = this.At((double)i / _Steps);
      lengths[i] = lengths[i - 1] + LottiePoint.Distance(before, at);
      before = at;
    }

    return lengths;
  }

  /// <summary>The part between two distances from its beginning.</summary>
  public LottieCurve Between(double[] lengths, double from, double to) {
    var (start, end) = (this._Share(lengths, from), this._Share(lengths, to));
    var rest = this.Split(start).After;
    return start >= 1 ? rest : rest.Split((end - start) / (1 - start)).Before;
  }

  private double _Share(double[] lengths, double distance) {
    if (distance <= 0 || lengths[^1] <= 0)
      return 0;
    if (distance >= lengths[^1])
      return 1;

    var next = Array.BinarySearch(lengths, distance);
    if (next < 0)
      next = ~next;
    if (next == 0)
      return 0;

    var step = lengths[next] - lengths[next - 1];
    var share = (next - 1 + (step > 0 ? (distance - lengths[next - 1]) / step : 0)) / (lengths.Length - 1);
    if (!this._IsStraight)
      return share;

    // With both handles on its ends a line is not travelled at a steady pace.
    var (low, high) = (0.0, 1.0);
    for (var i = 0; i < 40; ++i) {
      var middle = (low + high) / 2;
      if (middle * middle * (3 - 2 * middle) < share)
        low = middle;
      else
        high = middle;
    }

    return (low + high) / 2;
  }

  /// <summary>Where it changes the side it bends to.</summary>
  public List<double> Inflections() {
    var a = (this.First - this.Second) * 3 + this.To - this.From;
    var b = (this.From - this.First * 2 + this.Second) * 3;
    var c = (this.First - this.From) * 3;
    var denominator = a.Y * b.X - a.X * b.Y;
    var result = new List<double>(2);
    if (Math.Abs(denominator) <= 1e-5)
      return result;

    var cusp = -0.5 * (a.Y * c.X - a.X * c.Y) / denominator;
    var square = cusp * cusp - (b.Y * c.X - b.X * c.Y) / 3 / denominator;
    if (square <= 1e-10)
      return result;

    var root = Math.Sqrt(square);
    if (cusp - root is > 0 and < 1)
      result.Add(cusp - root);
    if (cusp + root is > 0 and < 1)
      result.Add(cusp + root);
    return result;
  }

  /// <summary>Where it first meets another curve, or null.</summary>
  public (double Here, double There)? Meeting(LottieCurve other) {
    var meetings = new List<(double Here, double There)>();
    _Meet(this, 0, 1, other, 0, 1, 0, meetings);
    foreach (var meeting in meetings)
      if (meeting.Here < 1 - 1e-5)
        return meeting;
    return null;
  }

  private static void _Meet(LottieCurve a, double a0, double a1, LottieCurve b, double b0, double b1, int depth, List<(double, double)> meetings) {
    var (left, top, right, bottom) = a._Box();
    var (otherLeft, otherTop, otherRight, otherBottom) = b._Box();
    if (left >= otherRight || otherLeft >= right || top >= otherBottom || otherTop >= bottom || meetings.Count > 64)
      return;

    if (depth >= 7) {
      meetings.Add(((a0 + a1) / 2, (b0 + b1) / 2));
      return;
    }

    var ((a2, a3), (b2, b3)) = (a.Split(0.5), b.Split(0.5));
    var (am, bm) = ((a0 + a1) / 2, (b0 + b1) / 2);
    _Meet(a2, a0, am, b2, b0, bm, depth + 1, meetings);
    _Meet(a2, a0, am, b3, bm, b1, depth + 1, meetings);
    _Meet(a3, am, a1, b2, b0, bm, depth + 1, meetings);
    _Meet(a3, am, a1, b3, bm, b1, depth + 1, meetings);
  }

  /// <summary>A box around the curve and its handles.</summary>
  private (double Left, double Top, double Right, double Bottom) _Box() => (
    Math.Min(Math.Min(this.From.X, this.First.X), Math.Min(this.Second.X, this.To.X)), Math.Min(Math.Min(this.From.Y, this.First.Y), Math.Min(this.Second.Y, this.To.Y)),
    Math.Max(Math.Max(this.From.X, this.First.X), Math.Max(this.Second.X, this.To.X)), Math.Max(Math.Max(this.From.Y, this.First.Y), Math.Max(this.Second.Y, this.To.Y))
  );
}
