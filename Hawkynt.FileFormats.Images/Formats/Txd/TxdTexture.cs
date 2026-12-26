using System.Collections.Generic;

namespace FileFormat.Txd;

/// <summary>One RenderWare <c>TextureNative</c>: its texture fields, its raster header and its stored levels.</summary>
/// <remarks>
/// The struct differs per platform (librw <c>readNativeTexture</c> of d3d8.cpp, d3d9.cpp and xbox.cpp):
/// D3D9 stores a D3D format code and a flags byte; D3D8 an alpha flag and a DXT number; the Xbox a
/// 16-bit alpha flag, a cube flag, a DXT format code and one block of all levels; the PS2 name and
/// mask strings, a 64-byte raster struct and one block of GS transfer data (ps2raster.cpp).
/// </remarks>
public sealed record TxdTexture {

  /// <summary>The platform id: 8 D3D8, 9 D3D9, 5 Xbox (4 and the FOURCC <c>PS2\0</c> are PS2).</summary>
  public uint Platform { get; init; } = TxdFile.PlatformD3D9;

  /// <summary>The texture struct chunk's library stamp.</summary>
  public uint LibraryStamp { get; init; } = TxdFile.DefaultLibraryStamp;

  /// <summary>Filter mode in bits 0–7, U and V addressing in bits 8–11 and 12–15.</summary>
  public uint FilterAddressing { get; init; } = 0x1101;

  public string Name { get; init; } = "";

  /// <summary>The alpha mask texture's name; often empty.</summary>
  public string Mask { get; init; } = "";

  /// <summary>The raster format: a <c>C*</c> pixel layout in bits 8–11 plus the PAL8/PAL4/MIPMAP/AUTOMIPMAP flags.</summary>
  public uint RasterFormat { get; init; }

  /// <summary>D3D9: the D3D format code (a FOURCC for DXT). D3D8, Xbox and GameCube: the has-alpha flag.</summary>
  public uint FormatOrAlpha { get; init; }

  /// <summary>Xbox only: the 16-bit flag librw takes for the cube-map flag.</summary>
  public ushort XboxCubeFlag { get; init; }

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Bits per texel of the raster (4, 8, 16 or 32; 16 for DXT).</summary>
  public int Depth { get; init; }

  public int LevelCount { get; init; } = 1;

  /// <summary>The raster type; 4 for a texture.</summary>
  public int RasterType { get; init; } = 4;

  /// <summary>D3D9: flags (1 has alpha, 2 cube, 4 auto-mipmap, 8 compressed). D3D8: DXT number. Xbox: DXT format code. GameCube: the GX texture format (read only; the struct body is kept).</summary>
  public byte Compression { get; init; }

  /// <summary>32 or 256 palette entries of four bytes (RGBA on D3D, BGRA on the Xbox), or null.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>PS2 only: the 64-byte raster struct (size, depth, format, version, GS registers, pixel and palette sizes) as stored.</summary>
  public byte[]? Ps2RasterHeader { get; init; }

  /// <summary>PS2 only: the library stamp of the raster struct chunk, which decides whether 4-bit textures are swizzled.</summary>
  public uint Ps2RasterStamp { get; init; }

  /// <summary>The stored levels. Xbox textures keep all levels in one block, stored as one entry; PS2 textures keep their pixel struct (all levels, then the palette) as one entry.</summary>
  public IReadOnlyList<byte[]> Levels { get; init; } = [];

  /// <summary>The texture's extension chunk body, kept as stored.</summary>
  public byte[] Extension { get; init; } = [];

  public int RasterPixelFormat => (int)(this.RasterFormat & 0xF00);
  public bool IsPal8 => (this.RasterFormat & TxdFile.RasterPal8) != 0;
  public bool IsPal4 => (this.RasterFormat & TxdFile.RasterPal4) != 0;
}
