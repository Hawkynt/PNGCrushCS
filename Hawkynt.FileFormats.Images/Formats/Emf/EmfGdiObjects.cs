using System;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

/// <summary>A pen of the plain records.</summary>
/// <param name="Line">The line.</param>
/// <param name="Brush">What it is painted with.</param>
/// <param name="IsCosmetic">Whether its width is in pixels and no transform changes it.</param>
/// <param name="FillsGaps">Whether the gaps between dashes get the background colour where that is on.</param>
internal sealed record EmfGdiPen(EmfPen Line, EmfGdiBrush Brush, bool IsCosmetic, bool FillsGaps) {

  /// <summary>The pen that draws nothing.</summary>
  public static EmfGdiPen None { get; } = Plain(default) with { Brush = EmfGdiBrush.None };

  /// <summary>A line one pixel wide.</summary>
  public static EmfGdiPen Plain(Rgba32 colour) => new(new() { Width = 1, StartCap = EmfLineCap.Round, EndCap = EmfLineCap.Round, Join = EmfLineJoin.Round }, EmfGdiBrush.Solid(colour), true, false);

  public static EmfGdiPen Read(ref EmfCursor data) {
    var style = data.U32();
    var width = Math.Abs((double)data.I32());
    data.Skip(4);
    var colour = data.ColorRef();
    var kind = style & 0xF;
    if (kind == 5)
      return None;

    // Only a line of one pixel can be dashed here; a wider one is drawn whole, whatever it says.
    var isThin = width <= 1;
    var line = new EmfPen { Width = isThin ? 1 : width, StartCap = EmfLineCap.Round, EndCap = EmfLineCap.Round, Join = EmfLineJoin.Round, IsInset = kind == 6 && !isThin };
    return isThin && _CosmeticDashes(kind) is { Length: > 0 } dashes
      ? new(line with { StartCap = EmfLineCap.Flat, EndCap = EmfLineCap.Flat, Dashes = dashes }, EmfGdiBrush.Solid(colour), true, true)
      : new(line, EmfGdiBrush.Solid(colour), isThin && width == 0, false);
  }

  public static EmfGdiPen ReadExtended(ref EmfCursor data, ReadOnlySpan<byte> record) {
    var (header, headerSize, bits, bitsSize) = (data.U32(), data.I32(), data.U32(), data.I32());
    var style = data.U32();
    var width = (double)data.U32();
    var brushStyle = data.U32();
    var colour = data.ColorRef();
    var hatch = data.U32();
    var entries = new double[data.Count(4)];
    for (var i = 0; i < entries.Length; ++i)
      entries[i] = data.U32();

    var kind = style & 0xF;
    if (kind == 5)
      return None;

    var brush = brushStyle switch {
      0 => EmfGdiBrush.Solid(colour),
      1 => EmfGdiBrush.None,
      2 => EmfGdiBrush.Hatched(hatch, colour),
      3 or 5 or 6 when headerSize > 0 => EmfGdiBrush.Pattern(EmfBitmaps.Decode(EmfGdiPlayer.Part(record, header, headerSize), EmfGdiPlayer.Part(record, bits, bitsSize)), false),
      _ => EmfGdiBrush.Solid(colour)
    };
    var isGeometric = (style & 0xF0000) == 0x10000;
    if (!isGeometric)
      return new(new() { Width = Math.Max(1, width), Join = EmfLineJoin.Bevel, Dashes = kind == 7 ? entries : _CosmeticDashes(kind) }, brush, true, false);

    var cap = (style & 0xF00) switch { 0x100 => EmfLineCap.Square, 0x200 => EmfLineCap.Flat, _ => EmfLineCap.Round };
    for (var i = 0; i < entries.Length; ++i)
      entries[i] /= Math.Max(1, width);

    return new(new() {
      Width = width,
      StartCap = cap,
      EndCap = cap,
      DashCap = cap == EmfLineCap.Round ? cap : EmfLineCap.Flat,
      Join = (style & 0xF000) switch { 0x1000 => EmfLineJoin.Bevel, 0x2000 => EmfLineJoin.Miter, _ => EmfLineJoin.Round },
      Dashes = kind switch { 1 => [3, 1], 2 => [1, 1], 3 => [3, 1, 1, 1], 4 => [3, 1, 1, 1, 1, 1], 7 => entries, _ => [] },
      IsInset = kind == 6
    }, brush, false, false);
  }

  private static double[] _CosmeticDashes(uint kind) => kind switch {
    1 => [18, 6],
    2 => [3, 3],
    3 => [9, 6, 3, 6],
    4 => [9, 3, 3, 3, 3, 3],
    8 => [1, 1],
    _ => []
  };
}

/// <summary>A brush of the plain records.</summary>
/// <param name="Colour">The colour, or that of the lines of a hatch.</param>
/// <param name="Hatch">The number of the hatch, or nothing.</param>
/// <param name="Tile">The picture it repeats, or nothing.</param>
/// <param name="IsTwoColour">Whether the picture's black and white stand for the colours of text and background.</param>
/// <param name="IsNone">Whether it paints nothing.</param>
internal sealed record EmfGdiBrush(Rgba32 Colour, int? Hatch, RawImage? Tile, bool IsTwoColour, bool IsNone) {

  public static EmfGdiBrush None { get; } = new(default, null, null, false, true);
  public static EmfGdiBrush Solid(Rgba32 colour) => new(colour, null, null, false, false);
  public static EmfGdiBrush Hatched(uint style, Rgba32 colour) => style < 6 ? new(colour, (int)style, null, false, false) : Solid(colour);
  public static EmfGdiBrush Pattern(RawImage tile, bool isTwoColour) => new(default, null, tile, isTwoColour, false);

  public static EmfGdiBrush Read(ref EmfCursor data) {
    var style = data.U32();
    var colour = data.ColorRef();
    var hatch = data.U32();
    return style switch { 1 => None, 2 => Hatched(hatch, colour), _ => Solid(colour) };
  }
}

/// <summary>A font of the plain records.</summary>
/// <param name="Height">The height of a line, or below nought that of an em.</param>
/// <param name="Width">The mean width of a letter, or nought for what suits the height.</param>
/// <param name="Escapement">How far the line of text is turned, in tenths of a degree against the clock.</param>
/// <param name="Orientation">How far each letter is turned.</param>
/// <param name="Weight">How bold it is, from 100 to 900.</param>
/// <param name="CharSet">Which characters the codes of text in bytes mean.</param>
/// <param name="Kind">What is said about the family beyond its name.</param>
internal sealed record EmfGdiFont(double Height, double Width, double Escapement, double Orientation, int Weight, bool Italic, bool Underline, bool StrikeOut, byte CharSet, byte Kind, string Family) {

  public static EmfGdiFont Default { get; } = new(16, 0, 0, 0, 400, false, false, false, 0, 0x20, "");

  public static EmfGdiFont Read(ref EmfCursor data) {
    var (height, width, escapement, orientation, weight) = (data.I32(), data.I32(), data.I32(), data.I32(), data.I32());
    var (italic, underline, strikeOut, charSet) = (data.U8() != 0, data.U8() != 0, data.U8() != 0, data.U8());
    data.Skip(3);
    var kind = data.U8();
    var name = data.Text(Math.Min(32, data.Remaining / 2));
    var end = name.IndexOf('\0');
    return new(height, Math.Abs((double)width), escapement, orientation, weight, italic, underline, strikeOut, charSet, kind, (end < 0 ? name : name[..end]).TrimStart('@'));
  }

  public EmfFace Face(EmfFaces faces) => faces.Find(this.Family, this.Weight >= 600, this.Italic, this.Kind);

  /// <summary>The text that bytes stand for in this font.</summary>
  public string Decode(ReadOnlySpan<byte> bytes) {
    if (this.CharSet == 2)
      return Encoding.Latin1.GetString(bytes);

    var page = this.CharSet switch {
      77 => 10000, 128 => 932, 129 => 949, 130 => 1361, 134 => 936, 136 => 950, 161 => 1253, 162 => 1254, 163 => 1258,
      177 => 1255, 178 => 1256, 186 => 1257, 204 => 1251, 222 => 874, 238 => 1250, 255 => 437, _ => 1252
    };
    return CodePagesEncodingProvider.Instance.GetEncoding(page)!.GetString(bytes);
  }
}

/// <summary>A table of colours.</summary>
internal sealed class EmfGdiPalette(Rgba32[] colours) {

  private const int _MaximumEntries = 65536;

  public Rgba32[] Colours { get; private set; } = colours;

  public static EmfGdiPalette Read(ref EmfCursor data) {
    data.Skip(2);
    var colours = new Rgba32[data.U16()];
    _Entries(ref data, colours);
    return new(colours);
  }

  public void Set(ref EmfCursor data) {
    var (first, count) = (data.U32(), data.U32());
    if (first + (ulong)count > (ulong)this.Colours.Length)
      throw new InvalidDataException($"A palette of {this.Colours.Length} colours is given {count} from {first} on.");

    _Entries(ref data, this.Colours.AsSpan((int)first, (int)count));
  }

  public void Resize(uint count) {
    if (count > _MaximumEntries)
      throw new InvalidDataException($"A palette is to have {count} colours.");

    var colours = this.Colours;
    Array.Resize(ref colours, (int)count);
    this.Colours = colours;
  }

  private static void _Entries(ref EmfCursor data, Span<Rgba32> target) {
    foreach (ref var colour in target)
      colour = data.ColorRef();
  }
}
