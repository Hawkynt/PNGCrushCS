using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.TextMode;

namespace FileFormat.FigletFont;

/// <summary>One character on the screen.</summary>
/// <param name="Column">Column within the letter.</param>
/// <param name="Row">Row within the letter.</param>
/// <param name="Character">The character; a blank for a hard blank.</param>
/// <param name="Attribute">Ground in the high four bits, letter in the low ones, in the order of the VGA.</param>
internal readonly record struct FigletCell(int Column, int Row, Rune Character, byte Attribute);

/// <summary>One letter of a font. See SPEC.md.</summary>
public sealed record FigletLetter {

  /// <summary>The letters every font has first: ASCII from the blank on, then the seven German ones.</summary>
  internal const int RequiredCount = AsciiCount + 7;

  internal const int AsciiCount = '~' - ' ' + 1;

  /// <summary>Light grey on black, for what has no colour.</summary>
  internal const byte NoColor = 0x07;

  private const char _Escape = '\u001B';

  private static ReadOnlySpan<char> _German => "ÄÖÜäöüß";

  /// <summary>The colours of ANSI in the order of the VGA.</summary>
  private static ReadOnlySpan<byte> _Colors => [0, 4, 2, 6, 1, 5, 3, 7];

  /// <summary>The character it stands for. Those without one in Unicode may have a negative number.</summary>
  public int Code { get; init; }

  /// <summary>The line before the letter, with its number and mostly its name; null for the letters every font has.</summary>
  public string? Tag { get; init; }

  /// <summary>The lines of the letter with the signs at their ends.</summary>
  public IReadOnlyList<string> Lines { get; init; } = [];

  /// <summary>The rows of the letter without the signs at their ends.</summary>
  public IEnumerable<string> Rows => this.Lines.Select(_WithoutEnd);

  /// <summary>The character of a letter that has no tag.</summary>
  internal static int RequiredCode(int index) => index < AsciiCount ? ' ' + index : _German[index - AsciiCount];

  /// <summary>Drops blanks at the end of a line and then the last character as often as it stands there.</summary>
  private static string _WithoutEnd(string line) {
    var rest = line.AsSpan().TrimEnd(" \t\v\f");
    if (rest.IsEmpty)
      return "";

    var end = rest[^(rest.Length > 1 && char.IsSurrogatePair(rest[^2], rest[^1]) ? 2 : 1)..];
    while (rest.EndsWith(end))
      rest = rest[..^end.Length];

    return rest.ToString();
  }

  /// <summary>What the letter puts on the screen.</summary>
  internal IEnumerable<FigletCell> CellsWith(Rune hardBlank) {
    var pen = new Pen();
    var number = -1;
    foreach (var row in this.Rows) {
      ++number;
      var column = 0;
      for (var at = 0; at < row.Length;) {
        if (row[at] == _Escape) {
          at = pen.Read(row, at);
          continue;
        }

        if (!Rune.TryGetRuneAt(row, at, out var character))
          character = Rune.ReplacementChar;

        at += character.Utf16SequenceLength;
        yield return new(column, number, character == hardBlank ? new(' ') : character, pen.Attribute);
        column += UnsciiFont.ColumnsOf(character);
      }
    }
  }

  /// <summary>Colours as escape sequences set them.</summary>
  private struct Pen() {

    private const int _Unset = -1;

    private int _letter = _Unset;
    private int _ground = _Unset;
    private bool _isBold;
    private bool _isNegative;
    private bool _isConcealed;

    public byte Attribute { get; private set; } = NoColor;

    /// <summary>Reads the sequence that starts at a place of a row and returns the place behind it.</summary>
    public int Read(string row, int start) {
      var end = start + 2;
      while (end < row.Length && row[end] is >= '0' and <= '9' or ';')
        ++end;

      if (end >= row.Length || row[start + 1] != '[' || row[end] != 'm')
        throw new InvalidDataException($"{FigletFontFile.FormatName}: an escape sequence that sets no colours.");

      foreach (var word in row[(start + 2)..end].Split(';'))
        this._Set(word.Length == 0 ? 0 : int.TryParse(word, out var value) ? value : int.MaxValue);

      var letter = this._letter == _Unset ? NoColor : this._letter;
      var ground = this._ground == _Unset ? 0 : this._ground;
      if (this._isNegative)
        (letter, ground) = (ground, letter);
      if (this._isBold)
        letter = this._letter == _Unset && !this._isNegative ? 15 : letter | 8;
      if (this._isConcealed)
        letter = ground;

      this.Attribute = (byte)(ground << 4 | letter);
      return end + 1;
    }

    private void _Set(int value) {
      switch (value) {
        case 0: this = new(); break;
        case 1: this._isBold = true; break;
        case 22: this._isBold = false; break;
        case 7: this._isNegative = true; break;
        case 27: this._isNegative = false; break;
        case 8: this._isConcealed = true; break;
        case 28: this._isConcealed = false; break;
        case >= 30 and <= 37: this._letter = _Colors[value - 30]; break;
        case 39: this._letter = _Unset; break;
        case >= 40 and <= 47: this._ground = _Colors[value - 40]; break;
        case 49: this._ground = _Unset; break;
        case >= 90 and <= 97: this._letter = _Colors[value - 90] | 8; break;
        case >= 100 and <= 107: this._ground = _Colors[value - 100] | 8; break;
        case 38 or 48: throw new InvalidDataException($"{FigletFontFile.FormatName}: colours beyond the 16 of a text screen are not known in fonts.");
      }
    }
  }
}
