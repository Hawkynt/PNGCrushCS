using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.TextMode;

namespace FileFormat.AnsiArt;

/// <summary>Plays text with codes on a screen that does not grow, and keeps the pictures it shows. See SPEC.md.</summary>
internal sealed class AnsiArtPlayer {

  internal const int DefaultRows = 25;

  /// <summary>The most cells of a screen that is played; a larger one is no screen but a scroll.</summary>
  internal const int MaxScreenCells = 1 << 14;

  /// <summary>The most cells all pictures of a file have together.</summary>
  private const int _MaxCells = 1 << 25;

  private const byte _Null = 0x00;
  private const byte _Bell = 0x07;
  private const byte _Backspace = 0x08;
  private const byte _FormFeed = 0x0C;
  private const byte _EndOfMusic = 0x0E;

  /// <summary>Bytes that are characters in a still picture and do something else, or nothing, while text is played.</summary>
  internal static ReadOnlySpan<byte> Controls => [_Null, _Bell, _Backspace, _FormFeed];

  private static readonly AnsiArtCell _Blank = new(new((byte)' ', AnsiArtStyle.DefaultLetter, 0), default);

  private readonly int _columns;
  private readonly int _rows;
  private readonly bool _nonBlink;
  private readonly AnsiArtCell[][] _screen;
  private readonly AnsiArtStyle _style = new();
  private readonly List<int> _numbers = [];
  private readonly List<AnsiArtPicture> _pictures = [];

  private int _row;
  private int _column;
  private (int Row, int Column) _saved;
  private bool _wraps = true;

  /// <summary>What a whole row was cleared with and is not filled with yet, which happens once something is drawn in it or it is looked at.</summary>
  private readonly AnsiArtCell?[] _clearedWith;

  /// <summary>Cells of each row that are not black.</summary>
  private readonly int[] _visibleInRow;

  /// <summary>Characters drawn since the last picture.</summary>
  private int _drawn;

  /// <summary>Cells of the screen that are not black.</summary>
  private int _visible;

  /// <summary>Whether a cell is another one than at the last picture.</summary>
  private bool _hasChanged = true;

  public AnsiArtPlayer(int columns, int rows, bool nonBlink) {
    (this._columns, this._rows, this._nonBlink) = (columns, rows, nonBlink);
    this._screen = [.. Enumerable.Range(0, rows).Select(_ => new AnsiArtCell[columns])];
    this._clearedWith = [.. Enumerable.Repeat<AnsiArtCell?>(_Blank, rows)];
    this._visibleInRow = new int[rows];
  }

  /// <summary>Characters that took the place of other ones, which a still picture hardly has.</summary>
  public int Replaced { get; private set; }

  /// <summary>How often a code cleared a screen with something on it.</summary>
  public int Cleared { get; private set; }

  /// <summary>Whether a code named a row that the screen does not have.</summary>
  public bool LeftTheScreen { get; private set; }

  /// <summary>The cells as they are now, row by row.</summary>
  public IEnumerable<AnsiArtCell> Cells => Enumerable.Range(0, this._rows).SelectMany(this._Line);

  /// <summary>Plays a text to its end.</summary>
  /// <param name="text">Characters and codes.</param>
  /// <param name="format">Name of the format, for messages.</param>
  /// <returns>The pictures, at least one.</returns>
  public IReadOnlyList<AnsiArtPicture> Play(ReadOnlySpan<byte> text, string format) {
    for (var i = 0; i < text.Length; ++i) {
      this.Step(text, ref i);
      if (this._drawn >= this._columns * this._rows)
        this._Keep();
      if ((long)this._pictures.Count * this._columns * this._rows > _MaxCells)
        throw new InvalidDataException($"{format}: the pictures have more than {_MaxCells} cells.");
    }

    if (this._drawn > 0 || this._pictures.Count == 0)
      this._Keep();
    if (this._pictures.Count == 0)
      this._pictures.Add(this._Picture());

    return this._pictures;
  }

  /// <summary>Plays one character or code.</summary>
  /// <param name="text">Characters and codes.</param>
  /// <param name="at">Where it begins; then its last byte.</param>
  internal void Step(ReadOnlySpan<byte> text, ref int at) {
    switch (text[at]) {
      case _Null or _Bell:
        break;
      case _Backspace:
        this._MoveTo(this._row, this._column - 1);
        break;
      case AnsiArtReader.Tab:
        for (var count = AnsiArtReader.TabWidth - this._column % AnsiArtReader.TabWidth; count > 0; --count)
          this._Put((byte)' ');

        break;
      case AnsiArtReader.LineFeed:
        this._NextRow();
        break;
      case _FormFeed:
        this._Clear();
        break;
      case AnsiArtReader.CarriageReturn:
        this._column = 0;
        break;
      case AnsiArtReader.Escape when at + 1 < text.Length && text[at + 1] == AnsiArtReader.Bracket:
        at += 2;
        if (!_SkipMusic(text, ref at))
          this._Execute(AnsiArtReader.ReadCode(text, ref at, this._numbers, out var isPrivate), isPrivate);

        break;
      default:
        this._Put(text[at]);
        break;
    }
  }

  /// <summary>Passes over notes for the speaker, which are written like a code but are not one.</summary>
  private static bool _SkipMusic(ReadOnlySpan<byte> text, ref int at) {
    if (at >= text.Length || text[at] != (byte)'M')
      return false;

    var length = text[at..].IndexOfAny(_EndOfMusic, AnsiArtReader.Escape);
    if (length < 0 || text[at + length] != _EndOfMusic)
      return false;

    at += length;
    return true;
  }

  private void _Execute(char command, bool isPrivate) {
    int Number(int index) => index < this._numbers.Count ? this._numbers[index] : 0;
    long Count(int index) => Math.Max(1, Number(index));

    if (isPrivate) {
      if (Number(0) == 7 && command is 'h' or 'l')
        this._wraps = command == 'h';

      return;
    }

    switch (command) {
      case 'A': this._MoveTo(this._row - Count(0), this._column); break;
      case 'B': this._MoveTo(this._row + Count(0), this._column); break;
      case 'C': this._MoveTo(this._row, this._column + Count(0)); break;
      case 'D': this._MoveTo(this._row, this._column - Count(0)); break;
      case 'H' or 'f':
        var (row, column) = (Count(0) - 1, Count(1) - 1);
        this.LeftTheScreen |= row >= this._rows;
        if (row == 0 && column == 0 && this._drawn >= this._columns)
          this._Keep();

        this._MoveTo(row, column);
        break;
      case 's': this._saved = (this._row, this._column); break;
      case 'u': this._MoveTo(this._saved.Row, this._saved.Column); break;
      case 'm': this._style.Apply(this._numbers); break;
      case 't': this._style.ApplyTrueColor(this._numbers); break;
      case 'J' when Number(0) == 2:
        if (this._visible > 0)
          ++this.Cleared;

        this._Clear();
        break;
      case 'J' when Number(0) == 0:
        this._Erase(this._row, this._column, this._columns);
        for (var i = this._row + 1; i < this._rows; ++i)
          this._Erase(i, 0, this._columns);

        break;
      case 'J' when Number(0) == 1:
        for (var i = 0; i < this._row; ++i)
          this._Erase(i, 0, this._columns);

        this._Erase(this._row, 0, this._column + 1);
        break;
      case 'K' when Number(0) == 0: this._Erase(this._row, this._column, this._columns); break;
      case 'K' when Number(0) == 1: this._Erase(this._row, 0, this._column + 1); break;
      case 'K' when Number(0) == 2: this._Erase(this._row, 0, this._columns); break;
    }
  }

  private void _MoveTo(long row, long column)
    => (this._row, this._column) = ((int)Math.Clamp(row, 0, this._rows - 1), (int)Math.Clamp(column, 0, this._columns - 1));

  private void _Put(byte character) {
    var cell = this._style.ToCell(character, this._nonBlink);
    ref var place = ref this._Line(this._row)[this._column];
    if (!_IsBlank(place) && place != cell)
      ++this.Replaced;

    this._Set(this._row, ref place, cell);
    ++this._drawn;
    if (this._column + 1 < this._columns)
      ++this._column;
    else if (this._wraps)
      this._NextRow();
  }

  /// <summary>Moves to the start of the next row; after the last one everything moves up.</summary>
  private void _NextRow() {
    this._column = 0;
    if (this._row + 1 < this._rows) {
      ++this._row;
      return;
    }

    if (this._visible == 0)
      return;

    var (top, cleared, visible) = (this._screen[0], this._clearedWith[0], this._visibleInRow[0]);
    Array.Copy(this._screen, 1, this._screen, 0, this._rows - 1);
    Array.Copy(this._clearedWith, 1, this._clearedWith, 0, this._rows - 1);
    Array.Copy(this._visibleInRow, 1, this._visibleInRow, 0, this._rows - 1);
    (this._screen[^1], this._clearedWith[^1], this._visibleInRow[^1]) = (top, cleared, visible);
    this._hasChanged = true;
    this._ClearRow(this._rows - 1, _Blank);
  }

  /// <summary>The cells of a row, filled where it was only noted that they are cleared.</summary>
  private AnsiArtCell[] _Line(int row) {
    var line = this._screen[row];
    if (this._clearedWith[row] is { } cell) {
      line.AsSpan().Fill(cell);
      this._clearedWith[row] = null;
    }

    return line;
  }

  private void _Erase(int row, int from, int to) {
    var cell = this._style.ToCell((byte)' ', this._nonBlink);
    if (from == 0 && to == this._columns)
      this._ClearRow(row, cell);
    else
      foreach (ref var place in this._Line(row).AsSpan(from..to))
        this._Set(row, ref place, cell);
  }

  private void _ClearRow(int row, AnsiArtCell cell) {
    if (this._clearedWith[row] == cell)
      return;

    var visible = _IsBlank(cell) ? 0 : this._columns;
    this._visible += visible - this._visibleInRow[row];
    this._visibleInRow[row] = visible;
    this._clearedWith[row] = cell;
    this._hasChanged = true;
  }

  private void _Set(int row, ref AnsiArtCell place, AnsiArtCell cell) {
    if (place == cell)
      return;

    var change = (_IsBlank(cell) ? 0 : 1) - (_IsBlank(place) ? 0 : 1);
    this._visible += change;
    this._visibleInRow[row] += change;
    this._hasChanged = true;
    place = cell;
  }

  private void _Clear() {
    if (this._visible > 0) {
      if (this._drawn > 0)
        this._Keep();

      for (var i = 0; i < this._rows; ++i)
        this._ClearRow(i, _Blank);
    }

    this._drawn = 0;
    this._MoveTo(0, 0);
  }

  /// <summary>Keeps what is on the screen as a picture, unless it is black or the last one still.</summary>
  private void _Keep() {
    this._drawn = 0;
    if (this._visible == 0 || !this._hasChanged)
      return;

    this._hasChanged = false;

    var picture = this._Picture();
    if (this._pictures is [.., var last] && picture.ShowsTheSame(last))
      return;

    this._pictures.Add(picture);
  }

  private AnsiArtPicture _Picture() => AnsiArtPicture.Of([.. this.Cells]);

  private static bool _IsBlank(AnsiArtCell cell) => cell is { Text: { CodePoint: (byte)' ' or 0, Background: 0, Blink: false }, Colors.Ground: null };
}
