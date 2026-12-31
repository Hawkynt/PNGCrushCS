using System;
using System.IO;
using FileFormat.AnsiArt;
using FileFormat.TextMode;

namespace FileFormat.Nfo;

/// <summary>Reads NFO and DIZ files: lines of text in code page 437, or ANSI art. See SPEC.md.</summary>
public static class NfoReader {

  private const byte _Blank = (byte)' ';

  public static NfoFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("NFO file not found.", file.FullName);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static NfoFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static NfoFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static NfoFile FromSpan(ReadOnlySpan<byte> data) {
    var sauce = SauceRecord.Detach(data, out var content);
    var end = content.IndexOf(AnsiArtReader.EndOfFile);
    var text = end < 0 ? content : content[..end];
    if (text.IndexOf([AnsiArtReader.Escape, AnsiArtReader.Bracket]) >= 0)
      return new() { Screen = AnsiArtReader.FromText(text, sauce, NfoFile.Name) };

    if (text.IsEmpty)
      return new() { Screen = new() { Cells = [], Sauce = sauce } };

    var columns = ColumnsOf(sauce, _LongestLine(text));
    var cells = _Draw(text, columns);
    return new() { Screen = new() { ColumnCount = columns, RowCount = cells.Length / columns, Cells = cells, Sauce = sauce } };
  }

  /// <summary>The columns of plain text: those SAUCE states, else those of the longest line.</summary>
  internal static int ColumnsOf(SauceRecord? sauce, int longestLine)
    => sauce is { DataType: SauceRecord.CharacterDataType, TInfo1: > 0 }
      ? SauceRecord.ColumnsOfText(sauce, NfoFile.Name)
      : Math.Clamp(longestLine, NfoFile.DefaultColumnCount, SauceRecord.MaxColumns);

  private static int _LongestLine(ReadOnlySpan<byte> text) {
    var longest = 0;
    while (!text.IsEmpty) {
      var length = 0;
      foreach (var character in _TakeLine(ref text))
        length = character == AnsiArtReader.Tab ? _NextStop(length) : length + 1;

      longest = Math.Max(longest, length);
    }

    return longest;
  }

  private static TextCell[] _Draw(ReadOnlySpan<byte> text, int columns) {
    TextCell blank = new(_Blank, NfoFile.LetterColor, 0);
    TextCanvas<TextCell> canvas = new(columns, TextScreenPainter.MaxCells, NfoFile.Name);
    while (!text.IsEmpty) {
      var line = _TakeLine(ref text);

      // An empty line is a row too, also at the end.
      if (line.IsEmpty)
        canvas.Put(blank);

      foreach (var character in line)
        if (character == AnsiArtReader.Tab)
          canvas.Advance(_NextStop(canvas.Column) - canvas.Column);
        else
          canvas.Put(blank with { CodePoint = character });

      // The cursor is on the next row already where the line is just full.
      if (canvas.Column > 0)
        canvas.NextRow();
    }

    return canvas.ToCells(blank);
  }

  private static int _NextStop(int column) => column + AnsiArtReader.TabWidth - column % AnsiArtReader.TabWidth;

  /// <summary>Takes a line and its end off the text.</summary>
  /// <returns>The line without the blanks at its end.</returns>
  private static ReadOnlySpan<byte> _TakeLine(ref ReadOnlySpan<byte> text) {
    var length = text.IndexOfAny(AnsiArtReader.CarriageReturn, AnsiArtReader.LineFeed);
    if (length < 0)
      length = text.Length;

    var line = text[..length];
    var rest = text[length..];
    var returns = rest.IndexOfAnyExcept(AnsiArtReader.CarriageReturn);
    if (returns >= 0 && rest[returns] == AnsiArtReader.LineFeed)
      text = rest[(returns + 1)..];
    else
      text = rest.IsEmpty ? rest : rest[1..];

    return line.TrimEnd([_Blank, AnsiArtReader.Tab]);
  }
}
