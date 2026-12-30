using System;
using System.IO;
using FileFormat.TextMode;

namespace FileFormat.Artworx;

/// <summary>Reads Artworx text screens.</summary>
public static class ArtworxReader {

  public static ArtworxFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Artworx file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static ArtworxFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static ArtworxFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static ArtworxFile FromSpan(ReadOnlySpan<byte> data) {
    var sauce = SauceRecord.Detach(data, out var content);
    if (content.Length < ArtworxFile.CellsOffset)
      throw new InvalidDataException($"Artworx: {content.Length} bytes do not hold the colours and the font.");
    if (content[0] != 1)
      throw new InvalidDataException($"Artworx: version {content[0]} is not known, only 1 is.");

    var palette = content.Slice(1, ArtworxFile.PaletteSize);
    TextScreenPainter.Widen(palette, "Artworx");

    // The cells are an even number of bytes, so an odd one is the end-of-file byte.
    var cells = content[ArtworxFile.CellsOffset..];
    if (cells.Length % 2 != 0)
      cells = SauceRecord.WithoutEndOfFile(cells);
    if (cells.Length % 2 != 0)
      throw new InvalidDataException("Artworx: the last cell has no attribute.");

    TextScreenPainter.CountRows(cells.Length, ArtworxFile.ColumnCount, "Artworx");
    return new() {
      Palette = palette.ToArray(),
      Font = content.Slice(1 + ArtworxFile.PaletteSize, ArtworxFile.FontSize).ToArray(),
      Cells = cells.ToArray(),
      Sauce = sauce,
    };
  }
}
