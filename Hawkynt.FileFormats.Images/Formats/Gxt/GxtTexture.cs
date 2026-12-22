using System;

namespace FileFormat.Gxt;

/// <summary>One texture of a GXT file: its <c>SceGxtTextureInfo</c> fields and its stored bytes.</summary>
public sealed record GxtTexture {

  /// <summary>Texels in the hardware's Morton order, in power-of-two squares.</summary>
  public const uint TypeSwizzled = 0x00000000;
  /// <summary>Six swizzled faces.</summary>
  public const uint TypeCube = 0x40000000;
  /// <summary>Rows, each padded to a multiple of eight texels.</summary>
  public const uint TypeLinear = 0x60000000;
  /// <summary>32×32-texel tiles.</summary>
  public const uint TypeTiled = 0x80000000;
  /// <summary>Swizzled, with dimensions that need not be powers of two.</summary>
  public const uint TypeSwizzledArbitrary = 0xA0000000;
  /// <summary>Rows with an explicit stride the GXT header does not carry.</summary>
  public const uint TypeLinearStrided = 0xC0000000;
  /// <summary>Six swizzled faces with dimensions that need not be powers of two.</summary>
  public const uint TypeCubeArbitrary = 0xE0000000;

  /// <summary>The <c>SceGxmTextureType</c>.</summary>
  public uint Type { get; init; }

  /// <summary>The <c>SceGxmTextureFormat</c>: base format in the top byte, component swizzle in bits 12–14.</summary>
  public uint Format { get; init; }

  /// <summary>Visible width in texels.</summary>
  public int Width { get; init; }

  /// <summary>Visible height in texels.</summary>
  public int Height { get; init; }

  /// <summary>Mipmap levels stored, at least one.</summary>
  public int MipCount { get; init; } = 1;

  /// <summary>The palette this texture uses from the file's P4 or P8 list, or -1.</summary>
  public int PaletteIndex { get; init; } = -1;

  /// <summary>The texture-info flags word, kept as read.</summary>
  public uint Flags { get; init; }

  /// <summary>The stored bytes, all levels and faces included.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>The base format (top byte of <see cref="Format"/>).</summary>
  public uint BaseFormat => this.Format & 0xFF000000;

  /// <summary>The component swizzle selector (bits 12–14 of <see cref="Format"/>).</summary>
  public int Swizzle => (int)(this.Format >> 12 & 7);
}
