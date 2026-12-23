using System;
using System.IO;
using FileFormat.QuakeMip;

namespace FileFormat.Wad2;

/// <summary>Assembles WAD2 file bytes from a <see cref="Wad2File"/>.</summary>
public static class Wad2Writer {

  public static byte[] ToBytes(Wad2File file) {
    ArgumentNullException.ThrowIfNull(file);

    var textures = file.Textures;
    var numLumps = textures.Count;

    var lumpSizes = new int[numLumps];
    var totalDataSize = 0;
    for (var i = 0; i < numLumps; ++i) {
      lumpSizes[i] = _CalculateLumpSize(textures[i]);
      totalDataSize += lumpSizes[i];
    }

    var directoryOffset = Wad2Header.StructSize + totalDataSize;
    var totalSize = directoryOffset + numLumps * Wad2Entry.StructSize;

    var result = new byte[totalSize];
    var span = result.AsSpan();

    var header = new Wad2Header((byte)'W', (byte)'A', (byte)'D', (byte)'2', numLumps, directoryOffset);
    header.WriteTo(span);

    var dataOffset = Wad2Header.StructSize;
    for (var i = 0; i < numLumps; ++i) {
      var texture = textures[i];
      var lumpSize = lumpSizes[i];

      _WriteMipTex(result, dataOffset, texture);

      var entry = new Wad2Entry(
        dataOffset,
        lumpSize,
        lumpSize,
        (byte)Wad2LumpType.MipTex,
        0,
        0,
        texture.Name
      );
      var entryOffset = directoryOffset + i * Wad2Entry.StructSize;
      entry.WriteTo(span[entryOffset..]);

      dataOffset += lumpSize;
    }

    return result;
  }

  private static int _CalculateLumpSize(Wad2Texture texture) => MipTexLump.SizeOf(texture.Width, texture.Height, withPalette: false);

  private static void _WriteMipTex(byte[] result, int offset, Wad2Texture texture)
    => MipTexLump.Write(result.AsSpan(offset), texture.Name, texture.Width, texture.Height, texture.PixelData, texture.MipMaps, [], withPalette: false);
}
