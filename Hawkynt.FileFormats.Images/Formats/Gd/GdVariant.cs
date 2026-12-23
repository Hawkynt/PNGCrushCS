namespace FileFormat.Gd;

/// <summary>The three layouts libgd reads as a <c>.gd</c> image.</summary>
public enum GdVariant {

  /// <summary>GD 1.x: no signature, a byte colour count, a word transparent index and 256 RGB triplets.</summary>
  Gd1Palette,

  /// <summary>GD 2.x palette (<c>FF FF</c>): a word colour count, a dword transparent index and 256 RGBA quads.</summary>
  Gd2Palette,

  /// <summary>GD 2.x truecolour (<c>FF FE</c>): a dword transparent colour and one ARGB dword per pixel.</summary>
  Gd2TrueColor,
}
