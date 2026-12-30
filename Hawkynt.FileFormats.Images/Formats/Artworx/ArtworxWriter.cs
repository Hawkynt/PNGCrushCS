using System;
using System.IO;
using FileFormat.TextMode;

namespace FileFormat.Artworx;

/// <summary>Writes Artworx text screens.</summary>
public static class ArtworxWriter {

  public static byte[] ToBytes(ArtworxFile file) {
    ArgumentNullException.ThrowIfNull(file.Cells);
    if (file.Palette is not { Length: ArtworxFile.PaletteSize } || file.Font is not { Length: ArtworxFile.FontSize })
      throw new ArgumentException("Artworx has 64 colours and 256 characters of 16 rows.", nameof(file));

    TextScreenPainter.CountRows(file.Cells.Length, ArtworxFile.ColumnCount, "Artworx");
    using MemoryStream target = new();
    target.WriteByte(1);
    target.Write(file.Palette);
    target.Write(file.Font);
    target.Write(file.Cells);
    file.Sauce?.Append(target, target.Length);
    return target.ToArray();
  }
}
