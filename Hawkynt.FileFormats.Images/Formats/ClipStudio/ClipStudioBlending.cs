using System;
using System.Numerics;

namespace FileFormat.ClipStudio;

/// <summary>What colour comes of two that lie over each other. All values go from 0 to 1 and are not multiplied with the opacity.</summary>
internal static class ClipStudioBlending {

  private static readonly Vector3 _Luminance = new(0.3f, 0.59f, 0.11f);

  /// <summary>These two darken the upper colour by its opacity first and do not mix the result with it again.</summary>
  public static bool IsGlow(ClipStudioBlendMode mode) => mode is ClipStudioBlendMode.GlowDodge or ClipStudioBlendMode.AddGlow;

  public static Vector3 Blend(ClipStudioBlendMode mode, Vector3 below, Vector3 above) => mode switch {
    ClipStudioBlendMode.Normal or ClipStudioBlendMode.PassThrough => above,
    ClipStudioBlendMode.Darken => Vector3.Min(below, above),
    ClipStudioBlendMode.Multiply => below * above,
    ClipStudioBlendMode.LinearBurn => Vector3.Max(below + above - Vector3.One, Vector3.Zero),
    ClipStudioBlendMode.Subtract => Vector3.Max(below - above, Vector3.Zero),
    ClipStudioBlendMode.Lighten => Vector3.Max(below, above),
    ClipStudioBlendMode.Screen => below + above - below * above,
    ClipStudioBlendMode.Add or ClipStudioBlendMode.AddGlow => Vector3.Min(below + above, Vector3.One),
    ClipStudioBlendMode.Difference => Vector3.Abs(below - above),
    ClipStudioBlendMode.Exclusion => below + above - 2 * below * above,
    ClipStudioBlendMode.LinearLight => Vector3.Clamp(below + 2 * above - Vector3.One, Vector3.Zero, Vector3.One),

    // Which one is taken is decided in steps of 1/255, and the upper colour wins a draw.
    ClipStudioBlendMode.DarkerColor => _Steps(above) <= _Steps(below) ? above : below,
    ClipStudioBlendMode.LighterColor => _Steps(above) >= _Steps(below) ? above : below,
    ClipStudioBlendMode.Hue => _WithLuminance(_WithSaturation(above, _Saturation(below)), Vector3.Dot(below, _Luminance)),
    ClipStudioBlendMode.Saturation => _WithLuminance(_WithSaturation(below, _Saturation(above)), Vector3.Dot(below, _Luminance)),
    ClipStudioBlendMode.Color => _WithLuminance(above, Vector3.Dot(below, _Luminance)),
    ClipStudioBlendMode.Brightness => _WithLuminance(below, Vector3.Dot(above, _Luminance)),
    _ => new(_Channel(mode, below.X, above.X), _Channel(mode, below.Y, above.Y), _Channel(mode, below.Z, above.Z))
  };

  private static float _Channel(ClipStudioBlendMode mode, float below, float above) => mode switch {
    ClipStudioBlendMode.ColorBurn => _Burn(below, above),
    ClipStudioBlendMode.ColorDodge or ClipStudioBlendMode.GlowDodge => _Dodge(below, above),
    ClipStudioBlendMode.Overlay => _HardLight(above, below),
    ClipStudioBlendMode.HardLight => _HardLight(below, above),
    ClipStudioBlendMode.SoftLight => _SoftLight(below, above),
    ClipStudioBlendMode.VividLight => above <= 0.5f ? _Burn(below, 2 * above) : _Dodge(below, 2 * above - 1),
    ClipStudioBlendMode.PinLight => above <= 0.5f ? Math.Min(below, 2 * above) : Math.Max(below, 2 * above - 1),
    ClipStudioBlendMode.HardMix => _HardMix(below, above),
    ClipStudioBlendMode.Divide => above > 0 ? Math.Min(below / above, 1) : below > 0 ? 1 : 0,
    _ => above
  };

  private static float _Burn(float below, float above) => below >= 1 ? 1 : above <= 0 ? 0 : 1 - Math.Min((1 - below) / above, 1);

  private static float _Dodge(float below, float above) => below <= 0 ? 0 : above >= 1 ? 1 : Math.Min(below / (1 - above), 1);

  private static float _HardLight(float below, float above) => above <= 0.5f ? 2 * below * above : below + (2 * above - 1) - below * (2 * above - 1);

  private static float _SoftLight(float below, float above) {
    if (above <= 0.5f)
      return below - (1 - 2 * above) * below * (1 - below);

    var curve = below <= 0.25f ? ((16 * below - 12) * below + 4) * below : MathF.Sqrt(below);
    return below + (2 * above - 1) * (curve - below);
  }

  /// <summary>All or nothing: whether both together exceed 255; at 255 the lower half of the upper values counts.</summary>
  private static float _HardMix(float below, float above) {
    var (b, a) = (_Round(below * 255), _Round(above * 255));
    return b + a > 255 || b + a == 255 && a < 128 ? 1 : 0;
  }

  private static float _Round(float value) => MathF.Round(value, MidpointRounding.AwayFromZero);

  private static float _Steps(Vector3 color) => _Round(Vector3.Dot(color, _Luminance) * 255);

  private static float _Highest(Vector3 color) => Math.Max(color.X, Math.Max(color.Y, color.Z));

  private static float _Lowest(Vector3 color) => Math.Min(color.X, Math.Min(color.Y, color.Z));

  private static float _Saturation(Vector3 color) => _Highest(color) - _Lowest(color);

  private static Vector3 _WithSaturation(Vector3 color, float saturation) {
    var (highest, lowest) = (_Highest(color), _Lowest(color));
    return highest <= lowest ? Vector3.Zero : (color - new Vector3(lowest)) * saturation / (highest - lowest);
  }

  private static Vector3 _WithLuminance(Vector3 color, float luminance) {
    color += new Vector3(luminance - Vector3.Dot(color, _Luminance));
    var (highest, lowest, own) = (_Highest(color), _Lowest(color), Vector3.Dot(color, _Luminance));
    var gray = new Vector3(own);
    if (lowest < 0)
      color = gray + (color - gray) * own / (own - lowest);
    if (highest > 1)
      color = gray + (color - gray) * (1 - own) / (highest - own);
    return color;
  }
}
