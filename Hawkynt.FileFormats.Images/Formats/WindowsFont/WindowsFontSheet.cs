using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.BdfFont;
using FileFormat.Core;

namespace FileFormat.WindowsFont;

/// <summary>Draws the characters of a font side by side.</summary>
internal static class WindowsFontSheet {

  /// <summary>How the characters are laid out: how many to a row, how many rows, and the box each of them gets.</summary>
  /// <remarks>Rows count downwards in the font and upwards in the box, whose origin is the upper left corner of a character.</remarks>
  public static (int Columns, int Rows, BdfFontBox Cell) Layout(WindowsFontStrike strike) {
    var cell = default(BdfFontBox);
    foreach (var glyph in strike.Glyphs)
      cell = BdfFontFile.Union(cell, _BoxOf(strike, glyph));

    return (Math.Min(strike.Glyphs.Count, WindowsFontFile.SheetColumns), (strike.Glyphs.Count + WindowsFontFile.SheetColumns - 1) / WindowsFontFile.SheetColumns, cell);
  }

  /// <summary>Draws the sheet, white on black.</summary>
  public static RawImage Draw(WindowsFontStrike strike)
    => BdfFontFile.ToRawImage(new() {
      Glyphs = [.. strike.Glyphs.Select(glyph => {
        var box = _BoxOf(strike, glyph);
        return new BdfFontGlyph { Box = box, Bitmap = strike.IsVector ? _DrawStrokes(glyph, box) : glyph.Bitmap };
      })],
    });

  /// <summary>The place of a character, enlarged where strokes reach out of it.</summary>
  private static BdfFontBox _BoxOf(WindowsFontStrike strike, WindowsFontGlyph glyph) {
    var box = new BdfFontBox(glyph.Width, strike.PixelHeight, 0, -strike.PixelHeight);
    foreach (var (fromX, fromY, toX, toY) in _LinesOf(glyph)) {
      var (left, top) = (Math.Min(fromX, toX), Math.Min(fromY, toY));
      var (right, bottom) = (Math.Max(fromX, toX), Math.Max(fromY, toY));
      box = BdfFontFile.Union(box, new(right - left + 1, bottom - top + 1, left, -bottom - 1));
    }

    return box;
  }

  private static IEnumerable<(int FromX, int FromY, int ToX, int ToY)> _LinesOf(WindowsFontGlyph glyph) {
    var (x, y) = (0, 0);
    foreach (var stroke in glyph.Strokes) {
      var (nextX, nextY) = (x + stroke.X, y + stroke.Y);
      if (!stroke.IsPenUp)
        yield return (x, y, nextX, nextY);

      (x, y) = (nextX, nextY);
    }
  }

  private static byte[] _DrawStrokes(WindowsFontGlyph glyph, BdfFontBox box) {
    if (box.IsEmpty)
      return [];

    var stride = box.Stride(1);
    var bitmap = new byte[stride * box.Height];
    var top = -(box.Y + box.Height);
    foreach (var (fromX, fromY, toX, toY) in _LinesOf(glyph)) {
      // Bresenham's line, one pixel wide and with both of its ends.
      var (x, y) = (fromX, fromY);
      var (dx, dy) = (Math.Abs(toX - fromX), -Math.Abs(toY - fromY));
      var (stepX, stepY) = (Math.Sign(toX - fromX), Math.Sign(toY - fromY));
      for (var error = dx + dy;;) {
        var column = x - box.X;
        bitmap[(y - top) * stride + (column >> 3)] |= (byte)(0x80 >> (column & 7));
        if (x == toX && y == toY)
          break;

        var doubled = 2 * error;
        if (doubled >= dy) {
          error += dy;
          x += stepX;
        }

        if (doubled <= dx) {
          error += dx;
          y += stepY;
        }
      }
    }

    return bitmap;
  }
}
