using FileFormat.Gx2;

namespace FileFormat.Gtx;

/// <summary>The ranges of mip levels and slices exposed by a GX2 texture.</summary>
public readonly record struct GtxTextureView(uint FirstMip, uint MipCount, uint FirstSlice, uint SliceCount);

/// <summary>One GX2 texture of a GTX file: its <c>GX2Surface</c> description and its image and mip data.</summary>
public sealed record GtxSurface {

  /// <summary>GX2SurfaceDim: 0 1D, 1 2D, 2 3D, 3 cube, 4 1D array, 5 2D array, 6 2D MSAA, 7 2D MSAA array.</summary>
  public uint Dimension { get; init; }

  /// <summary>Width of the base level in pixels.</summary>
  public int Width { get; init; }

  /// <summary>Height of the base level in pixels.</summary>
  public int Height { get; init; }

  /// <summary>Depth of a volume, faces of a cube map or layers of an array; 1 otherwise.</summary>
  public int Depth { get; init; }

  /// <summary>Mip levels including the base.</summary>
  public int MipCount { get; init; }

  /// <summary>The GX2SurfaceFormat value.</summary>
  public uint Format { get; init; }

  /// <summary>GX2AAMode; only single-sampled surfaces are decoded.</summary>
  public uint AntiAliasing { get; init; }

  /// <summary>GX2SurfaceUse flags.</summary>
  public uint Use { get; init; }

  /// <summary>The tile mode the surface was laid out with.</summary>
  public Gx2TileMode TileMode { get; init; }

  /// <summary>The swizzle word; bits 8-10 hold the pipe and bank swizzle.</summary>
  public uint Swizzle { get; init; }

  /// <summary>The base alignment GX2 computed.</summary>
  public uint Alignment { get; init; }

  /// <summary>The padded pitch of the base level in elements.</summary>
  public int Pitch { get; init; }

  /// <summary>The 13 mip offsets: the first is mip 1's offset from the image start, the rest are relative to the mip data.</summary>
  public uint[] MipOffsets { get; init; } = new uint[13];

  /// <summary>The texture view. Null selects the entire surface when writing.</summary>
  public GtxTextureView? View { get; init; }

  /// <summary>GX2Texture's component selectors for red, green, blue and alpha (0-3 a channel, 4 zero, 5 one).</summary>
  public byte[] ComponentSelectors { get; init; } = [0, 1, 2, 3];

  /// <summary>The five GPU register words, or null to derive them when writing.</summary>
  public uint[]? TextureRegisters { get; init; }

  /// <summary>The tiled base level.</summary>
  public byte[] ImageData { get; init; } = [];

  /// <summary>The tiled levels after the base, or empty.</summary>
  public byte[] MipData { get; init; } = [];

  /// <summary>Whether the slices are depth.</summary>
  public bool IsVolume => this.Dimension == 2;

  /// <summary>Whether the slices are cube faces.</summary>
  public bool IsCube => this.Dimension == 3;

  /// <summary>Slices stored per level: the depth (halved per level for a volume) or one.</summary>
  public int SlicesAt(int level)
    => this.Dimension switch {
      0 or 1 or 6 => 1,
      2 => System.Math.Max(1, this.Depth >> level),
      3 => System.Math.Max(6, this.Depth),
      _ => System.Math.Max(1, this.Depth),
    };
}
