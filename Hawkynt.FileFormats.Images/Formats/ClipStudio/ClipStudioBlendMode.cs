namespace FileFormat.ClipStudio;

/// <summary>How a layer mixes with what lies below it, by the numbers of the file.</summary>
public enum ClipStudioBlendMode {
  Normal = 0,
  Darken = 1,
  Multiply = 2,
  ColorBurn = 3,
  LinearBurn = 4,
  Subtract = 5,
  DarkerColor = 6,
  Lighten = 7,
  Screen = 8,
  ColorDodge = 9,
  GlowDodge = 10,
  Add = 11,
  AddGlow = 12,
  LighterColor = 13,
  Overlay = 14,
  SoftLight = 15,
  HardLight = 16,
  VividLight = 17,
  LinearLight = 18,
  PinLight = 19,
  HardMix = 20,
  Difference = 21,
  Exclusion = 22,
  Hue = 23,
  Saturation = 24,
  Color = 25,
  Brightness = 26,

  /// <summary>For folders: what is inside mixes with what is below the folder.</summary>
  PassThrough = 30,
  Divide = 36,
}
