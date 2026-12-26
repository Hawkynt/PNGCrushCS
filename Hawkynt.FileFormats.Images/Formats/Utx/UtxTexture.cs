using System.Collections.Generic;

namespace FileFormat.Utx;

/// <summary>One mip level of an Unreal texture: its size and its stored texels.</summary>
public sealed record UtxMip(int Width, int Height, byte[] Data) {

  /// <summary>log2 of the width, as the engine stores it beside the size.</summary>
  public byte WidthBits { get; init; } = UtxFile.Log2(Width);

  /// <summary>log2 of the height.</summary>
  public byte HeightBits { get; init; } = UtxFile.Log2(Height);
}

/// <summary>A <c>Texture</c> export of an Unreal package, with the palette it references resolved.</summary>
public sealed record UtxTexture {

  /// <summary>The export's object name.</summary>
  public string Name { get; init; } = "";

  /// <summary>The <c>Format</c> property as stored; its meaning depends on the engine generation.</summary>
  public byte Format { get; init; }

  /// <summary>The <c>bMasked</c> property: in UE1 palette index 0 is transparent.</summary>
  public bool Masked { get; init; }

  /// <summary>The export's object flags.</summary>
  public uint ObjectFlags { get; init; } = UtxFile.DefaultObjectFlags;

  /// <summary>256 palette entries of R, G, B, A bytes for P8 textures, otherwise null.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>The name of the palette export, kept for writing.</summary>
  public string? PaletteName { get; init; }

  /// <summary>The mip levels as stored, largest first.</summary>
  public IReadOnlyList<UtxMip> Mips { get; init; } = [];

  /// <summary>The UE1 <c>bHasComp</c> property: a second, compressed mip array follows the first.</summary>
  public bool HasComp { get; init; }

  /// <summary>The UE1 <c>CompFormat</c> property: the format code of <see cref="CompMips"/> (3 = DXT1 in UT's S3TC textures).</summary>
  public byte CompFormat { get; init; }

  /// <summary>The UE1 compressed mip levels (UT's S3TC textures), largest first; empty without <see cref="HasComp"/>.</summary>
  public IReadOnlyList<UtxMip> CompMips { get; init; } = [];
}
