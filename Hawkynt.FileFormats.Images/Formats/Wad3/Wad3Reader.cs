using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.QuakeMip;

namespace FileFormat.Wad3;

/// <summary>Reads WAD3 files from bytes, streams, or file paths.</summary>
public static class Wad3Reader {

  public static Wad3File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("WAD3 file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static Wad3File FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static Wad3File FromSpan(ReadOnlySpan<byte> data) {

    if (data.Length < Wad3Header.StructSize)
      throw new InvalidDataException("Data too small for a valid WAD3 file.");

    var header = Wad3Header.ReadFrom(data);

    if (header.Magic1 != (byte)'W' || header.Magic2 != (byte)'A' || header.Magic3 != (byte)'D' || header.Magic4 != (byte)'3')
      throw new InvalidDataException("Invalid WAD3 signature.");

    var numLumps = header.NumLumps;
    var directoryOffset = header.DirectoryOffset;

    var requiredSize = directoryOffset + (long)numLumps * Wad3Entry.StructSize;
    if (data.Length < requiredSize)
      throw new InvalidDataException("Data too small for the declared WAD3 directory.");

    var textures = new List<Wad3Texture>();
    for (var i = 0; i < numLumps; ++i) {
      var entryOffset = directoryOffset + i * Wad3Entry.StructSize;
      var entry = Wad3Entry.ReadFrom(data[entryOffset..]);

      if (entry.Type != (byte)Wad3LumpType.MipTex)
        continue;

      var lumpStart = entry.FilePos;
      if (lumpStart + Wad3MipTexHeader.StructSize > data.Length)
        continue;

      var texture = _ReadMipTex(data, lumpStart);
      textures.Add(texture);
    }

    return new Wad3File { Textures = textures };
  }

  public static Wad3File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private static Wad3Texture _ReadMipTex(ReadOnlySpan<byte> data, int lumpStart) {
    var lump = MipTexLump.Read(data[lumpStart..], withPalette: true);
    return new Wad3Texture {
      Name = lump.Name,
      Width = lump.Width,
      Height = lump.Height,
      PixelData = lump.Levels[0],
      MipMaps = lump.Levels[1..],
      Palette = lump.Palette!,
    };
  }
}
