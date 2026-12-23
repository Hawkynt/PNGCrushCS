using System;

namespace FileFormat.QuakeMip;

/// <summary>Assembles a loose miptex lump: Half-Life's layout when the file has a palette, Quake's when it has none.</summary>
public static class QuakeMipWriter {

  public static byte[] ToBytes(QuakeMipFile file) {
    if (file.Width is <= 0 or > MipTexLump.MaxSide || file.Height is <= 0 or > MipTexLump.MaxSide)
      throw new ArgumentException($"A miptex of {file.Width}x{file.Height} is no size.", nameof(file));

    var withPalette = file.Palette != null;
    var result = new byte[MipTexLump.SizeOf(file.Width, file.Height, withPalette)];
    MipTexLump.Write(result, file.Name, file.Width, file.Height, file.PixelData ?? [], file.MipMaps, file.Palette ?? [], withPalette);
    return result;
  }
}
