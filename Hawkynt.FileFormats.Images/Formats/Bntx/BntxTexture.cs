using System;

namespace FileFormat.Bntx;

/// <summary>One <c>nn::gfx::ResTexture</c> (BRTI block) of a BNTX file and its stored image data.</summary>
public sealed record BntxTexture {

  /// <summary>The texture's name from the string pool.</summary>
  public string Name { get; init; } = string.Empty;

  /// <summary>Texture flags: 1 packaged texture layout, 4 sparse, 8 always set.</summary>
  public byte Flags { get; init; } = 1;

  /// <summary>Storage dimension: 1 1D, 2 2D, 3 3D.</summary>
  public byte StorageDimension { get; init; } = 2;

  /// <summary>Tile mode: 0 Tegra block linear, 1 pitch linear.</summary>
  public ushort TileMode { get; init; }

  /// <summary>The swizzle value of the texture info.</summary>
  public ushort Swizzle { get; init; }

  /// <summary>The multisample count.</summary>
  public ushort SampleCount { get; init; } = 1;

  /// <summary>The image format: channel format in the high byte, type format in the low.</summary>
  public uint Format { get; init; }

  /// <summary>The GPU usage flags; 0x20 (texture) in known files.</summary>
  public uint UsageFlags { get; init; } = 0x20;

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Depth of a 3D texture; one otherwise.</summary>
  public int Depth { get; init; } = 1;

  /// <summary>Array layers; six for a cube map.</summary>
  public int ArrayLength { get; init; } = 1;

  /// <summary>The 8-byte packaged texture layout; bits 0–2 of its first byte are the block height's base-2 logarithm.</summary>
  public ulong PackagedLayout { get; init; }

  /// <summary>The 20 padding bytes after the layout (0x3C–0x4F of the block).</summary>
  public byte[] Reserved { get; init; } = new byte[20];

  /// <summary>Required alignment of the image data in bytes.</summary>
  public uint Alignment { get; init; } = 0x200;

  /// <summary>Channel sources for red, green, blue, alpha: 0 zero, 1 one, 2 red, 3 green, 4 blue, 5 alpha.</summary>
  public byte[] ChannelMapping { get; init; } = [2, 3, 4, 5];

  /// <summary>The image dimension: 0 1D, 1 2D, 2 3D, 3 cube, 4 1D array, 5 2D array, 6–7 multisample, 8 cube array, 9 rectangle.</summary>
  public byte ImageDimension { get; init; } = 1;

  /// <summary>The image data as stored, all layers and levels, from the first level's address.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>Start of every level within <see cref="Data"/>.</summary>
  public long[] MipOffsets { get; init; } = [0];

  /// <summary>Number of levels.</summary>
  public int MipCount => this.MipOffsets.Length;

  /// <summary>The block height of the first level in GOBs, from the packaged layout.</summary>
  public int LayoutBlockHeight => 1 << (int)(this.PackagedLayout & 7);
}
