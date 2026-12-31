using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.TextMode;

namespace FileFormat.FigletFont;

/// <summary>Draws letters side by side.</summary>
internal static class FigletFontSheet {

  /// <summary>How many letters there are to a row.</summary>
  public const int LettersPerRow = 16;

  /// <summary>The letters up to the last that draws or takes room, and the columns of the widest.</summary>
  private static (int Used, int Columns) _Measure(IReadOnlyList<FigletLetter> letters, FigletHeader header) {
    var (used, columns) = (1, 1);
    for (var i = 0; i < letters.Count; ++i)
      foreach (var cell in letters[i].CellsWith(header.HardBlank))
        (used, columns) = (i + 1, Math.Max(columns, cell.Column + UnsciiFont.ColumnsOf(cell.Character)));

    return ((long)columns * header.Height * LettersPerRow * ((used + LettersPerRow - 1) / LettersPerRow)) <= TextScreenPainter.MaxCells
      ? (used, columns)
      : throw new InvalidDataException($"{FigletFontFile.FormatName}: {used} letters of up to {columns}x{header.Height} characters are more than are drawn.");
  }

  private static (int Width, int Height) _SizeOf(int used, int columns, int rows)
    => (Math.Min(used, LettersPerRow) * columns * UnsciiFont.CellWidth, (used + LettersPerRow - 1) / LettersPerRow * rows * UnsciiFont.CellHeight);

  /// <summary>The size of the picture in pixels.</summary>
  public static (int Width, int Height) SizeOf(IReadOnlyList<FigletLetter> letters, FigletHeader header) {
    var (used, columns) = _Measure(letters, header);
    return _SizeOf(used, columns, header.Height);
  }

  /// <summary>Draws a sheet.</summary>
  public static RawImage Draw(IReadOnlyList<FigletLetter> letters, FigletHeader header, ImageMetadata? metadata) {
    var (used, columns) = _Measure(letters, header);
    var (width, height) = _SizeOf(used, columns, header.Height);
    var pixels = new byte[width * height];
    for (var i = 0; i < used; ++i)
      foreach (var cell in letters[i].CellsWith(header.HardBlank)) {
        var row = i / LettersPerRow * header.Height + cell.Row;
        var column = i % LettersPerRow * columns + cell.Column;
        _Draw(pixels.AsSpan((row * UnsciiFont.CellHeight * width) + column * UnsciiFont.CellWidth), width, cell);
      }

    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Indexed8,
      PixelData = pixels,
      Palette = [.. TextPalette.DefaultEga],
      PaletteCount = TextPalette.ColorCount,
      Metadata = metadata,
    };
  }

  private static void _Draw(Span<byte> pixels, int width, FigletCell cell) {
    var dots = UnsciiFont.DotsOf(cell.Character);
    var (ground, letter) = ((byte)(cell.Attribute >> 4), (byte)(cell.Attribute & 0x0F));

    // Where character and glyph differ in width, the cells of the character count.
    var glyphCells = dots.Length / UnsciiFont.CellHeight;
    for (var cells = 0; cells < UnsciiFont.ColumnsOf(cell.Character); ++cells)
      for (var y = 0; y < UnsciiFont.CellHeight; ++y) {
        var bits = cells < glyphCells ? dots[y * glyphCells + cells] : 0;
        var line = pixels.Slice(y * width + cells * UnsciiFont.CellWidth, UnsciiFont.CellWidth);
        for (var x = 0; x < line.Length; ++x)
          line[x] = (bits & 0x80 >> x) != 0 ? letter : ground;
      }
  }
}
