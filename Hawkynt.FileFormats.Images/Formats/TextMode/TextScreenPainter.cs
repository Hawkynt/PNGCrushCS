using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.TextMode;

/// <summary>Draws the memory of a text screen, a character and an attribute for each cell, in the 16 colours it has.</summary>
internal static class TextScreenPainter {

  /// <summary>The most cells that are drawn; the picture then has 256 MiB.</summary>
  public const int MaxCells = 1 << 21;

  /// <summary>The most cells that are drawn with colours of 24 bits; the picture then has 192 MiB.</summary>
  public const int MaxTrueColorCells = 1 << 19;

  /// <summary>Colours a screen has at a time.</summary>
  public const int Colors = 16;

  /// <summary>Checks that the bytes of the cells are whole rows, not none and not too many, and counts the rows.</summary>
  public static int CountRows(long length, int columns, string format) {
    if (length <= 0 || length % (columns * 2) != 0)
      throw new InvalidDataException($"{format}: {length} bytes are not whole rows of {columns} cells.");
    if (length / 2 > MaxCells)
      throw new InvalidDataException($"{format}: {length / 2} cells are more than the {MaxCells} that are drawn.");

    return (int)(length / 2 / columns);
  }

  /// <summary>Draws the cells.</summary>
  /// <param name="cells">Character and attribute of every cell, row by row.</param>
  /// <param name="columns">Cells in a row.</param>
  /// <param name="font">256 glyphs, a byte a row, highest bit left.</param>
  /// <param name="glyphHeight">Rows of a glyph.</param>
  /// <param name="palette">16 colours.</param>
  /// <param name="nonBlink">Whether the highest bit of an attribute belongs to the ground.</param>
  /// <param name="nineDots">Whether a cell has a ninth dot.</param>
  /// <param name="metadata">What the picture carries along.</param>
  public static RawImage Paint(
    ReadOnlySpan<byte> cells, int columns, ReadOnlySpan<byte> font, int glyphHeight, byte[] palette,
    bool nonBlink = true, bool nineDots = false, ImageMetadata? metadata = null) {
    var rows = cells.Length / 2 / columns;
    var cellWidth = nineDots ? 9 : 8;
    var width = columns * cellWidth;
    var pixels = new byte[width * rows * glyphHeight];
    var groundMask = nonBlink ? 0x0F : 0x07;
    for (var cell = 0; cell < rows * columns; ++cell) {
      var character = cells[cell * 2];
      var attribute = cells[cell * 2 + 1];
      var letter = (byte)(attribute & 0x0F);
      var ground = (byte)((attribute >> 4) & groundMask);
      var (row, column) = Math.DivRem(cell, columns);
      var at = row * glyphHeight * width + column * cellWidth;
      foreach (var bits in font.Slice(character * glyphHeight, glyphHeight)) {
        for (var x = 0; x < 8; ++x)
          pixels[at + x] = (bits & (0x80 >> x)) != 0 ? letter : ground;
        if (nineDots)
          pixels[at + 8] = character is >= 0xC0 and <= 0xDF ? pixels[at + 7] : ground;

        at += width;
      }
    }

    return new() {
      Width = width,
      Height = rows * glyphHeight,
      Format = PixelFormat.Indexed8,
      PixelData = pixels,
      Palette = palette,
      PaletteCount = Colors,
      Metadata = metadata,
    };
  }

  /// <summary>Draws cells that have two colours of 24 bits each.</summary>
  public static RawImage Paint(ReadOnlySpan<TrueColorCell> cells, int columns, BitmapFont font, bool nineDots, ImageMetadata? metadata) {
    var rows = cells.Length / columns;
    var cellWidth = nineDots ? 9 : 8;
    var stride = columns * cellWidth * 3;
    var pixels = new byte[stride * rows * font.CellHeight];
    for (var cell = 0; cell < cells.Length; ++cell) {
      var (character, letter, ground) = cells[cell];
      var (row, column) = Math.DivRem(cell, columns);
      var line = row * font.CellHeight * stride + column * cellWidth * 3;
      foreach (var bits in font.GlyphData.AsSpan(character * font.CellHeight, font.CellHeight)) {
        // The ninth dot repeats the eighth in line-drawing characters.
        var dots = bits << 1 | (character is >= 0xC0 and <= 0xDF ? bits & 1 : 0);
        for (var x = 0; x < cellWidth; ++x) {
          var color = (dots & (0x100 >> x)) != 0 ? letter : ground;
          var at = line + x * 3;
          (pixels[at], pixels[at + 1], pixels[at + 2]) = (color.Red, color.Green, color.Blue);
        }

        line += stride;
      }
    }

    return new() {
      Width = columns * cellWidth,
      Height = rows * font.CellHeight,
      Format = PixelFormat.Rgb24,
      PixelData = pixels,
      Metadata = metadata,
    };
  }

  /// <summary>Colours of six bits a channel as colours of eight.</summary>
  public static byte[] Widen(ReadOnlySpan<byte> levels, string format) {
    var result = new byte[levels.Length];
    for (var i = 0; i < result.Length; ++i) {
      if (levels[i] > 63)
        throw new InvalidDataException($"{format}: a colour has the level {levels[i]}, 63 is the highest.");

      result[i] = (byte)(levels[i] << 2 | levels[i] >> 4);
    }

    return result;
  }
}
