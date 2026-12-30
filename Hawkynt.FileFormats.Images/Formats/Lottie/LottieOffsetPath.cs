using System;
using System.Collections.Generic;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>Widens or narrows the figures.</summary>
internal sealed class LottieOffsetPath(JsonElement element, LottieContext context) : LottieModifier {

  private readonly LottieProperty _amount = LottieProperty.Read(element.Member("a"), context, 0);
  private readonly LottieProperty _miterLimit = LottieProperty.Read(element.Member("ml"), context, 4);
  private readonly LottieJoin _join = (LottieJoin)element.Member("lj").Integer(1);

  public override void Apply(List<List<LottiePath>> shapes, double time) {
    if (this._amount.Scalar(time) is not 0 and var amount)
      Each(shapes, path => this._Widen(path, amount, this._miterLimit.Scalar(time)));
  }

  private LottiePath _Widen(LottiePath path, double amount, double miterLimit) {
    // An open figure is gone round on both sides.
    var sides = new List<List<LottieCurve>>();
    for (var i = 0; i < path.Count; ++i)
      sides.Add(_Beside(path[i].WithHandles, amount));
    if (!path.IsClosed)
      for (var i = path.Count - 1; i >= 0; --i)
        sides.Add(_Beside(path[i].WithHandles.Reversed, amount));

    var result = new List<LottieVertex>();
    if (sides.Count == 0)
      return new(path.IsClosed, result);

    for (var i = 1; i < sides.Count; ++i)
      _CutCrossing(sides, i - 1, i);
    if (sides.Count > 1)
      _CutCrossing(sides, sides.Count - 1, 0);

    LottiePoint? end = null;
    for (var i = 0; i < sides.Count; ++i) {
      if (i > 0)
        end = this._Join(result, sides[i - 1][^1], sides[i][0], miterLimit);

      foreach (var curve in sides[i]) {
        if (end is { } last && LottiePoint.AreClose(curve.From, last))
          result[^1] = result[^1] with { Out = curve.First };
        else
          result.Add(new(curve.From, curve.From, curve.First));
        result.Add(new(curve.To, curve.Second, curve.To));
        end = curve.To;
      }
    }

    this._Join(result, sides[^1][^1], sides[0][0], miterLimit);
    return new(path.IsClosed, result);
  }

  /// <summary>The corner between two sides.</summary>
  /// <returns>Where the figure has got to.</returns>
  private LottiePoint _Join(List<LottieVertex> result, LottieCurve before, LottieCurve after, double miterLimit) {
    var (from, to) = (before.To, after.From);
    if (this._join == LottieJoin.Bevel || LottiePoint.AreClose(from, to))
      return from;

    if (this._join == LottieJoin.Round) {
      var (leaving, arriving) = (_Angle(before.Slope(1)), _Angle(after.Slope(0)));
      var middle = _Crossing(from, _Polar(from, leaving + Math.PI / 2, 100), to, _Polar(to, leaving + Math.PI / 2, 100));
      var radius = middle is { } centre ? LottiePoint.Distance(centre, from) : LottiePoint.Distance(from, to) / 2;
      result[^1] = result[^1] with { Out = _Polar(from, leaving, 2 * radius * LottiePath.Roundness) };
      result.Add(new(to, _Polar(to, arriving + Math.PI, 2 * radius * LottiePath.Roundness), to));
      return to;
    }

    var previous = LottiePoint.AreClose(from, before.Second) ? before.From : before.Second;
    var next = LottiePoint.AreClose(to, after.First) ? after.To : after.First;
    if (_Crossing(previous, from, to, next) is not { } tip || LottiePoint.Distance(tip, from) >= miterLimit)
      return from;

    result.Add(new(tip));
    return tip;
  }

  private static void _CutCrossing(List<List<LottieCurve>> sides, int before, int after) {
    var (a, b) = (sides[before], sides[after]);
    if (a[^1].Meeting(b[0]) is { } meeting)
      (a[^1], b[0]) = (a[^1].Split(meeting.Here).Before, b[0].Split(meeting.There).After);
    if (a.Count < 2 || b.Count < 2 || a[0].Meeting(b[^1]) is not { } far)
      return;

    sides[before] = [a[0].Split(far.Here).Before];
    sides[after] = [b[^1].Split(far.There).After];
  }

  /// <summary>The curve at a distance beside another, cut where that changes the side it bends to.</summary>
  private static List<LottieCurve> _Beside(LottieCurve curve, double amount) {
    var result = new List<LottieCurve>(3);
    var done = 0.0;
    foreach (var t in curve.Inflections()) {
      var (before, after) = curve.Split((t - done) / (1 - done));
      result.Add(Shift(before.WithHandles));
      (curve, done) = (after, t);
    }

    result.Add(Shift(curve.WithHandles));
    return result;

    LottieCurve Shift(LottieCurve part) {
      var (from, first) = Move(part.From, part.First);
      var (second, third) = Move(part.First, part.Second);
      var (fourth, to) = Move(part.Second, part.To);
      return new(from, _Crossing(from, first, second, third) ?? first, _Crossing(fourth, to, second, third) ?? fourth, to);
    }

    (LottiePoint, LottiePoint) Move(LottiePoint from, LottiePoint to) {
      var along = to - from;
      var length = along.Length;
      var across = length > 0 ? new LottiePoint(along.Y, -along.X) * (amount / length) : new(amount, 0);
      return (from + across, to + across);
    }
  }

  private static double _Angle(LottiePoint direction) => Math.Atan2(direction.Y, direction.X);

  private static LottiePoint _Polar(LottiePoint from, double angle, double length) {
    var (sin, cos) = Math.SinCos(angle);
    return new(from.X + cos * length, from.Y + sin * length);
  }

  /// <summary>Where two lines cross, or null where they run beside each other.</summary>
  private static LottiePoint? _Crossing(LottiePoint a, LottiePoint b, LottiePoint c, LottiePoint d) {
    var (u, v) = (b - a, d - c);
    var determinant = u.X * v.Y - u.Y * v.X;
    return Math.Abs(determinant) <= 1e-5 ? null : a + u * (((c.X - a.X) * v.Y - (c.Y - a.Y) * v.X) / determinant);
  }
}
