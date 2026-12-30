namespace FileFormat.Sai2;

/// <summary>How a layer is mixed with what is below it.</summary>
public enum Sai2BlendMode {
  Normal,

  /// <summary>The members of a folder are mixed with what is below the folder.</summary>
  PassThrough,
  Multiply,
  Screen,
  Overlay,
  Shade,
  Luminosity,
  LumiAndShade,
  Burn,
  Dodge,
  BurnAndDodge,
  Darken,
  Lighten,
  DarkerColor,
  LighterColor,
  ColorBurn,
  LinearBurn,
  ColorDodge,
  LinearDodge,
  SoftLight,
  HardLight,

  /// <summary>The newer mode <c>ilit</c>; the older one is <see cref="VividLightCompatible"/>.</summary>
  VividLight,

  /// <summary>The mode <c>vlit</c>.</summary>
  VividLightCompatible,
  LinearLight,
  PinLight,
  HardMix,
  Difference,
  Exclusion,
  Subtract,
  Divide,
  Hue,
  Saturation,
  Color,
  Luminance,

  /// <summary>One that is not known.</summary>
  Unknown
}
