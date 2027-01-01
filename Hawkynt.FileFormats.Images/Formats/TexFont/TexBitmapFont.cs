using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.BdfFont;
using FileFormat.Core;
using FileFormat.PcScreenFont;

namespace FileFormat.TexFont;

/// <summary>A bitmap font of TeX: what packed (PK) and generic (GF) font files both hold.</summary>
public sealed record TexBitmapFont {

  /// <summary>Bitmaps and sheets up to this many bytes are drawn however short the file is.</summary>
  private const int _AlwaysAllowed = 1 << 20;

  /// <summary>Beyond that, how many bytes of sheet one byte of the file may ask for.</summary>
  /// <remarks>Of 161 fonts the most any asks for is 815, by one for 9600 dots to the inch.</remarks>
  private const int _MaximumExpansion = 1024;

  /// <summary>The design size of a font made from a picture, in points.</summary>
  private const int _SheetPoints = 10;

  /// <summary>The note at the start of the file, usually which program wrote it and when; a byte a character.</summary>
  public string Comment { get; init; } = "";

  /// <summary>The size the font is meant for, in points times 2^20.</summary>
  public int DesignSize { get; init; }

  /// <summary>The checksum the font's measures (TFM) carry as well; 0 matches any.</summary>
  public int Checksum { get; init; }

  /// <summary>Pixels to the point (1/72.27 inch) across, times 2^16.</summary>
  public int HorizontalPixelsPerPoint { get; init; }

  /// <summary>Pixels to the point down, times 2^16.</summary>
  public int VerticalPixelsPerPoint { get; init; }

  /// <summary>The glyphs in stored order.</summary>
  public IReadOnlyList<TexFontGlyph> Glyphs { get; init; } = [];

  /// <summary>The commands for other programs behind the last glyph.</summary>
  public IReadOnlyList<TexFontSpecial> Specials { get; init; } = [];

  /// <summary>The box of one cell of the sheet: the smallest all glyphs fit in.</summary>
  public BdfFontBox Cell => CellOf(this.Glyphs.Select(glyph => glyph.Box));

  internal static BdfFontBox CellOf(IEnumerable<BdfFontBox> boxes) => boxes.Aggregate(default(BdfFontBox), BdfFontFile.Union);

  /// <summary>How many bytes of bitmap a file of this length may ask for.</summary>
  internal static long Budget(int length) => Math.Max(_AlwaysAllowed, (long)length * _MaximumExpansion);

  /// <summary>Refuses glyphs whose sheet is out of all proportion to the file.</summary>
  internal static void CheckSheet(IReadOnlyCollection<BdfFontBox> boxes, int length) {
    var (width, height) = SheetOf(boxes);
    if ((long)width * height / 8 > Budget(length))
      throw new InvalidDataException($"{boxes.Count} glyphs on a sheet of {width}x{height} are more than {length} bytes can describe.");
  }

  /// <summary>How large the sheet of these glyphs is.</summary>
  internal static (int Width, int Height) SheetOf(IReadOnlyCollection<BdfFontBox> boxes) {
    try {
      var cell = CellOf(boxes);
      return PcScreenFontHeader.Sheet(cell.Width, cell.Height, boxes.Count);
    } catch (OverflowException) {
      throw new InvalidDataException("The glyphs make a sheet too large to draw.");
    }
  }

  /// <summary>What the headers of the glyphs say of the picture, or <c>null</c> if it cannot be drawn.</summary>
  internal static ImageInfo? InfoOf(IReadOnlyCollection<BdfFontBox> boxes, int length, string compression) {
    CheckSheet(boxes, length);
    var (width, height) = SheetOf(boxes);
    return width == 0 || height == 0 ? null : new ImageInfo(width, height, 1, "Indexed", compression);
  }

  /// <summary>Draws the glyph sheet, sixteen to a row in stored order, white on black.</summary>
  internal RawImage Draw() => BdfFontFile.ToRawImage(new() {
    Glyphs = [.. this.Glyphs.Select(glyph => new BdfFontGlyph { Box = glyph.Box, Bitmap = glyph.Bitmap })],
  });

  /// <summary>Cuts a font out of a glyph sheet, with the cells the PSF writer finds.</summary>
  /// <remarks>
  /// Glyphs lose the blank space around them, as the format wants it. Where no glyph reaches an edge of the
  /// cell, the first keeps all of its cell, so that the sheet drawn from the font is the picture again.
  /// </remarks>
  internal static TexBitmapFont Cut(RawImage image) {
    var sheet = PcScreenFontFile.FromRawImage(image);
    var (width, height, bytes) = (sheet.GlyphWidth, sheet.GlyphHeight, sheet.BytesPerGlyph);
    // No TFM width reaches sixteen times the design size, so a glyph wider than that makes the design larger.
    var size = Math.Max(height, (width + 14) / 15);
    var resolution = (long)size * 65536 / _SheetPoints;
    if (width > short.MaxValue || resolution > int.MaxValue)
      throw new ArgumentException($"TeX has no measures for glyphs of {width}x{height}.", nameof(image));

    var cell = new BdfFontBox(width, height, 0, 0);
    var glyphs = new TexFontGlyph[sheet.GlyphCount];
    for (var i = 0; i < glyphs.Length; ++i)
      glyphs[i] = new() {
        Code = i,
        TfmWidth = (int)(((long)width << 20) / size),
        AdvanceX = width << 16,
        Box = cell,
        Bitmap = sheet.GlyphData.AsSpan(i * bytes, bytes).ToArray(),
      };

    var first = glyphs[0];
    for (var i = 0; i < glyphs.Length; ++i)
      glyphs[i] = glyphs[i].Trim();

    if (CellOf(glyphs.Select(glyph => glyph.Box)) != cell)
      glyphs[0] = first;

    return new() {
      DesignSize = _SheetPoints << 20,
      HorizontalPixelsPerPoint = (int)resolution,
      VerticalPixelsPerPoint = (int)resolution,
      Glyphs = glyphs,
    };
  }
}

/// <summary>One glyph.</summary>
public sealed record TexFontGlyph {

  /// <summary>Which character this is. Codes that differ by a multiple of 256 share their measures.</summary>
  public int Code { get; init; }

  /// <summary>The width TeX sets the character with, as a part of the design size times 2^20.</summary>
  public int TfmWidth { get; init; }

  /// <summary>How far the glyph moves the pen to the right, in pixels times 2^16.</summary>
  public int AdvanceX { get; init; }

  /// <summary>How far the glyph moves the pen up, in pixels times 2^16; 0 for TeX.</summary>
  public int AdvanceY { get; init; }

  /// <summary>How large the bitmap is and where it lies.</summary>
  public BdfFontBox Box { get; init; } = Blank;

  /// <summary>The bitmap, top row first, each row starting on a fresh byte, leftmost pixel in the top bit.</summary>
  public byte[] Bitmap { get; init; } = [];

  /// <summary>The commands for other programs in front of the glyph.</summary>
  public IReadOnlyList<TexFontSpecial> Specials { get; init; } = [];

  /// <summary>The box of a glyph without pixels.</summary>
  internal static BdfFontBox Blank => new(0, 0, 0, 1);

  /// <summary>The row number of the top row, counted up from the baseline.</summary>
  internal int Top => this.Box.Y + this.Box.Height - 1;

  /// <summary>The same glyph without blank rows and columns around it.</summary>
  internal TexFontGlyph Trim() {
    var (left, top, right, bottom) = (int.MaxValue, -1, 0, 0);
    for (var y = 0; y < this.Box.Height; ++y) {
      var start = BitRow.NextChange(this.Row(y), 0, this.Box.Width, false);
      if (start == this.Box.Width)
        continue;

      top = top < 0 ? y : top;
      bottom = y + 1;
      left = Math.Min(left, start);
      for (var x = start; x < this.Box.Width; x = BitRow.NextChange(this.Row(y), x, this.Box.Width, false)) {
        x = BitRow.NextChange(this.Row(y), x, this.Box.Width, true);
        right = Math.Max(right, x);
      }
    }

    if (top < 0)
      return this with { Box = Blank, Bitmap = [] };

    var box = new BdfFontBox(right - left, bottom - top, this.Box.X + left, this.Box.Y + this.Box.Height - bottom);
    if (box == this.Box)
      return this;

    var stride = box.Stride(1);
    var bitmap = new byte[stride * box.Height];
    for (var y = 0; y < box.Height; ++y) {
      var source = this.Row(top + y);
      var target = bitmap.AsSpan(y * stride, stride);
      for (var x = BitRow.NextChange(source, left, right, false); x < right;) {
        var end = BitRow.NextChange(source, x, right, true);
        BitRow.Fill(target, x - left, end - x);
        x = BitRow.NextChange(source, end, right, false);
      }
    }

    return this with { Box = box, Bitmap = bitmap };
  }

  /// <summary>Refuses a glyph no file can hold.</summary>
  internal void Check() {
    var box = this.Box;
    if (box.Width < 0 || box.Height < 0 || box.X == int.MinValue || (long)box.X + box.Width > int.MaxValue || (long)box.Y + box.Height - 1 is < int.MinValue or > int.MaxValue)
      throw new ArgumentException($"Character {this.Code} cannot have a box of {box}.");
    if (!box.IsEmpty && this.Bitmap.Length < ((long)box.Width + 7) / 8 * box.Height)
      throw new ArgumentException($"The bitmap of character {this.Code} is shorter than {box.Width}x{box.Height} pixels.");
  }

  internal ReadOnlySpan<byte> Row(int y) => this.Bitmap.AsSpan(y * this.Box.Stride(1), this.Box.Stride(1));
}

/// <summary>A command other programs put into a font, which TeX passes over: a text, or a number that belongs to the text before.</summary>
/// <param name="Text">The text, a byte a character, or <c>null</c> for a number.</param>
/// <param name="Number">The number, mostly times 2^16.</param>
public readonly record struct TexFontSpecial(string? Text, int Number = 0);
