using System;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Tpl;

/// <summary>One picture of a TPL file: its image header, its optional palette and its levels.</summary>
public sealed record TplImage {

  /// <summary>The GX texture format.</summary>
  public GxTextureFormat Format { get; init; }

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Horizontal wrap mode: 0 clamp, 1 repeat, 2 mirror.</summary>
  public uint WrapS { get; init; }

  /// <summary>Vertical wrap mode: 0 clamp, 1 repeat, 2 mirror.</summary>
  public uint WrapT { get; init; }

  /// <summary>Minification filter (GX numbering: 0 near, 1 linear, 2 to 5 the mipmap filters).</summary>
  public uint MinFilter { get; init; } = 1;

  /// <summary>Magnification filter: 0 near, 1 linear.</summary>
  public uint MagFilter { get; init; } = 1;

  public float LodBias { get; init; }
  public byte EdgeLod { get; init; }
  public byte MinLod { get; init; }

  /// <summary>The largest LOD; the file holds levels 0 to this one.</summary>
  public byte MaxLod { get; init; }

  /// <summary>Byte 0x23 of the image header.</summary>
  public byte Unpacked { get; init; }

  /// <summary>Whether the image table names a palette header for this picture.</summary>
  public bool HasPalette => this.PaletteData != null;

  /// <summary>The palette format; meaningful when <see cref="HasPalette"/>.</summary>
  public GxPaletteFormat PaletteFormat { get; init; }

  /// <summary>Byte 0x02 of the palette header.</summary>
  public byte PaletteUnpacked { get; init; }

  /// <summary>Byte 0x03 of the palette header.</summary>
  public byte PalettePadding { get; init; }

  /// <summary>The palette as stored, two bytes an entry, or <c>null</c> when the picture has no palette header.</summary>
  public byte[]? PaletteData { get; init; }

  /// <summary>The first level, encoded as stored.</summary>
  public byte[] TextureData { get; init; } = [];

  /// <summary>The smaller levels, encoded as stored, largest first.</summary>
  public byte[][] MipMaps { get; init; } = [];
}
