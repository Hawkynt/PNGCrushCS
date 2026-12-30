using System;
using FileFormat.Core.Vector;

namespace FileFormat.Lottie;

/// <summary>A transform in space, for rows of numbers: what is done first stands left.</summary>
/// <remarks>Layers may be turned out of the plane. They are looked at from straight ahead, so depth only counts until the end.</remarks>
internal readonly record struct LottieMatrix(
  double M11, double M12, double M13,
  double M21, double M22, double M23,
  double M31, double M32, double M33,
  double X, double Y, double Z
) {

  public static LottieMatrix Identity { get; } = Scaling(1, 1, 1);

  public static LottieMatrix Translation(double x, double y, double z = 0) => new(1, 0, 0, 0, 1, 0, 0, 0, 1, x, y, z);

  public static LottieMatrix Scaling(double x, double y, double z = 1) => new(x, 0, 0, 0, y, 0, 0, 0, z, 0, 0, 0);

  public static LottieMatrix RotationX(double radians) {
    var (sin, cos) = Math.SinCos(radians);
    return new(1, 0, 0, 0, cos, -sin, 0, sin, cos, 0, 0, 0);
  }

  public static LottieMatrix RotationY(double radians) {
    var (sin, cos) = Math.SinCos(radians);
    return new(cos, 0, sin, 0, 1, 0, -sin, 0, cos, 0, 0, 0);
  }

  /// <summary>A turn in the plane, clockwise on the screen.</summary>
  public static LottieMatrix RotationZ(double radians) {
    var (sin, cos) = Math.SinCos(radians);
    return new(cos, sin, 0, -sin, cos, 0, 0, 0, 1, 0, 0, 0);
  }

  /// <summary>A slant by an angle along an axis.</summary>
  public static LottieMatrix Skew(double angle, double axis)
    => RotationZ(axis).Then(new(1, 0, 0, Math.Clamp(Math.Tan(-angle), -1e6, 1e6), 1, 0, 0, 0, 1, 0, 0, 0)).Then(RotationZ(-axis));

  public LottieMatrix Then(LottieMatrix o) => new(
    this.M11 * o.M11 + this.M12 * o.M21 + this.M13 * o.M31, this.M11 * o.M12 + this.M12 * o.M22 + this.M13 * o.M32, this.M11 * o.M13 + this.M12 * o.M23 + this.M13 * o.M33,
    this.M21 * o.M11 + this.M22 * o.M21 + this.M23 * o.M31, this.M21 * o.M12 + this.M22 * o.M22 + this.M23 * o.M32, this.M21 * o.M13 + this.M22 * o.M23 + this.M23 * o.M33,
    this.M31 * o.M11 + this.M32 * o.M21 + this.M33 * o.M31, this.M31 * o.M12 + this.M32 * o.M22 + this.M33 * o.M32, this.M31 * o.M13 + this.M32 * o.M23 + this.M33 * o.M33,
    this.X * o.M11 + this.Y * o.M21 + this.Z * o.M31 + o.X, this.X * o.M12 + this.Y * o.M22 + this.Z * o.M32 + o.Y, this.X * o.M13 + this.Y * o.M23 + this.Z * o.M33 + o.Z
  );

  /// <summary>What is left of it when looked at from straight ahead.</summary>
  public Matrix2D Plane => new(this.M11, this.M12, this.M21, this.M22, this.X, this.Y);
}
