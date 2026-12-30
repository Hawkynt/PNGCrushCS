using System;
using System.Numerics;

namespace FileFormat.Lottie;

/// <summary>Lays one colour over another. All colours are premultiplied, with the opacity last.</summary>
internal static class LottieBlending {

  public const int Normal = 0, Add = 16;

  /// <summary>Whether a way of blending is known.</summary>
  public static bool IsKnown(int mode) => mode is >= Normal and <= Add;

  /// <param name="below">The colour below.</param>
  /// <param name="above">The colour laid over it.</param>
  /// <param name="mode">The number the file gives the way of blending.</param>
  public static Vector4 Over(Vector4 below, Vector4 above, int mode) {
    if (mode is <= Normal or > Add)
      return above + below * (1 - above.W);
    if (mode == Add)
      return Vector4.Min(above + below, Vector4.One);
    if (above.W <= 0 || below.W <= 0)
      return above + below;

    var (b, s) = (_Colour(below), _Colour(above));
    var mixed = mode switch {
      12 => _WithLuminance(_WithSaturation(s, _Saturation(b)), _Luminance(b)),
      13 => _WithLuminance(_WithSaturation(b, _Saturation(s)), _Luminance(b)),
      14 => _WithLuminance(s, _Luminance(b)),
      15 => _WithLuminance(b, _Luminance(s)),
      _ => new Vector3(_Mix(b.X, s.X, mode), _Mix(b.Y, s.Y, mode), _Mix(b.Z, s.Z, mode))
    };
    return above * (1 - below.W) + below * (1 - above.W) + new Vector4(mixed, 1) * (above.W * below.W);
  }

  private static Vector3 _Colour(Vector4 value) => Vector3.Clamp(new Vector3(value.X, value.Y, value.Z) / value.W, Vector3.Zero, Vector3.One);

  private static float _Mix(float b, float s, int mode) => mode switch {
    1 => b * s,
    2 => b + s - b * s,
    3 => _HardLight(s, b),
    4 => Math.Min(b, s),
    5 => Math.Max(b, s),
    6 => b <= 0 ? 0 : s >= 1 ? 1 : Math.Min(1, b / (1 - s)),
    7 => b >= 1 ? 1 : s <= 0 ? 0 : 1 - Math.Min(1, (1 - b) / s),
    8 => _HardLight(b, s),
    9 => s <= 0.5f ? b - (1 - 2 * s) * b * (1 - b) : b + (2 * s - 1) * ((b <= 0.25f ? ((16 * b - 12) * b + 4) * b : MathF.Sqrt(b)) - b),
    10 => Math.Abs(b - s),
    _ => b + s - 2 * b * s
  };

  private static float _HardLight(float b, float s) => s <= 0.5f ? 2 * b * s : 1 - 2 * (1 - b) * (1 - s);

  private static float _Luminance(Vector3 c) => 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;

  private static float _Saturation(Vector3 c) => Math.Max(c.X, Math.Max(c.Y, c.Z)) - Math.Min(c.X, Math.Min(c.Y, c.Z));

  private static Vector3 _WithSaturation(Vector3 c, float saturation) {
    var (low, high) = (Math.Min(c.X, Math.Min(c.Y, c.Z)), Math.Max(c.X, Math.Max(c.Y, c.Z)));
    return high > low ? (c - new Vector3(low)) * (saturation / (high - low)) : Vector3.Zero;
  }

  private static Vector3 _WithLuminance(Vector3 c, float luminance) {
    c += new Vector3(luminance - _Luminance(c));
    var middle = new Vector3(_Luminance(c));
    var (low, high) = (Math.Min(c.X, Math.Min(c.Y, c.Z)), Math.Max(c.X, Math.Max(c.Y, c.Z)));
    if (low < 0)
      c = middle + (c - middle) * (middle.X / (middle.X - low));
    if (high > 1)
      c = middle + (c - middle) * ((1 - middle.X) / (high - middle.X));
    return c;
  }
}
