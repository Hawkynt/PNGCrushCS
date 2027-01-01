using System;

namespace FileFormat.TexFont;

/// <summary>Writes generic fonts with the commands Metafont chooses.</summary>
public static class TexGenericFontWriter {

  /// <summary>The bounds Metafont starts from; they stay where a font has no character.</summary>
  private const int _Unbounded = 4096;

  /// <summary>How far right the first lit pixel of a row may lie for the short command.</summary>
  private const int _LongestNewRow = TexGenericFontReader.FirstSpecial - TexGenericFontReader.NewRow - 1;

  public static byte[] ToBytes(TexGenericFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var font = file.Font;
    var output = new TexFontOutput();
    output.Preamble(TexGenericFontReader.Version, font.Comment);

    var measures = new TexFontMeasures?[256];
    var pointers = new int[256];
    Array.Fill(pointers, -1);
    foreach (var measure in file.MeasuresOnly)
      measures[measure.Residue] = measure;

    var (left, right, bottom, top) = (_Unbounded, -_Unbounded, _Unbounded, -_Unbounded);
    foreach (var glyph in font.Glyphs) {
      var residue = (byte)glyph.Code;
      var measure = new TexFontMeasures(residue, glyph.TfmWidth, glyph.AdvanceX, glyph.AdvanceY);
      if ((measures[residue] ??= measure) != measure)
        throw new ArgumentException($"Character {glyph.Code} has other measures than one before whose code is the same modulo 256.");

      var start = output.Position;
      output.Specials(glyph.Specials, TexGenericFontReader.FirstSpecial);
      var (painted, lowest) = _WriteGlyph(output, glyph, pointers[residue]);
      pointers[residue] = start;
      left = Math.Min(left, glyph.Box.X);
      right = Math.Max(right, painted);
      bottom = Math.Min(bottom, lowest);
      top = Math.Max(top, glyph.Top);
    }

    var end = output.Position;
    output.Specials(font.Specials, TexGenericFontReader.FirstSpecial);
    var postamble = output.Position;
    output.Byte(TexGenericFontReader.Postamble);
    foreach (var value in (ReadOnlySpan<int>)[
      end, font.DesignSize, font.Checksum, font.HorizontalPixelsPerPoint, font.VerticalPixelsPerPoint, left, right, bottom, top
    ])
      output.Number(value, 4);

    foreach (var entry in measures)
      if (entry is { } measure)
        _WriteLocator(output, measure, pointers[measure.Residue]);

    output.Byte(TexGenericFontReader.PostambleEnd);
    output.Number(postamble, 4);
    output.Byte(TexGenericFontReader.Version);
    for (var count = 4 + (-output.Position & 3); count > 0; --count)
      output.Byte(TexGenericFontReader.Filler);

    return output.ToArray();
  }

  private static void _WriteLocator(TexFontOutput output, TexFontMeasures measure, int pointer) {
    if (measure is { AdvanceY: 0, AdvanceX: >= 0 and <= 0xFF0000 } && (measure.AdvanceX & 0xFFFF) == 0) {
      output.Byte(TexGenericFontReader.LocatorShort);
      output.Byte(measure.Residue);
      output.Byte(measure.AdvanceX >> 16);
    } else {
      output.Byte(TexGenericFontReader.Locator);
      output.Byte(measure.Residue);
      output.Number(measure.AdvanceX, 4);
      output.Number(measure.AdvanceY, 4);
    }

    output.Number(measure.TfmWidth, 4);
    output.Number(pointer, 4);
  }

  /// <summary>Writes a glyph and returns how far right and down its pixels reach.</summary>
  private static (int Right, int Bottom) _WriteGlyph(TexFontOutput output, TexFontGlyph glyph, int previous) {
    glyph.Check();
    var box = glyph.Box;
    var (width, height) = box.IsEmpty ? (0, 0) : (box.Width, box.Height);
    var (right, top, extent) = (box.X + width, glyph.Top, Math.Max(0, height - 1));
    if (previous == -1 && glyph.Code is >= 0 and <= 0xFF && width <= 0xFF && right is >= 0 and <= 0xFF && extent <= 0xFF && top is >= 0 and <= 0xFF) {
      output.Byte(TexGenericFontReader.BeginShort);
      foreach (var value in (ReadOnlySpan<int>)[glyph.Code, width, right, extent, top])
        output.Byte(value);
    } else {
      output.Byte(TexGenericFontReader.Begin);
      foreach (var value in (ReadOnlySpan<int>)[glyph.Code, previous, box.X, right, top - extent, top])
        output.Number(value, 4);
    }

    var (last, painted) = (-1, 0);
    for (var y = 0; y < height; ++y) {
      var row = glyph.Row(y);
      var x = BitRow.NextChange(row, 0, width, false);
      if (x == width)
        continue;

      var down = y - Math.Max(0, last);
      if (down == 1 && x <= _LongestNewRow)
        output.Byte(TexGenericFontReader.NewRow + x);
      else {
        if (down > 0)
          _WriteSkip(output, down - 1);

        _WritePaint(output, x);
      }

      last = y;
      for (var lit = true; ; lit = !lit) {
        var end = BitRow.NextChange(row, x, width, lit);
        if (!lit && end == width)
          break;

        _WritePaint(output, end - x);
        x = end;
        if (lit)
          painted = Math.Max(painted, end);
        if (end == width)
          break;
      }
    }

    output.Byte(TexGenericFontReader.End);
    return last < 0 ? (right, top - extent) : (box.X + painted, top - last);
  }

  private static void _WriteSkip(TexFontOutput output, int blankRows) {
    var bytes = blankRows switch { 0 => 0, <= 0xFF => 1, <= 0xFFFF => 2, _ => 3 };
    output.Byte(TexGenericFontReader.Skip + bytes);
    output.Number(blankRows, bytes);
  }

  private static void _WritePaint(TexFontOutput output, int length) {
    if (length < TexGenericFontReader.PaintLong) {
      output.Byte(length);
      return;
    }

    var bytes = length switch { <= 0xFF => 1, <= 0xFFFF => 2, _ => 3 };
    output.Byte(TexGenericFontReader.PaintLong + bytes - 1);
    output.Number(length, bytes);
  }
}
