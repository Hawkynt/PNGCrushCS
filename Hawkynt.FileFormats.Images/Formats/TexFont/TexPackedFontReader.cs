using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.BdfFont;
using FileFormat.Core;

namespace FileFormat.TexFont;

/// <summary>Reads packed fonts of TeX.</summary>
public static class TexPackedFontReader {

  internal const byte Version = 89;
  internal const int FirstCommand = 240;
  internal const int NumberCommand = 244;
  internal const int Postamble = 245;
  internal const int NoOperation = 246;

  /// <summary>The packing of a glyph stored as bits.</summary>
  internal const int Bits = 14;

  internal static ReadOnlySpan<byte> Magic => [TexFontCommand.Preamble, Version];

  public static TexPackedFontFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("TeX packed font not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static TexPackedFontFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static TexPackedFontFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static TexPackedFontFile FromSpan(ReadOnlySpan<byte> data) => new() { Font = _Read(data, null) };

  /// <summary>Only the boxes of the glyphs.</summary>
  internal static IReadOnlyCollection<BdfFontBox> ReadBoxes(ReadOnlySpan<byte> data) {
    var boxes = new List<BdfFontBox>();
    _Read(data, boxes);
    return boxes;
  }

  /// <summary>Reads a font, or with <paramref name="boxes"/> just the boxes, leaving the bitmaps packed.</summary>
  private static TexBitmapFont _Read(ReadOnlySpan<byte> data, List<BdfFontBox>? boxes) {
    var input = new TexFontBytes(data, "TeX packed font");
    if (!input.Take(2).SequenceEqual(Magic))
      throw input.Bad("the file does not start with F7 59");

    var font = new TexBitmapFont {
      Comment = input.Text(input.Byte()),
      DesignSize = input.Signed32(),
      Checksum = input.Signed32(),
      HorizontalPixelsPerPoint = input.Signed32(),
      VerticalPixelsPerPoint = input.Signed32(),
    };

    var budget = TexBitmapFont.Budget(data.Length);
    var glyphs = new List<TexFontGlyph>();
    var specials = new List<TexFontSpecial>();
    for (;;) {
      var command = input.Byte();
      switch (command) {
        case < FirstCommand:
          var glyph = _ReadGlyph(ref input, command, boxes != null, ref budget) with { Specials = [.. specials] };
          specials.Clear();
          glyphs.Add(glyph);
          boxes?.Add(glyph.Box);
          break;
        case < NumberCommand:
          specials.Add(input.Special(command - FirstCommand + 1));
          break;
        case NumberCommand:
          specials.Add(input.Special(0));
          break;
        case NoOperation:
          break;
        case Postamble:
          if (boxes == null)
            TexBitmapFont.CheckSheet([.. glyphs.ConvertAll(g => g.Box)], data.Length);

          return font with { Glyphs = glyphs, Specials = specials };
        default:
          throw input.Bad($"there is no command {command}");
      }
    }
  }

  /// <summary>Reads a glyph. Its flag byte holds the packing, the colour of the first run and how long the fields are.</summary>
  private static TexFontGlyph _ReadGlyph(ref TexFontBytes input, int flag, bool onlyBox, ref long budget) {
    var (form, high) = (flag & 7, flag & 3);
    int length, code, width, advanceX, advanceY, columns, rows, left, top;
    int start;
    if (form == 7) {
      length = input.Signed32();
      code = input.Signed32();
      start = input.Position;
      (width, advanceX, advanceY) = (input.Signed32(), input.Signed32(), input.Signed32());
      (columns, rows, left, top) = (input.Signed32(), input.Signed32(), input.Signed32(), input.Signed32());
    } else {
      var isWide = form >= 4;
      var bytes = isWide ? 2 : 1;
      length = high << (8 * bytes) | input.Number(bytes);
      code = input.Byte();
      start = input.Position;
      width = input.Number(3);
      var pixels = input.Number(bytes);
      if (pixels > short.MaxValue)
        throw input.Bad($"character {code} moves the pen by {pixels} pixels");

      (advanceX, advanceY) = (pixels << 16, 0);
      (columns, rows) = (input.Number(bytes), input.Number(bytes));
      (left, top) = isWide ? (input.Signed16(), input.Signed16()) : (input.Signed8(), input.Signed8());
    }

    // The length counts from behind the code on.
    var raster = input.Take((long)length - (input.Position - start));
    if (columns < 0 || rows < 0)
      throw input.Bad($"character {code} is {columns}x{rows} pixels large");

    var bottom = (long)top - rows + 1;
    if (left == int.MinValue || bottom is < int.MinValue or > int.MaxValue)
      throw input.Bad($"character {code} lies too far away");

    var box = new BdfFontBox(columns, rows, -left, (int)bottom);
    var glyph = new TexFontGlyph { Code = code, TfmWidth = width, AdvanceX = advanceX, AdvanceY = advanceY, Box = box };
    if (box.IsEmpty || onlyBox)
      return glyph;

    budget -= ((long)columns + 7) / 8 * rows;
    if (budget < 0)
      throw input.Bad($"character {code} is {columns}x{rows} pixels large, more than the file can describe");

    var bitmap = new byte[box.Stride(1) * rows];
    var packing = flag >> 4;
    var problem = packing == Bits ? _CopyBits(raster, bitmap, box) : new RunReader(raster, packing).Unpack(bitmap, box, (flag & 8) != 0);
    return problem == null ? glyph with { Bitmap = bitmap } : throw input.Bad($"character {code}: {problem}");
  }

  /// <summary>Copies rows that follow each other without a gap.</summary>
  private static string? _CopyBits(ReadOnlySpan<byte> raster, Span<byte> bitmap, BdfFontBox box) {
    if (raster.Length < ((long)box.Width * box.Height + 7) / 8)
      return "its bits are cut off";

    var stride = box.Stride(1);
    var lastMask = (byte)(0xFF00 >> ((box.Width - 1 & 7) + 1));
    for (var y = 0; y < box.Height; ++y) {
      var source = (long)y * box.Width;
      var (at, shift) = ((int)(source >> 3), (int)(source & 7));
      var row = bitmap.Slice(y * stride, stride);
      for (var i = 0; i < stride; ++i, ++at)
        row[i] = (byte)(raster[at] << shift | (shift > 0 && at + 1 < raster.Length ? raster[at + 1] >> (8 - shift) : 0));

      row[^1] &= lastMask;
    }

    return null;
  }

  /// <summary>Unpacks runs of pixels from half bytes.</summary>
  private ref struct RunReader(ReadOnlySpan<byte> raster, int packing) {

    private const int _RepeatMany = 14;
    private const int _RepeatOnce = 15;

    private readonly ReadOnlySpan<byte> _raster = raster;
    private int _position;

    private int _Half() {
      var index = this._position >> 1;
      if (index >= this._raster.Length)
        return -1;

      return (this._position++ & 1) == 0 ? this._raster[index] >> 4 : this._raster[index] & 15;
    }

    /// <summary>A number that starts with this half byte, or -1 if it is cut off or too large.</summary>
    private int _Number(int first) {
      if (first > packing) {
        var second = this._Half();
        return second < 0 ? -1 : (first - packing - 1) * 16 + second + packing + 1;
      }

      if (first > 0)
        return first;

      // As many zeros as there are digits behind the first one.
      var digits = 0;
      int digit;
      do {
        digit = this._Half();
        ++digits;
      } while (digit == 0);

      long value = digit;
      for (; digits > 0 && digit >= 0 && value <= int.MaxValue; --digits) {
        digit = this._Half();
        value = value << 4 | (uint)digit;
      }

      value += (13 - packing) * 16 + packing - 15;
      return digit < 0 || value > int.MaxValue ? -1 : (int)value;
    }

    /// <summary>Draws the runs and returns what is wrong with them, or <c>null</c>.</summary>
    public string? Unpack(Span<byte> bitmap, BdfFontBox box, bool lit) {
      const string cutOff = "its runs are cut off";
      var stride = box.Stride(1);
      var (x, y, repeat) = (0, 0, 0);
      while (y < box.Height) {
        var first = this._Half();
        if (first is _RepeatMany or _RepeatOnce) {
          if (repeat > 0)
            return "a row is repeated twice over";

          repeat = first == _RepeatOnce ? 1 : this._Half() is var next and >= 0 and < _RepeatMany ? this._Number(next) : -1;
          if (repeat < 0)
            return cutOff;
          if (repeat >= box.Height - y)
            return "a row is repeated beyond its last";

          continue;
        }

        var run = first < 0 ? -1 : this._Number(first);
        if (run < 0)
          return cutOff;

        while (run > 0) {
          if (y >= box.Height)
            return "its runs do not fit into it";

          var part = Math.Min(run, box.Width - x);
          var row = bitmap.Slice(y * stride, stride);
          if (lit)
            BitRow.Fill(row, x, part);

          run -= part;
          x += part;
          if (x < box.Width)
            continue;

          for (; repeat > 0; --repeat)
            row.CopyTo(bitmap.Slice(++y * stride, stride));

          ++y;
          x = 0;
        }

        lit = !lit;
      }

      return null;
    }
  }
}
