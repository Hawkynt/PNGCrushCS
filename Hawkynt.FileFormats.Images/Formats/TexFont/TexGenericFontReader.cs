using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.BdfFont;
using FileFormat.Core;

namespace FileFormat.TexFont;

/// <summary>Reads generic fonts, the output of Metafont.</summary>
public static class TexGenericFontReader {

  internal const byte Version = 131;
  internal const int PaintLong = 64;
  internal const int Begin = 67;
  internal const int BeginShort = 68;
  internal const int End = 69;
  internal const int Skip = 70;
  internal const int NewRow = 74;
  internal const int FirstSpecial = 239;
  internal const int NumberSpecial = 243;
  internal const int NoOperation = 244;
  internal const int Locator = 245;
  internal const int LocatorShort = 246;
  internal const int Postamble = 248;
  internal const int PostambleEnd = 249;
  internal const byte Filler = 223;

  internal static ReadOnlySpan<byte> Magic => [TexFontCommand.Preamble, Version];

  /// <summary>A run of lit pixels: how many rows below the top, how far right of the left edge, how long.</summary>
  private readonly record struct Run(int Y, int X, int Length);

  public static TexGenericFontFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("TeX generic font not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static TexGenericFontFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static TexGenericFontFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static TexGenericFontFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false);

  /// <summary>Only the boxes of the glyphs.</summary>
  internal static IReadOnlyCollection<BdfFontBox> ReadBoxes(ReadOnlySpan<byte> data)
    => [.. _Read(data, true).Font.Glyphs.Select(glyph => glyph.Box)];

  private static TexGenericFontFile _Read(ReadOnlySpan<byte> data, bool onlyBoxes) {
    var input = new TexFontBytes(data, "TeX generic font");
    if (!input.Take(2).SequenceEqual(Magic))
      throw input.Bad("the file does not start with F7 83");

    var comment = input.Text(input.Byte());
    var budget = TexBitmapFont.Budget(data.Length);
    var glyphs = new List<TexFontGlyph>();
    var specials = new List<TexFontSpecial>();
    for (;;) {
      var command = input.Byte();
      switch (command) {
        case Begin or BeginShort:
          // Commands for other programs inside a glyph come before it, where packed fonts have them.
          var glyph = _ReadGlyph(ref input, command, specials, onlyBoxes, ref budget);
          glyphs.Add(glyph with { Specials = [.. specials] });
          specials.Clear();
          break;
        case >= FirstSpecial and <= NumberSpecial:
          specials.Add(_Special(ref input, command));
          break;
        case NoOperation:
          break;
        case Postamble:
          if (!onlyBoxes)
            TexBitmapFont.CheckSheet([.. glyphs.ConvertAll(g => g.Box)], data.Length);

          return _ReadPostamble(ref input, new() { Comment = comment, Specials = specials }, glyphs);
        default:
          throw input.Bad($"command {command} between two characters");
      }
    }
  }

  private static TexFontSpecial _Special(ref TexFontBytes input, int command)
    => input.Special(command == NumberSpecial ? 0 : command - FirstSpecial + 1);

  private static TexFontGlyph _ReadGlyph(ref TexFontBytes input, int command, List<TexFontSpecial> specials, bool onlyBox, ref long budget) {
    int code;
    long left, right, bottom, top;
    if (command == Begin) {
      code = input.Signed32();
      input.Signed32();
      (left, right, bottom, top) = (input.Signed32(), input.Signed32(), input.Signed32(), input.Signed32());
    } else {
      code = input.Byte();
      var width = input.Byte();
      right = input.Byte();
      left = right - width;
      var height = input.Byte();
      top = input.Byte();
      bottom = top - height;
    }

    if (right < left || top < bottom)
      throw input.Bad($"character {code} has a box that ends before it begins");

    // Columns and rows are counted from the upper left corner; a painted pixel outside the box enlarges it.
    var runs = new List<Run>();
    long x = 0, y = 0;
    var (columns, rows) = (right - left, top - bottom + 1);
    var lit = false;
    for (;;) {
      command = input.Byte();
      switch (command) {
        case < Begin:
          var length = command < PaintLong ? command : input.Number(command - PaintLong + 1);
          if (lit && length > 0) {
            columns = Math.Max(columns, x + length);
            rows = Math.Max(rows, y + 1);
            if (columns > int.MaxValue || rows > int.MaxValue)
              throw input.Bad($"character {code} is too large");

            runs.Add(new((int)y, (int)x, length));
          }

          x += length;
          lit = !lit;
          continue;
        case >= Skip and < NewRow:
          y += input.Number(command - Skip) + 1L;
          (x, lit) = (0, false);
          continue;
        case >= NewRow and < FirstSpecial:
          ++y;
          (x, lit) = (command - NewRow, true);
          continue;
        case >= FirstSpecial and <= NumberSpecial:
          specials.Add(_Special(ref input, command));
          continue;
        case NoOperation:
          continue;
        case End:
          break;
        default:
          throw input.Bad($"command {command} within character {code}");
      }

      break;
    }

    // A character without pixels has a box of one row and no column.
    if (columns == 0)
      rows = 0;

    var lowest = top - rows + 1;
    if (columns > int.MaxValue || rows > int.MaxValue || lowest is < int.MinValue or > int.MaxValue)
      throw input.Bad($"character {code} is too large");

    var glyph = new TexFontGlyph { Code = code, Box = new((int)columns, (int)rows, (int)left, (int)lowest) };
    if (glyph.Box.IsEmpty || onlyBox)
      return glyph;

    budget -= (columns + 7) / 8 * rows;
    if (budget < 0)
      throw input.Bad($"character {code} is {columns}x{rows} pixels large, more than the file can describe");

    var stride = glyph.Box.Stride(1);
    var bitmap = new byte[stride * (int)rows];
    foreach (var run in runs)
      BitRow.Fill(bitmap.AsSpan(run.Y * stride, stride), run.X, run.Length);

    return glyph with { Bitmap = bitmap };
  }

  private static TexGenericFontFile _ReadPostamble(ref TexFontBytes input, TexBitmapFont font, List<TexFontGlyph> glyphs) {
    var start = input.Position - 1;
    input.Signed32();
    font = font with {
      DesignSize = input.Signed32(),
      Checksum = input.Signed32(),
      HorizontalPixelsPerPoint = input.Signed32(),
      VerticalPixelsPerPoint = input.Signed32(),
    };
    input.Take(16);

    var measures = new TexFontMeasures?[256];
    for (int command; (command = input.Byte()) != PostambleEnd;)
      switch (command) {
        case Locator or LocatorShort:
          var residue = input.Byte();
          if (measures[residue] != null)
            throw input.Bad($"character {residue} has its measures twice");

          var (advanceX, advanceY) = command == Locator ? (input.Signed32(), input.Signed32()) : (input.Byte() << 16, 0);
          measures[residue] = new(residue, input.Signed32(), advanceX, advanceY);
          input.Signed32();
          break;
        case >= FirstSpecial and <= NumberSpecial:
          _Special(ref input, command);
          break;
        case NoOperation:
          break;
        default:
          throw input.Bad($"command {command} in the postamble");
      }

    if (input.Signed32() != start || input.Byte() != Version || input.Take(4).ContainsAnyExcept(Filler))
      throw input.Bad("the file does not end as it should");

    var drawn = new bool[256];
    for (var i = 0; i < glyphs.Count; ++i) {
      var residue = glyphs[i].Code & 0xFF;
      drawn[residue] = true;
      glyphs[i] = measures[residue] is var (_, width, x, y)
        ? glyphs[i] with { TfmWidth = width, AdvanceX = x, AdvanceY = y }
        : throw input.Bad($"character {glyphs[i].Code} has no measures");
    }

    return new() {
      Font = font with { Glyphs = glyphs },
      MeasuresOnly = [.. measures.OfType<TexFontMeasures>().Where(m => !drawn[m.Residue])],
    };
  }
}
