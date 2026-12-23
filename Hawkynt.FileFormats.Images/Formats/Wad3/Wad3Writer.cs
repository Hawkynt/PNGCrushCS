using System;
using System.IO;
using FileFormat.QuakeMip;

namespace FileFormat.Wad3;

/// <summary>Assembles WAD3 file bytes from a <see cref="Wad3File"/>.</summary>
public static class Wad3Writer {

  public static byte[] ToBytes(Wad3File file) {
    ArgumentNullException.ThrowIfNull(file);

    var textures = file.Textures;
    var numLumps = textures.Count;

    // Calculate lump sizes and total data
    var lumpSizes = new int[numLumps];
    var totalDataSize = 0;
    for (var i = 0; i < numLumps; ++i) {
      lumpSizes[i] = _CalculateLumpSize(textures[i]);
      totalDataSize += lumpSizes[i];
    }

    var directoryOffset = Wad3Header.StructSize + totalDataSize;
    var totalSize = directoryOffset + numLumps * Wad3Entry.StructSize;

    var result = new byte[totalSize];
    var span = result.AsSpan();

    // Write header
    var header = new Wad3Header((byte)'W', (byte)'A', (byte)'D', (byte)'3', numLumps, directoryOffset);
    header.WriteTo(span);

    // Write each texture lump and directory entry
    var dataOffset = Wad3Header.StructSize;
    for (var i = 0; i < numLumps; ++i) {
      var texture = textures[i];
      var lumpSize = lumpSizes[i];

      _WriteMipTex(result, dataOffset, texture);

      var entry = new Wad3Entry(
        dataOffset,
        lumpSize,
        lumpSize,
        (byte)Wad3LumpType.MipTex,
        0,
        0,
        texture.Name
      );
      var entryOffset = directoryOffset + i * Wad3Entry.StructSize;
      entry.WriteTo(span[entryOffset..]);

      dataOffset += lumpSize;
    }

    return result;
  }

  private static int _CalculateLumpSize(Wad3Texture texture) => MipTexLump.SizeOf(texture.Width, texture.Height, withPalette: true);

  private static void _WriteMipTex(byte[] result, int offset, Wad3Texture texture)
    => MipTexLump.Write(result.AsSpan(offset), texture.Name, texture.Width, texture.Height, texture.PixelData, texture.MipMaps, texture.Palette, withPalette: true);
}
