using System;
using System.Collections.Generic;

namespace FileFormat.TexFont;

/// <summary>Writes packed fonts of TeX, every glyph in the packing that is shortest for it, as <c>gftopk</c> does.</summary>
public static class TexPackedFontWriter {

  /// <summary>The largest run that takes two half bytes at most, in the packing with the most of them.</summary>
  private const int _LongestShortRun = 208;

  public static byte[] ToBytes(TexPackedFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var font = file.Font;
    var output = new TexFontOutput();
    output.Preamble(TexPackedFontReader.Version, font.Comment);
    output.Number(font.DesignSize, 4);
    output.Number(font.Checksum, 4);
    output.Number(font.HorizontalPixelsPerPoint, 4);
    output.Number(font.VerticalPixelsPerPoint, 4);

    foreach (var glyph in font.Glyphs) {
      output.Specials(glyph.Specials, TexPackedFontReader.FirstCommand);
      _WriteGlyph(output, glyph);
    }

    output.Specials(font.Specials, TexPackedFontReader.FirstCommand);
    output.Byte(TexPackedFontReader.Postamble);
    while (output.Position % 4 != 0)
      output.Byte(TexPackedFontReader.NoOperation);

    return output.ToArray();
  }

  private static void _WriteGlyph(TexFontOutput output, TexFontGlyph glyph) {
    var box = glyph.Box;
    glyph.Check();
    var (left, top) = (-box.X, glyph.Top);
    var (packing, startsLit, raster) = _Pack(glyph);
    var flag = packing << 4 | (startsLit ? 8 : 0);

    var isPlain = glyph is { Code: >= 0 and <= 0xFF, TfmWidth: >= 0 and <= 0xFFFFFF, AdvanceY: 0, AdvanceX: >= 0 } && (glyph.AdvanceX & 0xFFFF) == 0;
    var pixels = glyph.AdvanceX >> 16;
    if (isPlain && pixels <= 0xFF && box.Width <= 0xFF && box.Height <= 0xFF && left == (sbyte)left && top == (sbyte)top && raster.Length + 8 <= 0x3FF)
      Short(1);
    else if (isPlain && box.Width <= 0xFFFF && box.Height <= 0xFFFF && left == (short)left && top == (short)top && raster.Length + 13 <= 0x2FFFF)
      Short(2);
    else {
      output.Byte(flag | 7);
      foreach (var value in (ReadOnlySpan<int>)[raster.Length + 28, glyph.Code, glyph.TfmWidth, glyph.AdvanceX, glyph.AdvanceY, box.Width, box.Height, left, top])
        output.Number(value, 4);
    }

    output.Bytes(raster);
    return;

    void Short(int bytes) {
      var length = raster.Length + 3 + 5 * bytes;
      output.Byte(flag | (bytes - 1) * 4 | length >> (8 * bytes));
      output.Number(length, bytes);
      output.Byte(glyph.Code);
      output.Number(glyph.TfmWidth, 3);
      foreach (var value in (ReadOnlySpan<int>)[pixels, box.Width, box.Height, left, top])
        output.Number(value, bytes);
    }
  }

  private static (int Packing, bool StartsLit, byte[] Raster) _Pack(TexFontGlyph glyph) {
    var box = glyph.Box;
    if (box.IsEmpty)
      return (TexPackedFontReader.Bits, false, []);

    var runs = _Runs(glyph, out var startsLit);
    var (packing, halves) = _BestPacking(runs);
    var bits = ((long)box.Width * box.Height + 7) / 8;
    return (halves + 1) / 2 > bits
      ? (TexPackedFontReader.Bits, startsLit, _PackBits(glyph, (int)bits))
      : (packing, startsLit, _PackRuns(runs, packing, halves));
  }

  /// <summary>The runs of the glyph, all rows in one; a negative number says how often the row of the next run is repeated.</summary>
  /// <remarks>
  /// The number stands at the first change of colour in the row, in front of everything where the first pixel of the
  /// glyph is lit. Rows of one colour have no place for it, so they are never repeated but make a longer run.
  /// </remarks>
  private static List<int> _Runs(TexFontGlyph glyph, out bool startsLit) {
    var (width, height) = (glyph.Box.Width, glyph.Box.Height);
    var runs = new List<int>();
    startsLit = (glyph.Row(0)[0] & 0x80) != 0;
    var (lit, run) = (false, 0);
    for (var y = 0; y < height; ++y) {
      var row = glyph.Row(y);
      var x = BitRow.NextChange(row, 0, width, lit);
      if (x == width) {
        run += width;
        continue;
      }

      var repeat = 0;
      // A row of the other colour alone begins with a change, but has none to hold the number.
      if (x > 0 || BitRow.NextChange(row, 0, width, !lit) < width)
        for (; y + 1 < height && _AreSame(row, glyph.Row(y + 1), width); ++y)
          ++repeat;

      // Only in front of a first pixel that is lit there is nothing to end.
      if (run + x > 0)
        runs.Add(run + x);
      if (repeat > 0)
        runs.Add(-repeat);

      for (lit = !lit; ; lit = !lit) {
        var end = BitRow.NextChange(row, x, width, lit);
        run = end - x;
        if (end == width)
          break;

        runs.Add(run);
        x = end;
      }
    }

    runs.Add(run);
    return runs;
  }

  private static bool _AreSame(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int width)
    => a[..^1].SequenceEqual(b[..^1]) && ((a[^1] ^ b[^1]) & (0xFF00 >> ((width - 1 & 7) + 1)) & 0xFF) == 0;

  /// <summary>Which packing takes the fewest half bytes, the last of equal ones, and how many.</summary>
  private static (int Packing, int Halves) _BestPacking(List<int> runs) {
    var (best, least) = (0, int.MaxValue);
    for (var packing = 0; packing < TexPackedFontReader.Bits; ++packing) {
      var halves = 0;
      foreach (var run in runs)
        halves += run == -1 ? 1 : run < 0 ? 1 + _HalvesOf(-run, packing) : _HalvesOf(run, packing);

      if (halves <= least)
        (best, least) = (packing, halves);
    }

    return (best, least);
  }

  private static int _HalvesOf(int number, int packing) {
    if (number <= packing)
      return 1;
    if (number <= _LongestShortRun - 15 * packing)
      return 2;

    var halves = 1;
    for (var rest = number - (_LongestShortRun - 15 * packing) + 15; rest >= 16; rest >>= 4)
      halves += 2;

    return halves;
  }

  private static byte[] _PackRuns(List<int> runs, int packing, int halves) {
    var result = new byte[(halves + 1) / 2];
    var position = 0;
    var longest = _LongestShortRun - 15 * packing;
    foreach (var run in runs)
      switch (run) {
        case -1:
          Half(15);
          break;
        case < 0:
          Half(14);
          Number(-run);
          break;
        default:
          Number(run);
          break;
      }

    return result;

    void Half(int value) {
      result[position >> 1] |= (byte)((position & 1) == 0 ? value << 4 : value);
      ++position;
    }

    void Number(int number) {
      if (number <= packing) {
        Half(number);
        return;
      }

      if (number <= longest) {
        number -= packing + 1;
        Half(number / 16 + packing + 1);
        Half(number % 16);
        return;
      }

      number += 15 - longest;
      var shift = 0;
      for (; number >> shift >= 16; shift += 4)
        Half(0);

      for (; shift >= 0; shift -= 4)
        Half(number >> shift & 15);
    }
  }

  private static byte[] _PackBits(TexFontGlyph glyph, int length) {
    var result = new byte[length];
    var width = glyph.Box.Width;
    for (var y = 0; y < glyph.Box.Height; ++y) {
      var row = glyph.Row(y);
      for (var x = BitRow.NextChange(row, 0, width, false); x < width; x = BitRow.NextChange(row, x, width, false))
        for (var end = BitRow.NextChange(row, x, width, true); x < end; ++x) {
          var target = (long)y * width + x;
          result[target >> 3] |= (byte)(0x80 >> (int)(target & 7));
        }
    }

    return result;
  }
}
