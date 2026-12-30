using System.Numerics;

namespace FileFormat.Sai;

/// <summary>Mixes a pixel of a layer with the one below it. Red, green, blue and opacity go from 0 to 1, colours are premultiplied.</summary>
/// <remarks>The application mixes on a white canvas. Where the ground is clear the result is the one that, laid over white, gives the same.</remarks>
internal static class SaiBlending {

  public static bool IsKnown(SaiBlendMode mode) => mode is not (SaiBlendMode.BinaryColor or SaiBlendMode.Unknown);

  public static Vector4 Mix(SaiBlendMode mode, Vector4 below, Vector4 paint) {
    if (paint.W <= 0)
      return below;

    var opacity = paint.W + below.W * (1 - paint.W);
    if (mode is SaiBlendMode.Normal or SaiBlendMode.PassThrough)
      return paint + below * (1 - paint.W);

    var white = new Vector4(1 - below.W);
    return Vector4.Clamp(_OnOpaque(mode, below + white, paint) - new Vector4(1 - opacity), Vector4.Zero, new(opacity)) with { W = opacity };
  }

  /// <summary>Mixes a clipped layer with the one it belongs to, which keeps its opacity.</summary>
  public static Vector4 MixClipped(SaiBlendMode mode, Vector4 below, Vector4 paint)
    => below.W <= 0 || paint.W <= 0 ? below : (_OnOpaque(mode, below / below.W, paint) * below.W) with { W = below.W };

  private static Vector4 _OnOpaque(SaiBlendMode mode, Vector4 below, Vector4 paint) => mode switch {
    SaiBlendMode.Multiply => paint * below + below * (1 - paint.W),
    SaiBlendMode.Screen => paint + below - paint * below,
    SaiBlendMode.Overlay => _Overlay(below, paint) + below * (1 - paint.W),
    SaiBlendMode.Luminosity => Vector4.Min(Vector4.One, below + paint),
    SaiBlendMode.Shade => Vector4.Max(Vector4.Zero, below + paint - new Vector4(paint.W)),
    SaiBlendMode.LumiAndShade => Vector4.Clamp(below + 2 * paint - new Vector4(paint.W), Vector4.Zero, Vector4.One),
    _ => paint + below * (1 - paint.W)
  };

  private static Vector4 _Overlay(Vector4 below, Vector4 paint) {
    var dark = 2 * paint * below;
    var bright = new Vector4(paint.W) - 2 * (Vector4.One - below) * (new Vector4(paint.W) - paint);
    return new(below.X < 0.5f ? dark.X : bright.X, below.Y < 0.5f ? dark.Y : bright.Y, below.Z < 0.5f ? dark.Z : bright.Z, 0);
  }
}
