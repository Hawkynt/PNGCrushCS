namespace FileFormat.Procreate;

/// <summary>How a layer mixes with what lies below it, by the numbers of the file.</summary>
public enum ProcreateBlendMode {
  Normal = 0,
  Multiply = 1,
  Screen = 2,
  Add = 3,
  Lighten = 4,
  Exclusion = 5,
  Difference = 6,
  Subtract = 7,
  LinearBurn = 8,
  ColorDodge = 9,
  ColorBurn = 10,
  Overlay = 11,
  HardLight = 12,
  Color = 13,
  Luminosity = 14,
  Hue = 15,
  Saturation = 16,
  SoftLight = 17,

  /// <summary>Shown as "Darken" or, where the layer is so named in a sample, "Shade"; both have this number.</summary>
  Darken = 19,
  HardMix = 20,
  VividLight = 21,
  LinearLight = 22,
  PinLight = 23,
  LighterColor = 24,
  DarkerColor = 25,
  Divide = 26,
}
