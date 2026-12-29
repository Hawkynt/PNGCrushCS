using System.Collections.Generic;

namespace FileFormat.MacResource;

/// <summary>An icon that is nothing but pixels, so that its type alone says what it is.</summary>
/// <param name="MaskType">The icon in black and white that has its mask; the type itself where that is behind its pixels.</param>
internal sealed record MacIconKind(int Width, int Height, int Bits, string? MaskType) {

  public const string Icon = "ICON", LargeMask = "ICN#", SmallMask = "ics#", MiniMask = "icm#";

  public static readonly IReadOnlyDictionary<string, MacIconKind> All = new Dictionary<string, MacIconKind> {
    [Icon] = new(32, 32, 1, null),
    [LargeMask] = new(32, 32, 1, LargeMask),
    ["icl4"] = new(32, 32, 4, LargeMask),
    ["icl8"] = new(32, 32, 8, LargeMask),
    [SmallMask] = new(16, 16, 1, SmallMask),
    ["ics4"] = new(16, 16, 4, SmallMask),
    ["ics8"] = new(16, 16, 8, SmallMask),
    [MiniMask] = new(16, 12, 1, MiniMask),
    ["icm4"] = new(16, 12, 4, MiniMask),
    ["icm8"] = new(16, 12, 8, MiniMask),
  };

  /// <summary>The bytes of its pixels.</summary>
  public int PixelSize => this.Width * this.Height * this.Bits / 8;

  /// <summary>The bytes of its mask.</summary>
  public int MaskSize => this.Width * this.Height / 8;

  public byte[] Colors => this.Bits switch { 8 => MacSystemPalette.Eight, 4 => MacSystemPalette.Four, _ => MacSystemPalette.One };
}
