using System;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>Where something stands, how large it is, how it is turned and how opaque it is.</summary>
internal sealed class LottieTransform {

  private const double _Degree = Math.PI / 180;

  private readonly LottieProperty _anchor, _scale, _turn, _skew, _skewAxis, _opacity;
  private readonly LottieProperty? _place, _x, _y, _z;
  private readonly (LottieProperty X, LottieProperty Y, LottieProperty Z, LottieProperty Orientation)? _spatial;

  public LottieTransform(JsonElement element, LottieContext context) {
    this._anchor = Read("a", 0, 0, 0);
    this._scale = Read("s", 100, 100, 100);
    this._turn = Read("r", 0);
    this._skew = Read("sk", 0);
    this._skewAxis = Read("sa", 0);
    this._opacity = Read("o", 100);
    this.StartOpacity = Read("so", 100);
    this.EndOpacity = Read("eo", 100);
    if (element.Member("rx").Exists() || element.Member("ry").Exists() || element.Member("rz").Exists())
      this._spatial = (Read("rx", 0), Read("ry", 0), Read("rz", 0), Read("or", 0, 0, 0));

    var place = element.Member("p");
    if (place.Member("s").Flag())
      (this._x, this._y, this._z) = (LottieProperty.Read(place.Member("x"), context, 0), LottieProperty.Read(place.Member("y"), context, 0), LottieProperty.Read(place.Member("z"), context, 0));
    else
      this._place = Read("p", 0, 0, 0);

    return;

    LottieProperty Read(string name, params double[] otherwise) => LottieProperty.Read(element.Member(name), context, otherwise);
  }

  /// <summary>How opaque the first copy of a repeater is, in percent.</summary>
  public LottieProperty StartOpacity { get; }

  /// <summary>How opaque the last copy of a repeater is, in percent.</summary>
  public LottieProperty EndOpacity { get; }

  /// <summary>How opaque it is, from 0 to 1.</summary>
  public double Opacity(double time) => Math.Clamp(this._opacity.Scalar(time) / 100, 0, 1);

  /// <param name="time">The frame.</param>
  /// <param name="followsPath">Whether it turns into the direction it moves in.</param>
  public LottieMatrix At(double time, bool followsPath = false) {
    var (anchor, scale) = (this._anchor.At(time), this._scale.At(time));
    var result = LottieMatrix.Translation(-anchor[0], -anchor[1], anchor[2]).Then(LottieMatrix.Scaling(scale[0] / 100, scale[1] / 100, scale[2] / 100));
    if (this._skew.Scalar(time) is not 0 and var skew)
      result = result.Then(LottieMatrix.Skew(skew * _Degree, this._skewAxis.Scalar(time) * _Degree));

    if (this._spatial is { } spatial) {
      var orientation = _Orientation(spatial.Orientation, time);
      result = result
        .Then(LottieMatrix.RotationZ(spatial.Z.Scalar(time) * _Degree)).Then(LottieMatrix.RotationY(spatial.Y.Scalar(time) * _Degree)).Then(LottieMatrix.RotationX(spatial.X.Scalar(time) * _Degree))
        .Then(LottieMatrix.RotationZ(orientation[2] * _Degree)).Then(LottieMatrix.RotationY(orientation[1] * _Degree)).Then(LottieMatrix.RotationX(orientation[0] * _Degree));
    } else if (this._turn.Scalar(time) is not 0 and var turn)
      result = result.Then(LottieMatrix.RotationZ(turn * _Degree));

    if (followsPath)
      result = result.Then(LottieMatrix.RotationZ(this._Heading(time)));

    var (x, y, z) = this._Place(time);
    return result.Then(LottieMatrix.Translation(x, y, -z));
  }

  /// <summary>One step of a repeater taken a number of times, which need not be whole and may be below nought.</summary>
  public LottieMatrix Repeated(double time, double steps) {
    if (steps == 0)
      return LottieMatrix.Identity;

    var (anchor, scale) = (this._anchor.At(time), this._scale.At(time));
    var place = this._Place(time);
    return LottieMatrix.Translation(-anchor[0], -anchor[1])
      .Then(LottieMatrix.RotationZ(this._turn.Scalar(time) * _Degree * steps))
      .Then(LottieMatrix.Scaling(Power(scale[0] / 100), Power(scale[1] / 100)))
      .Then(LottieMatrix.Translation(anchor[0] + place.X * steps, anchor[1] + place.Y * steps));

    double Power(double factor) {
      var whole = Math.Floor(Math.Abs(steps));
      var result = Math.Pow(factor, whole) * (1 + (factor - 1) * (Math.Abs(steps) - whole));
      return Math.Clamp(steps > 0 ? result : result == 0 ? 0 : 1 / result, -1e6, 1e6);
    }
  }

  private (double X, double Y, double Z) _Place(double time) {
    if (this._place == null)
      return (this._x!.Scalar(time), this._y!.Scalar(time), this._z!.Scalar(time));

    var place = this._place.At(time);
    return (place[0], place[1], place[2]);
  }

  /// <summary>The direction of the movement, in radians.</summary>
  private double _Heading(double time) {
    var moving = this._place ?? this._x!;
    if (!moving.IsAnimated)
      return 0;

    // At the ends there is only one side to look to.
    var (first, last) = moving.Span;
    var (before, after) = time <= first ? (first, first + 0.01) : time >= last ? (last - 0.05, last) : (time - 0.01, time);
    var (from, to) = (this._Place(before), this._Place(after));
    return Math.Atan2(to.Y - from.Y, to.X - from.X);
  }

  /// <summary>The orientation in degrees, on the shortest way between two of them.</summary>
  private static double[] _Orientation(LottieProperty property, double time) {
    var (start, end, share) = property.Around(time);
    if (share <= 0)
      return start;

    var (a, b) = (Quaternion(start), Quaternion(end));
    var cosine = a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
    if (cosine < 0)
      (b, cosine) = ((-b.X, -b.Y, -b.Z, -b.W), -cosine);

    var (first, second) = (1 - share, share);
    if (1 - cosine > 1e-6) {
      var angle = Math.Acos(cosine);
      (first, second) = (Math.Sin((1 - share) * angle) / Math.Sin(angle), Math.Sin(share * angle) / Math.Sin(angle));
    }

    var (x, y, z, w) = (first * a.X + second * b.X, first * a.Y + second * b.Y, first * a.Z + second * b.Z, first * a.W + second * b.W);
    return [
      Math.Atan2(2 * y * w - 2 * x * z, 1 - 2 * y * y - 2 * z * z) / _Degree,
      Math.Asin(Math.Clamp(2 * x * y + 2 * z * w, -1, 1)) / _Degree,
      Math.Atan2(2 * x * w - 2 * y * z, 1 - 2 * x * x - 2 * z * z) / _Degree
    ];

    static (double X, double Y, double Z, double W) Quaternion(double[] degrees) {
      var ((s1, c1), (s2, c2), (s3, c3)) = (Math.SinCos(degrees[0] * _Degree / 2), Math.SinCos(degrees[1] * _Degree / 2), Math.SinCos(degrees[2] * _Degree / 2));
      return (s1 * s2 * c3 + c1 * c2 * s3, s1 * c2 * c3 + c1 * s2 * s3, c1 * s2 * c3 - s1 * c2 * s3, c1 * c2 * c3 - s1 * s2 * s3);
    }
  }
}
