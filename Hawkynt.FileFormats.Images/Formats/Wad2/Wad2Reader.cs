using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.QuakeMip;

namespace FileFormat.Wad2;

/// <summary>Reads WAD2 files from bytes, streams, or file paths.</summary>
public static class Wad2Reader {

  public static Wad2File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("WAD2 file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static Wad2File FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static Wad2File FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < Wad2Header.StructSize)
      throw new InvalidDataException("Data too small for a valid WAD2 file.");

    var span = data;
    var header = Wad2Header.ReadFrom(span);

    if (header.Magic1 != (byte)'W' || header.Magic2 != (byte)'A' || header.Magic3 != (byte)'D' || header.Magic4 != (byte)'2')
      throw new InvalidDataException("Invalid WAD2 signature.");

    var numLumps = header.NumLumps;
    var directoryOffset = header.DirectoryOffset;

    var requiredSize = directoryOffset + (long)numLumps * Wad2Entry.StructSize;
    if (data.Length < requiredSize)
      throw new InvalidDataException("Data too small for the declared WAD2 directory.");

    var textures = new List<Wad2Texture>();
    for (var i = 0; i < numLumps; ++i) {
      var entryOffset = directoryOffset + i * Wad2Entry.StructSize;
      var entry = Wad2Entry.ReadFrom(span[entryOffset..]);

      if (entry.Type != (byte)Wad2LumpType.MipTex)
        continue;

      var lumpStart = entry.FilePos;
      if (lumpStart + Wad2MipTexHeader.StructSize > data.Length)
        continue;

      var texture = _ReadMipTex(data, lumpStart);
      textures.Add(texture);
    }

    return new Wad2File { Textures = textures };
  
  }

  public static Wad2File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private static Wad2Texture _ReadMipTex(ReadOnlySpan<byte> data, int lumpStart) {
    var lump = MipTexLump.Read(data[lumpStart..], withPalette: false);
    return new Wad2Texture {
      Name = lump.Name,
      Width = lump.Width,
      Height = lump.Height,
      PixelData = lump.Levels[0],
      MipMaps = lump.Levels[1..],
    };
  }
}
