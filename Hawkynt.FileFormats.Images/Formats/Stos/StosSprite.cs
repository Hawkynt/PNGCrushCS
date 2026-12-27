using FileFormat.Core;

namespace FileFormat.Stos;

/// <summary>The screen resolution a STOS sprite is drawn for, which sets its plane count.</summary>
public enum StosSpriteResolution {
  /// <summary>Four planes, 16 colours.</summary>
  Low,
  /// <summary>Two planes, 4 colours.</summary>
  Medium,
  /// <summary>One plane.</summary>
  High,
}

/// <summary>One sprite of a sprite bank, with its hot spot and the picture its mask and planes make.</summary>
public sealed record StosSprite(StosSpriteResolution Resolution, int Width, int Height, int HotspotX, int HotspotY, RawImage Image);

/// <summary>What a STOS data bank holds.</summary>
public enum StosBankKind {
  Sprites,
  Icons,
  PackedScreen,
}
