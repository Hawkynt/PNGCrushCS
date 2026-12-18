using System;
using System.IO;

namespace FileFormat.QuakeMip;

/// <summary>Reads loose Quake / Half-Life miptex lumps from bytes, streams, or file paths.</summary>
public static class QuakeMipReader {

  public static QuakeMipFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Miptex file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static QuakeMipFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static QuakeMipFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a lump, as Half-Life's when a valid palette follows the fourth level and as Quake's otherwise.</summary>
  public static QuakeMipFile FromSpan(ReadOnlySpan<byte> data) {
    var lump = MipTexLump.Read(data, withPalette: false);
    if (MipTexLump.HasPalette(data))
      lump = MipTexLump.Read(data, withPalette: true);

    return new() {
      Name = lump.Name,
      Width = lump.Width,
      Height = lump.Height,
      PixelData = lump.Levels[0],
      MipMaps = lump.Levels[1..],
      Palette = lump.Palette,
    };
  }
}
