using System;

namespace FileFormat.Lottie;

/// <summary>A place or a direction in the plane.</summary>
internal readonly record struct LottiePoint(double X, double Y) {

  public static LottiePoint operator +(LottiePoint a, LottiePoint b) => new(a.X + b.X, a.Y + b.Y);
  public static LottiePoint operator -(LottiePoint a, LottiePoint b) => new(a.X - b.X, a.Y - b.Y);
  public static LottiePoint operator *(LottiePoint a, double by) => new(a.X * by, a.Y * by);

  public double Length => Math.Sqrt(this.X * this.X + this.Y * this.Y);

  public static double Distance(LottiePoint a, LottiePoint b) => (b - a).Length;

  public static LottiePoint Lerp(LottiePoint a, LottiePoint b, double share) => new(a.X + (b.X - a.X) * share, a.Y + (b.Y - a.Y) * share);

  /// <summary>Whether two places are one but for the last digits.</summary>
  public static bool AreClose(LottiePoint a, LottiePoint b) => Same(a.X, b.X) && Same(a.Y, b.Y);

  private static bool Same(double a, double b) => Math.Abs(a - b) <= 1e-5 * Math.Max(1e-3, Math.Min(Math.Abs(a), Math.Abs(b)));
}
