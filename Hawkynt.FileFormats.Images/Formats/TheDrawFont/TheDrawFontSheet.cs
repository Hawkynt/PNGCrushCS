using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;
using FileFormat.TextMode;

namespace FileFormat.TheDrawFont;

/// <summary>Draws the letters of a font side by side, and cuts a font out of such a picture.</summary>
internal static class TheDrawFontSheet {

  /// <summary>How many letters there are to a row.</summary>
  public const int LettersPerRow = 16;

  /// <summary>The largest letter that is written, as TheDraw makes them.</summary>
  public const int MaxColumns = 30;
  public const int MaxRows = 12;

  /// <summary>Rows of letters of which every cell belongs to a character.</summary>
  public const int FullRows = TheDrawFont.CharacterCount / LettersPerRow;

  private const int _CellWidth = 8;
  private const int _CellHeight = 16;

  private const byte _FullBlock = 0xDB;

  private static readonly TextCell _Nothing = new(TheDrawFont.Blank, TheDrawFont.NoColor, 0);

  private static ReadOnlySpan<byte> _SheetName => "Sheet"u8;

  /// <summary>How the letters are laid out: how many to a row, how many rows, and the text columns and rows of each.</summary>
  public static (int Across, int Down, int Columns, int Rows) Layout(TheDrawFont font) {
    var (used, columns, rows) = (1, 1, 1);
    for (var i = 0; i < font.Offsets.Length; ++i) {
      if (font.Offsets[i] == TheDrawFont.NoLetter)
        continue;

      var size = font.Measure(i);
      (used, columns, rows) = (i + 1, Math.Max(columns, size.Columns), Math.Max(rows, size.Rows));
    }

    return (Math.Min(used, LettersPerRow), (used + LettersPerRow - 1) / LettersPerRow, columns, rows);
  }

  /// <summary>The size of the picture in pixels.</summary>
  public static (int Width, int Height) SizeOf(TheDrawFont font) {
    var (across, down, columns, rows) = Layout(font);
    return (across * columns * _CellWidth, down * rows * _CellHeight);
  }

  /// <summary>Draws the sheet of a font.</summary>
  public static RawImage Draw(TheDrawFont font, ImageMetadata? metadata) {
    var (across, down, columns, rows) = Layout(font);
    var width = across * columns;
    var cells = new byte[width * down * rows * 2];
    for (var i = 0; i < cells.Length; i += 2)
      (cells[i], cells[i + 1]) = (TheDrawFont.Blank, TheDrawFont.NoColor);

    for (var i = 0; i < Math.Min(font.Offsets.Length, across * down); ++i)
      foreach (var (column, row, character, attribute) in font.CellsOf(i)) {
        var at = ((i / LettersPerRow * rows + row) * width + i % LettersPerRow * columns + column) * 2;
        (cells[at], cells[at + 1]) = (character, attribute);
      }

    return TextScreenPainter.Paint(
      cells, width, BitmapFontEmbedded.IbmVga8x16.GlyphData, _CellHeight, (byte[])TextPalette.DefaultEga.Clone(), nonBlink: false, metadata: metadata);
  }

  /// <summary>Cuts a font out of a picture that is a sheet of letters.</summary>
  public static TheDrawFont Cut(RawImage image) {
    var cells = _Fit(image, []);
    var width = image.Width / _CellWidth;
    var (across, down) = _Divide(cells, width);
    var (columns, rows) = (width / across, cells.Length / width / down);

    var isBlock = _IsWithoutColor(cells);
    if (_HasFalseSign(cells, columns, isBlock)) {
      cells = _Fit(image, [TheDrawFont.BelowBaseLine]);
      isBlock = _IsWithoutColor(cells);
    }

    var offsets = new ushort[TheDrawFont.CharacterCount];
    Array.Fill(offsets, TheDrawFont.NoLetter);
    List<byte> letters = [];
    for (var i = 0; i < Math.Min(across * down, offsets.Length); ++i) {
      var (lines, widest) = _CutLetter(cells, (i / LettersPerRow * rows * across + i % LettersPerRow) * columns, width, columns, rows, isBlock);

      // The first letter and those of the last row are there even if they are blank: they keep the size of the sheet.
      if (lines.Count == 0 && i > 0 && i < (down - 1) * LettersPerRow)
        continue;

      offsets[i] = checked((ushort)letters.Count);
      letters.Add((byte)(i == 0 ? columns : Math.Max(widest, 1)));
      letters.Add((byte)rows);
      for (var row = 0; row < lines.Count; ++row) {
        if (row > 0)
          letters.Add(TheDrawFont.NextRow);

        letters.AddRange(lines[row]);
      }

      letters.Add(TheDrawFont.EndOfLetter);
    }

    var name = new byte[TheDrawFont.NameSize];
    _SheetName.CopyTo(name);
    return new() {
      NameLength = (byte)_SheetName.Length,
      NameField = name,
      Type = isBlock ? TheDrawFontType.Block : TheDrawFontType.Color,
      Spacing = 1,
      Offsets = offsets,
      Letters = [.. letters],
    };
  }

  /// <summary>The rows of a letter without the blanks at their ends and without blank rows at its foot, and the columns the widest takes.</summary>
  private static (List<byte[]> Lines, int Widest) _CutLetter(TextCell[] cells, int corner, int width, int columns, int rows, bool isBlock) {
    List<byte[]> lines = [];
    var widest = 0;
    for (var row = 0; row < rows; ++row) {
      var line = cells.AsSpan(corner + row * width, columns);
      var length = line.Length;
      while (length > 0 && _IsBlank(line[length - 1]))
        --length;

      // Without the blank behind it, an & would be the sign for a row below the base line.
      if (isBlock && length > 0 && length < columns && line[length - 1].CodePoint == TheDrawFont.BelowBaseLine)
        ++length;

      widest = Math.Max(widest, length);
      List<byte> bytes = [];
      foreach (var cell in line[..length]) {
        bytes.Add(cell.CodePoint);
        if (!isBlock)
          bytes.Add(cell.AttributeByte);
      }

      lines.Add([.. bytes]);
    }

    while (lines is [.., { Length: 0 }])
      lines.RemoveAt(lines.Count - 1);

    return (lines, widest);
  }

  /// <summary>How many letters stand side by side and one below the other.</summary>
  private static (int Across, int Down) _Divide(TextCell[] cells, int width) {
    var height = cells.Length / width;
    if (width % LettersPerRow != 0 || width / LettersPerRow > MaxColumns) {
      var across = Enumerable.Range(1, LettersPerRow - 1).FirstOrDefault(n => width % n == 0 && width / n <= MaxColumns);
      return across > 0 && height <= MaxRows ? (across, 1) : throw _WrongSize();
    }

    // Most fonts have letters up to ~ or up to Z.
    foreach (var down in (ReadOnlySpan<int>)[FullRows + 1, 4, 5, 3, 2, 1])
      if (height % down == 0 && height / down <= MaxRows && (down <= FullRows || _EndsBlank(cells, width, height / down)))
        return (LettersPerRow, down);

    throw _WrongSize();
  }

  /// <summary>Whether the two cells behind ~ are black.</summary>
  private static bool _EndsBlank(TextCell[] cells, int width, int rows) {
    var unused = width / LettersPerRow * ((FullRows + 1) * LettersPerRow - TheDrawFont.CharacterCount);
    for (var end = cells.Length; end > cells.Length - rows * width; end -= width)
      if (cells.AsSpan(end - unused, unused).ContainsAnyExcept(_Nothing))
        return false;

    return true;
  }

  /// <summary>Whether an &amp; would be taken for the sign of a row below the base line.</summary>
  private static bool _HasFalseSign(TextCell[] cells, int columns, bool isBlock) {
    for (var i = 0; i < cells.Length; ++i)
      if (cells[i].CodePoint == TheDrawFont.BelowBaseLine && (isBlock ? i % columns == columns - 1 : cells[i].AttributeByte is TheDrawFont.NextRow or TheDrawFont.EndOfLetter))
        return true;

    return false;
  }

  private static TextCell[] _Fit(RawImage image, ReadOnlySpan<byte> unwanted) {
    if (image.Width < _CellWidth || image.Height < _CellHeight || image.Width % _CellWidth != 0 || image.Height % _CellHeight != 0
        || image.Width > LettersPerRow * MaxColumns * _CellWidth || image.Height > (FullRows + 1) * MaxRows * _CellHeight)
      throw _WrongSize();

    byte[] missing = [TheDrawFont.EndOfLetter, TheDrawFont.NextRow, 0xFF, .. unwanted];
    var cells = TextScreenQuantizer.FromRgb24(
      image.ToRgb24(), image.Width, image.Height, image.Width / _CellWidth, image.Height / _CellHeight,
      BitmapFontEmbedded.IbmVga8x16, TextPalette.DefaultEga, groundColors: 8,
      missing: missing,
      reluctant: [.. Enumerable.Range(0x01, 0x1F).Select(static c => (byte)c), .. VgaTextFont.DifferentElsewhere]).Cells;

    foreach (ref var cell in cells.AsSpan())
      if (_IsBlank(cell))
        cell = _Nothing;
      else if (cell.CodePoint == TheDrawFont.Blank)
        cell = new(_FullBlock, cell.Background, 0);
      else if (cell.Foreground == 0 && _InverseOf(cell.CodePoint, missing) is { } inverse)
        cell = new(inverse, cell.Background, 0);

    return cells;
  }

  /// <summary>The character that is lit where another one is not, so that it needs no coloured ground, which fonts without colour do not have.</summary>
  private static byte? _InverseOf(byte character, ReadOnlySpan<byte> missing) {
    ReadOnlySpan<byte> font = BitmapFontEmbedded.IbmVga8x16.GlyphData;
    var glyph = font.Slice(character * _CellHeight, _CellHeight);
    for (var other = 0; other <= byte.MaxValue; ++other) {
      var row = 0;
      while (row < _CellHeight && (font[other * _CellHeight + row] ^ glyph[row]) == 0xFF)
        ++row;

      if (row == _CellHeight && !missing.Contains((byte)other))
        return (byte)other;
    }

    return null;
  }

  private static bool _IsWithoutColor(TextCell[] cells) => cells.All(static cell => cell.AttributeByte == TheDrawFont.NoColor);

  private static bool _IsBlank(TextCell cell) => cell is { CodePoint: TheDrawFont.Blank, Background: 0 };

  private static ArgumentException _WrongSize() => new(
    $"{TheDrawFontFile.FormatName}: the picture is no sheet of letters. It has to be {LettersPerRow} letters wide and 1 to {FullRows} high, "
    + $"or a single row of fewer, each of the same size up to {MaxColumns}x{MaxRows} characters of {_CellWidth}x{_CellHeight} pixels.");
}
