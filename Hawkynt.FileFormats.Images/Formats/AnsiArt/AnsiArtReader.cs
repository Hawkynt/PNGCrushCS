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
    return FromText(end < 0 ? content : content[..end], sauce, AnsiArtFile.Name);
  }

  /// <summary>Reads the text before the end-of-file byte.</summary>
  /// <param name="text">Characters and codes.</param>
  /// <param name="sauce">The record that stood behind it, or null.</param>
  /// <param name="format">Name of the format, for messages.</param>
  internal static AnsiArtFile FromText(ReadOnlySpan<byte> text, SauceRecord? sauce, string format) {
    var columns = SauceRecord.ColumnsOfText(sauce, format);
    var canvas = _Draw(text, columns, sauce?.Flags.HasFlag(SauceFlags.NonBlink) == true, format);

    Cell blank = new(new((byte)' ', Style.DefaultLetter, 0), default);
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

  private static TextCanvas<Cell> _Draw(ReadOnlySpan<byte> text, int columns, bool nonBlink, string format) {
    TextCanvas<Cell> canvas = new(columns, TextScreenPainter.MaxCells, format);
    Style style = new();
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
          var command = _ReadCode(text, ref i, numbers);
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
  /// <returns>The last byte; 0, which does nothing, where the code is private, cut off or broken.</returns>
  private static char _ReadCode(ReadOnlySpan<byte> text, ref int at, List<int> numbers) {
    numbers.Clear();
    numbers.Add(0);
    var isKnown = true;
    for (; at < text.Length; ++at)
      switch (text[at]) {
        case >= (byte)'0' and <= (byte)'9':
          numbers[^1] = (int)Math.Min(int.MaxValue, numbers[^1] * 10L + text[at] - '0');
          break;
        case (byte)';':
          numbers.Add(0);
          break;
        case >= 0x20 and <= 0x3F:
          isKnown = false;
          break;
        case >= 0x40 and <= 0x7E:
          return isKnown ? (char)text[at] : '\0';
        default:
          // Not part of a code: it stands for itself.
          --at;
          return '\0';
      }

    return '\0';
  }

  private static void _Execute(char command, List<int> numbers, TextCanvas<Cell> canvas, ref (int Row, int Column) saved, int columns, Cell blank) {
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

  /// <summary>A cell and the colours it has instead of those of the EGA.</summary>
  private readonly record struct Cell(TextCell Text, AnsiArtColors Colors);

  /// <summary>How the next character looks.</summary>
  private sealed class Style {

    public const byte DefaultLetter = 7;

    private byte _letter;
    private byte _ground;
    private bool _bright;
    private bool _blinks;
    private bool _swapped;
    private AnsiArtColors _colors;

    public Style() => this._Reset();

    private void _Reset() {
      (this._letter, this._ground) = (DefaultLetter, 0);
      this._bright = this._blinks = this._swapped = false;
      this._colors = default;
    }

    public Cell ToCell(byte character, bool nonBlink) {
      var (letter, ground, colors) = this._swapped
        ? (this._ground, this._letter, new(this._colors.Ground, this._colors.Letter))
        : (this._letter, this._ground, this._colors);
      return new(new(
        character,
        (byte)(this._bright ? letter | 8 : letter),
        (byte)(this._blinks && nonBlink ? ground | 8 : ground),
        this._blinks && !nonBlink), colors);
    }

    public void Apply(List<int> numbers) {
      foreach (var number in numbers)
        switch (number) {
          case 0:
            this._Reset();
            break;
          case 1:
            this._bright = true;
            this._colors = this._colors with { Letter = null };
            break;
          case 2 or 22:
            this._bright = false;
            break;
          case 5:
            this._blinks = true;
            this._colors = this._colors with { Ground = null };
            break;
          case 25:
            this._blinks = false;
            break;
          case 7:
            this._swapped = true;
            break;
          case 27:
            this._swapped = false;
            break;
          case (>= 30 and <= 37) or 39:
            this._letter = number == 39 ? DefaultLetter : ColorOrder[number - 30];
            this._colors = this._colors with { Letter = null };
            break;
          case (>= 40 and <= 47) or 49:
            this._ground = number == 49 ? (byte)0 : ColorOrder[number - 40];
            this._colors = this._colors with { Ground = null };
            break;
        }
    }

    public void ApplyTrueColor(List<int> numbers) {
      if (numbers is not [0 or 1, >= 0 and <= 255, >= 0 and <= 255, >= 0 and <= 255])
        return;

      CellColor color = new((byte)numbers[1], (byte)numbers[2], (byte)numbers[3]);
      this._colors = numbers[0] == 0 ? this._colors with { Ground = color } : this._colors with { Letter = color };
    }
  }
}
