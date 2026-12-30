using System;
using System.IO;
using System.Numerics;

namespace FileFormat.Procreate;

/// <summary>Mixes a pixel of a layer with what lies below it. All colours are premultiplied with their opacity, from 0 to 1.</summary>
/// <remarks>
/// Started from the shader of Silicate and then held against the flattened pictures Procreate keeps in its own files,
/// which settled where the application does something else: Add, Lighten, Darken and Exclusion mix opacity their own way,
/// Subtract is only limited at the end, Hard Mix is decided in numbers of 16 bits, and Hue and Saturation change
/// the saturation around the square root of the brightness. See <c>SPEC.md</c>.
/// </remarks>
internal static class ProcreateBlending {

  public static bool IsKnown(ProcreateBlendMode mode) => mode is >= ProcreateBlendMode.Normal and <= ProcreateBlendMode.SoftLight or >= ProcreateBlendMode.Darken and <= ProcreateBlendMode.Divide;

  /// <param name="below">What has been drawn so far.</param>
  /// <param name="layer">The layer's pixel, its opacity, mask and clipping already applied.</param>
  public static Vector4 Mix(ProcreateBlendMode mode, Vector4 below, Vector4 layer) {
    if (layer.W <= 0)
      return below;

    switch (mode) {
      case ProcreateBlendMode.Normal: return layer + below * (1 - layer.W);
      case ProcreateBlendMode.Add: return Vector4.Min(Vector4.One, below + layer);
      case ProcreateBlendMode.Lighten: return Vector4.Max(below, layer);
    }

    var (b, s) = (new Vector3(below.X, below.Y, below.Z), new Vector3(layer.X, layer.Y, layer.Z));
    var (inBelow, inLayer) = (below.W, layer.W);
    var opacity = inLayer + inBelow - inLayer * inBelow;
    switch (mode) {
      case ProcreateBlendMode.Darken: return new(Vector3.Min(b, s + b * (1 - inLayer)), inBelow);
      case ProcreateBlendMode.Exclusion: return new(_Limit(b + s - 2 * b * s), Math.Min(1, inBelow + inLayer));
      case ProcreateBlendMode.Subtract: return new(_Limit(s * (1 - inBelow) + b - s * inBelow), opacity);
    }

    var mixed = inBelow > 0 ? Mix(mode, Vector3.Min(b / inBelow, Vector3.One), Vector3.Min(s / inLayer, Vector3.One)) : default;
    return new(_Limit(s * (1 - inBelow) + b * (1 - inLayer) + inLayer * inBelow * mixed), opacity);
  }

  /// <summary>Mixes the pixel of a clipped layer with the one it is clipped to, whose opacity stays.</summary>
  public static Vector4 MixClipped(ProcreateBlendMode mode, Vector4 below, Vector4 layer) {
    var opacity = below.W;
    if (opacity <= 0)
      return below;

    var opaque = below / opacity;
    opaque.W = 1;
    var mixed = Mix(mode, opaque, layer) * opacity;
    mixed.W = opacity;
    return mixed;
  }

  /// <summary>Mixes colours that are not premultiplied.</summary>
  internal static Vector3 Mix(ProcreateBlendMode mode, Vector3 b, Vector3 s) => mode switch {
    ProcreateBlendMode.Multiply => b * s,
    ProcreateBlendMode.Screen => b + s - b * s,
    ProcreateBlendMode.Difference => Vector3.Abs(b - s),
    ProcreateBlendMode.LinearBurn => _Limit(b + s - Vector3.One),
    ProcreateBlendMode.Color => _WithBrightness(s, _Brightness(b)),
    ProcreateBlendMode.Luminosity => _WithBrightness(b, _Brightness(s)),
    ProcreateBlendMode.Hue => _WithBrightness(_WithSaturation(s, _Range(b)), _Brightness(b)),
    ProcreateBlendMode.Saturation => _WithBrightness(_WithSaturation(b, _Range(s)), _Brightness(b)),
    ProcreateBlendMode.LinearLight => _Limit(b + 2 * s - Vector3.One),
    ProcreateBlendMode.LighterColor => _Brightness(s) > _Brightness(b) ? s : b,
    ProcreateBlendMode.DarkerColor => _Brightness(s) < _Brightness(b) ? s : b,
    _ => new(_Mix(mode, b.X, s.X), _Mix(mode, b.Y, s.Y), _Mix(mode, b.Z, s.Z))
  };

  private static float _Mix(ProcreateBlendMode mode, float b, float s) => mode switch {
    ProcreateBlendMode.ColorDodge => _Dodge(b, s),
    ProcreateBlendMode.ColorBurn => _Burn(b, s),
    ProcreateBlendMode.Overlay => _HardLight(s, b),
    ProcreateBlendMode.HardLight => _HardLight(b, s),
    ProcreateBlendMode.SoftLight => s <= 0.5f ? 2 * b * s + b * b * (1 - 2 * s) : MathF.Sqrt(b) * (2 * s - 1) + 2 * b * (1 - s),
    ProcreateBlendMode.HardMix => _HardMix((Half)b, (Half)s),
    ProcreateBlendMode.VividLight => s <= 0.5f ? _Burn(b, 2 * s) : _Dodge(b, 2 * s - 1),
    ProcreateBlendMode.PinLight => s <= 0.5f ? Math.Min(b, 2 * s) : Math.Max(b, 2 * s - 1),
    ProcreateBlendMode.Divide => b <= 0 ? 0 : s <= 0 ? 1 : Math.Min(1, b / s),
    _ => throw new InvalidDataException($"The blend mode {(int)mode} is not known.")
  };

  private static float _HardLight(float b, float s) => s <= 0.5f ? 2 * b * s : b + (2 * s - 1) - b * (2 * s - 1);

  private static float _Dodge(float b, float s) => b <= 0 ? 0 : s >= 1 ? 1 : Math.Min(1, b / (1 - s));

  private static float _Burn(float b, float s) => b >= 1 ? 1 : s <= 0 ? 0 : 1 - Math.Min(1, (1 - b) / s);

  /// <summary>Vivid Light with every value sent to the nearer end.</summary>
  /// <remarks>
  /// On paper that asks whether the two add up to one. Many colours do so exactly, and which way they go then hangs on the
  /// numbers of 16 bits the application counts with, so those are used here too.
  /// </remarks>
  private static float _HardMix(Half b, Half s) {
    if (b >= Half.One || s >= Half.One)
      return b > Half.Zero ? 1 : 0;
    if (s <= Half.Zero)
      return 0;

    var two = (Half)2;
    var half = (Half)0.5f;
    return (s <= half ? Half.One - (Half.One - b) / (two * s) : b / (two * (Half.One - s))) >= half ? 1 : 0;
  }

  private static Vector3 _Limit(Vector3 colour) => Vector3.Clamp(colour, Vector3.Zero, Vector3.One);

  private static float _Brightness(Vector3 colour) => Vector3.Dot(colour, new(0.299f, 0.587f, 0.114f));

  private static float _Least(Vector3 colour) => Math.Min(colour.X, Math.Min(colour.Y, colour.Z));

  private static float _Most(Vector3 colour) => Math.Max(colour.X, Math.Max(colour.Y, colour.Z));

  private static float _Range(Vector3 colour) => _Most(colour) - _Least(colour);

  private static Vector3 _WithBrightness(Vector3 colour, float brightness) {
    colour += new Vector3(brightness - _Brightness(colour));
    var middle = new Vector3(_Brightness(colour));
    var (least, most) = (_Least(colour), _Most(colour));
    if (least < 0 && middle.X > least)
      colour = middle + (colour - middle) * middle.X / (middle.X - least);
    if (most > 1 && most > middle.X)
      colour = middle + (colour - middle) * (1 - middle.X) / (most - middle.X);
    return _Limit(colour);
  }

  private static Vector3 _WithSaturation(Vector3 colour, float range) {
    var own = _Range(colour);
    if (own < 1e-6f)
      return colour;

    var pivot = new Vector3(MathF.Sqrt(_Brightness(colour)));
    return _Limit(pivot + (colour - pivot) * (range / own));
  }
}
