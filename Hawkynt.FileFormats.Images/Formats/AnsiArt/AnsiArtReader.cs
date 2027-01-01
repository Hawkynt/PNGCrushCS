using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.TextMode;

namespace FileFormat.AnsiArt;

/// <summary>Reads ANSI art: text in code page 437 with codes for colours and the cursor. See SPEC.md.</summary>
public static class AnsiArtReader {

  internal const byte Escape = 0x1B;
  internal const byte Bracket = (byte)'[';
  internal const byte Tab = 0x09;
  internal const byte LineFeed = 0x0A;
  internal const byte CarriageReturn = 0x0D;
  internal const byte EndOfFile = 0x1A;

  internal const int TabWidth = 8;

  /// <summary>Rows of characters that have to take the place of others before a file that does not say so is an animation.</summary>
  private const int _MinReplacedRows = 2;

  /// <summary>The colours of the codes in the order of the EGA, which is its own inverse.</summary>
  internal static ReadOnlySpan<byte> ColorOrder => [0, 4, 2, 6, 1, 5, 3, 7];

  public static AnsiArtFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("ANSI art file not found.", file.FullName);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static AnsiArtFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static AnsiArtFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static AnsiArtFile FromSpan(ReadOnlySpan<byte> data) {
    var sauce = SauceRecord.Detach(data, out var content);
    var end = content.IndexOf(EndOfFile);
    var text = end < 0 ? content : content[..end];
    return Play(text, sauce) ?? FromText(text, sauce, AnsiArtFile.Name);
  }

  /// <summary>Plays an animation.</summary>
  /// <returns>Its pictures, or null where the text is a still picture.</returns>
  internal static AnsiArtFile? Play(ReadOnlySpan<byte> text, SauceRecord? sauce) {
    var isDeclared = sauce is { DataType: SauceRecord.CharacterDataType, FileType: AnsiArtFile.SauceAnimationType };
    if (!isDeclared && sauce is { DataType: SauceRecord.CharacterDataType })
      return null;

    var columns = SauceRecord.ColumnsOfText(sauce, AnsiArtFile.Name);
    var rows = isDeclared && sauce!.TInfo2 > 0 ? sauce.TInfo2 : AnsiArtPlayer.DefaultRows;
    if (columns * rows > AnsiArtPlayer.MaxScreenCells)
      return null;

    AnsiArtPlayer player = new(columns, rows, sauce?.Flags.HasFlag(SauceFlags.NonBlink) == true);
    var pictures = player.Play(text, AnsiArtFile.Name);
    if (!isDeclared && (pictures.Count < 2 || player.LeftTheScreen || player.Cleared == 0 && player.Replaced < _MinReplacedRows * columns))
      return null;

    return new() {
      ColumnCount = columns,
      RowCount = rows,
      Cells = pictures[0].Cells,
      TrueColors = pictures[0].TrueColors,
      Pictures = pictures,
      Sauce = sauce,
    };
  }

  /// <summary>Reads the text before the end-of-file byte.</summary>
  /// <param name="text">Characters and codes.</param>
  /// <param name="sauce">The record that stood behind it, or null.</param>
  /// <param name="format">Name of the format, for messages.</param>
  internal static AnsiArtFile FromText(ReadOnlySpan<byte> text, SauceRecord? sauce, string format) {
    var columns = SauceRecord.ColumnsOfText(sauce, format);
    var canvas = _Draw(text, columns, sauce?.Flags.HasFlag(SauceFlags.NonBlink) == true, format);

    AnsiArtCell blank = new(new((byte)' ', AnsiArtStyle.DefaultLetter, 0), default);
    var cells = canvas.IsEmpty ? [.. Enumerable.Repeat(blank, columns)] : canvas.ToCells(blank);
    var hasTrueColors = cells.Any(static c => c.Colors != default);
    if (hasTrueColors && cells.Length > TextScreenPainter.MaxTrueColorCells)
      throw new InvalidDataException($"{format}: {cells.Length} cells are more than the {TextScreenPainter.MaxTrueColorCells} that are drawn in 24 bits.");

    return new() {
      ColumnCount = columns,
      RowCount = cells.Length / columns,
      Cells = [.. cells.Select(static c => c.Text)],
      TrueColors = hasTrueColors ? [.. cells.Select(static c => c.Colors)] : null,
      Sauce = sauce,
    };
  }

  private static TextCanvas<AnsiArtCell> _Draw(ReadOnlySpan<byte> text, int columns, bool nonBlink, string format) {
    TextCanvas<AnsiArtCell> canvas = new(columns, TextScreenPainter.MaxCells, format);
    AnsiArtStyle style = new();
    (int Row, int Column) saved = default;
    List<int> numbers = [];
    for (var i = 0; i < text.Length; ++i)
      switch (text[i]) {
        case CarriageReturn:
          canvas.MoveTo((uint)canvas.Row, 0);
          break;
        case LineFeed:
          canvas.NextRow();
          break;
        case Tab:
          canvas.Advance(TabWidth - canvas.Column % TabWidth);
          break;
        case Escape when i + 1 < text.Length && text[i + 1] == Bracket:
          i += 2;
          var command = ReadCode(text, ref i, numbers, out var isPrivate);
          if (isPrivate)
            break;

          if (command == 'm')
            style.Apply(numbers);
          else if (command == 't')
            style.ApplyTrueColor(numbers);
          else
            _Execute(command, numbers, canvas, ref saved, columns, style.ToCell((byte)' ', nonBlink));

          break;
        default:
          canvas.Put(style.ToCell(text[i], nonBlink));
          break;
      }

    return canvas;
  }

  /// <summary>Reads a code from behind its bracket and stops at its last byte.</summary>
  /// <param name="text">Characters and codes.</param>
  /// <param name="at">Where the code goes on behind the bracket; then its last byte.</param>
  /// <param name="numbers">Takes the numbers, at least one.</param>
  /// <param name="isPrivate">Whether the code has other bytes than numbers in it, so that it means something else.</param>
  /// <returns>The last byte; 0, which does nothing, where the code is cut off or broken.</returns>
  internal static char ReadCode(ReadOnlySpan<byte> text, ref int at, List<int> numbers, out bool isPrivate) {
    numbers.Clear();
    numbers.Add(0);
    isPrivate = false;
    for (; at < text.Length; ++at)
      switch (text[at]) {
        case >= (byte)'0' and <= (byte)'9':
          numbers[^1] = (int)Math.Min(int.MaxValue, numbers[^1] * 10L + text[at] - '0');
          break;
        case (byte)';':
          numbers.Add(0);
          break;
        case >= 0x20 and <= 0x3F:
          isPrivate = true;
          break;
        case >= 0x40 and <= 0x7E:
          return (char)text[at];
        default:
          // Not part of a code: it stands for itself.
          --at;
          return '\0';
      }

    return '\0';
  }

  private static void _Execute(char command, List<int> numbers, TextCanvas<AnsiArtCell> canvas, ref (int Row, int Column) saved, int columns, AnsiArtCell blank) {
    long Count(int index) => index < numbers.Count ? Math.Max(1, numbers[index]) : 1;
    void MoveTo(long row, long column) => canvas.MoveTo((uint)Math.Max(0, row), (uint)Math.Clamp(column, 0, columns - 1));

    switch (command) {
      case 'A': MoveTo(canvas.Row - Count(0), canvas.Column); break;
      case 'B': MoveTo(canvas.Row + Count(0), canvas.Column); break;
      case 'C': MoveTo(canvas.Row, canvas.Column + Count(0)); break;
      case 'D': MoveTo(canvas.Row, canvas.Column - Count(0)); break;
      case 'H' or 'f': MoveTo(Count(0) - 1, Count(1) - 1); break;
      case 's': saved = (canvas.Row, canvas.Column); break;
      case 'u': MoveTo(saved.Row, saved.Column); break;
      case 'J' when numbers[0] == 2: canvas.Clear(); break;
      case 'K' when numbers[0] == 0: canvas.FillRow(blank); break;
    }
  }
}
