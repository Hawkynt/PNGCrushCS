using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Txd;

/// <summary>
/// GameCube native textures (platform 6): a big-endian struct of GX texture data.
/// </summary>
/// <remarks>
/// Layout of RenderWare 3.3.0.3 and later (the newest header), as derived from Magic.TXD's rwlib
/// <c>textureMetaHeaderStructGeneric35</c> (spec only, no code taken) and checked against real
/// GameCube dictionaries:
/// <code>
/// +0   u32 platform (6)        +4  u32 filter/addressing    +8  u32 × 4 GX register words
/// +24  char name[32]           +56 char mask[32]            +88 u32 raster format flags
/// +92  u16 width, u16 height   +96 u8 depth, u8 levels, u8 GX texture format, u8 GX palette format (0xFF none)
/// +100 u32 has-alpha           +104 palette (16 or 256 big-endian entries when indexed)
///      u32 texel bytes, then the levels: each a GX surface of its block-aligned size
/// </code>
/// The struct body is kept verbatim for the writer; this class only reads it.
/// </remarks>
internal static class TxdGameCube {

  /// <summary>Bytes before the palette.</summary>
  internal const int HeaderSize = 104;

  /// <summary>GX palette format byte of a texture without a palette.</summary>
  internal const byte NoPalette = 0xFF;

  /// <summary>The oldest library version with the 104-byte header: 3.3.0.3.</summary>
  private const uint FirstVersion = 0x33003;

  internal readonly record struct Header(
    uint FilterAddressing, string Name, string Mask, uint RasterFormat, int Width, int Height, int Depth,
    int Levels, GxTextureFormat Format, byte PaletteFormat, bool HasAlpha);

  /// <summary>RenderWare's library version (0x3vvrb) from a chunk's library stamp.</summary>
  internal static uint LibraryVersion(uint stamp)
    => (stamp & 0xFFFF0000) == 0 ? stamp << 8 : ((stamp >> 14) & 0x3FF00) + 0x30000 | ((stamp >> 16) & 0x3F);

  internal static bool IsGameCube(ReadOnlySpan<byte> body)
    => body.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(body) == TxdFile.PlatformGameCube;

  internal static Header ReadHeader(ReadOnlySpan<byte> body, uint stamp) {
    if (LibraryVersion(stamp) < FirstVersion)
      throw new NotSupportedException(
        $"GameCube native texture of RenderWare {_Version(LibraryVersion(stamp))}: the headers before 3.3.0.3 are not decoded.");
    if (body.Length < HeaderSize + 4)
      throw new InvalidDataException("A GameCube native texture struct is truncated.");

    var format = (GxTextureFormat)body[98];
    var palette = body[99];
    if (!GxTextureCodec.IsKnown(format) || format == GxTextureFormat.C14X2)
      throw new NotSupportedException($"GameCube native texture with GX texture format 0x{body[98]:X2} is not decoded.");
    if (GxTextureCodec.PaletteEntries(format) > 0 && !GxTextureCodec.IsKnown((GxPaletteFormat)palette))
      throw new InvalidDataException($"A GameCube indexed texture names GX palette format 0x{palette:X2}.");

    return new(
      BinaryPrimitives.ReadUInt32BigEndian(body[4..]), _Name(body.Slice(24, 32)), _Name(body.Slice(56, 32)),
      BinaryPrimitives.ReadUInt32BigEndian(body[88..]),
      BinaryPrimitives.ReadUInt16BigEndian(body[92..]), BinaryPrimitives.ReadUInt16BigEndian(body[94..]),
      body[96], body[97], format, palette, BinaryPrimitives.ReadUInt32BigEndian(body[100..]) != 0);
  }

  /// <summary>Decodes the largest level of a GameCube native texture to RGBA32.</summary>
  internal static RawImage Decode(TxdTexture texture) {
    var body = texture.Levels.Count > 0 ? texture.Levels[0] : [];
    var header = ReadHeader(body, texture.LibraryStamp);
    int width = header.Width, height = header.Height;
    if (width <= 0 || height <= 0)
      throw new InvalidDataException($"Texture '{header.Name}' has no area ({width}×{height}).");
    if ((long)width * height > TxdFile.MaxPixels)
      throw new InvalidDataException($"Texture '{header.Name}' claims {width}×{height} pixels, more than {TxdFile.MaxPixels}.");
    if (header.Levels == 0)
      throw new InvalidDataException($"Native texture '{header.Name}' has no levels.");

    var entries = GxTextureCodec.PaletteEntries(header.Format);
    var at = HeaderSize;
    ReadOnlySpan<byte> palette = [];
    if (entries > 0) {
      if (entries * 2 > body.Length - at - 4)
        throw new InvalidDataException($"The palette of texture '{header.Name}' is truncated.");
      palette = body.AsSpan(at, entries * 2);
      at += entries * 2;
    }

    var texelBytes = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(at));
    at += 4;
    if (texelBytes > body.Length - at)
      throw new InvalidDataException($"Texture '{header.Name}' claims {texelBytes} texel bytes but only {body.Length - at} remain.");

    var levelSize = GxTextureCodec.GetDataSize(header.Format, width, height);
    if (levelSize > texelBytes)
      throw new InvalidDataException($"Texture '{header.Name}' needs {levelSize} bytes for its largest level but holds {texelBytes}.");

    var rgbaPalette = entries > 0 ? GxTextureCodec.BuildPalette(header.Format, (GxPaletteFormat)header.PaletteFormat, palette, false) : [];
    var rgba = new byte[checked(width * height * 4)];
    GxTextureCodec.Decode(header.Format, body.AsSpan(at, (int)levelSize), width, height, rgba, rgbaPalette);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  private static string _Name(ReadOnlySpan<byte> raw) {
    var end = raw.IndexOf((byte)0);
    return Encoding.ASCII.GetString(end < 0 ? raw : raw[..end]);
  }

  private static string _Version(uint version)
    => $"{version >> 16 & 0xF}.{version >> 12 & 0xF}.{version >> 8 & 0xF}.{version & 0xFF}";
}
