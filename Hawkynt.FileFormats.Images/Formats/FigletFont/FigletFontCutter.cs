using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.TextMode;

namespace FileFormat.FigletFont;

/// <summary>Cuts a font out of a picture that is a sheet of letters.</summary>
internal static class FigletFontCutter {

  /// <summary>The largest letter that is written. FIGlet takes 255 bytes a line, and a character has up to three.</summary>
  public const int MaxColumns = 80;
  public const int MaxRows = 50;

  /// <summary>Rows of letters in which every cell belongs to a letter all fonts have; of one row more only the first cells do.</summary>
  public const int FullRows = FigletLetter.RequiredCount / FigletFontSheet.LettersPerRow;

  private const int _Dots = UnsciiFont.CellWidth * UnsciiFont.CellHeight;
  private const char _Blank = ' ';
  private const char _FullBlock = '█';

  /// <summary>A character and its colours, ground in the high four bits.</summary>
  private readonly record struct Cell(Rune Character, byte Attribute) {

    /// <summary>Whether nothing is seen of it.</summary>
    public bool IsBlank => this.Character.Value == _Blank && this.Attribute >> 4 == 0;
  }

  private static readonly Cell _nothing = new(new(_Blank), FigletLetter.NoColor);

  /// <summary>The character for every pattern of dots. Where some look alike, ASCII comes first, then code page 437.</summary>
  private static readonly Lazy<Dictionary<UInt128, Rune>> _characters = new(static () => {
    Dictionary<UInt128, Rune> result = [];
    foreach (var (character, dots) in UnsciiFont.OneCellWide.Where(static g => !Rune.IsControl(g.Character) && Rune.GetUnicodeCategory(g.Character) is not (UnicodeCategory.Format or UnicodeCategory.NonSpacingMark) && UnsciiFont.ColumnsOf(g.Character) == 1).OrderBy(static g => _RankOf(g.Character)).ThenBy(static g => g.Character))
      result.TryAdd(_PatternOf(dots), character);

    return result;
  });

  /// <summary>The characters that stand in for patterns no character has.</summary>
  private static readonly Lazy<(UInt128 Pattern, Rune Character)[]> _common = new(static () => [
    .. _characters.Value.Where(static c => _RankOf(c.Value) < 2 || c.Value.Value is >= 0x2580 and <= 0x259F).Select(static c => (c.Key, c.Value)),
  ]);

  private static int _RankOf(Rune character) => character.IsAscii ? 0 : character.IsBmp && Array.IndexOf(Cp437.ToUnicode, (char)character.Value) >= 0 ? 1 : 2;

  public static FigletFontFile Cut(RawImage image) {
    var cells = _Fit(image);
    var width = image.Width / UnsciiFont.CellWidth;
    var (across, down) = _Divide(cells, width);
    var (columns, rows) = (width / across, cells.Length / width / down);
    var letters = new Cell[FigletLetter.RequiredCount][];
    for (var i = 0; i < letters.Length; ++i)
      letters[i] = i < across * down ? _CutLetter(cells, i, width, columns, rows) : [];

    // The sheet keeps its size: the blank is as wide as the widest letter if that is needed, and the last row of letters is there.
    var hasWidest = letters.Any(l => l.Length == columns * rows);
    letters[0] = letters[0].Length > 0 ? letters[0] : _Blanks((hasWidest ? (columns + 1) / 2 : columns) * rows);
    if (!hasWidest && letters[0].Length < columns * rows)
      letters[0] = _Widen(letters[0], columns, rows);
    var last = down == 1 ? across - 1 : (down - 1) * across;
    if (letters.Skip(last).All(static l => l.Length == 0))
      letters[last] = _Blanks(rows);

    var hardBlank = letters.Any(static l => l.Any(static c => c.Character.Value == '$')) ? '\u007F' : '$';
    var written = letters.Select((cells, index) => _ToLetter(cells, index, rows, hardBlank)).ToArray();
    var comments = image.Metadata?.TextEntries.Where(static e => e.Keyword == FigletFontFile.CommentKey).SelectMany(static e => e.Text.ReplaceLineEndings("\n").Split('\n')).ToArray() ?? [];
    var isColored = letters.Any(static l => l.Any(static c => c.Attribute != FigletLetter.NoColor));
    var longest = written.Max(static l => l.Lines.Max(static line => line.Length));
    return new() {
      Header = FigletHeader.Parse(string.Create(
        CultureInfo.InvariantCulture,
        $"{(isColored ? "tlf2a" : "flf2a")}{hardBlank} {rows} {rows} {longest} -1 {comments.Length} 0 0 0")),
      Comments = comments,
      Letters = written,
    };
  }

  private static Cell[] _Blanks(int count) => [.. Enumerable.Repeat(_nothing, count)];

  private static Cell[] _Widen(Cell[] letter, int columns, int rows) {
    var result = _Blanks(columns * rows);
    var old = letter.Length / rows;
    for (var row = 0; row < rows; ++row)
      letter.AsSpan(row * old, old).CopyTo(result.AsSpan(row * columns));

    return result;
  }

  /// <summary>The cells of a letter without the blank columns at its right; none if all are blank.</summary>
  private static Cell[] _CutLetter(Cell[] cells, int index, int width, int columns, int rows) {
    var across = width / columns;
    var corner = (index / across * rows * across + index % across) * columns;
    var used = columns;
    while (used > 0 && Enumerable.Range(0, rows).All(row => cells[corner + row * width + used - 1].IsBlank))
      --used;

    var result = new Cell[used * rows];
    for (var row = 0; row < rows; ++row)
      cells.AsSpan(corner + row * width, used).CopyTo(result.AsSpan(row * used));

    return result;
  }

  private static FigletLetter _ToLetter(Cell[] cells, int index, int rows, char hardBlank) {
    var columns = cells.Length / rows;
    var isBlank = cells.All(static c => c.IsBlank);
    var text = new string[rows];
    for (var row = 0; row < rows; ++row)
      text[row] = _ToText(cells.AsSpan(row * columns, columns), isBlank ? hardBlank : _Blank);

    // TOIlet drops the sign at the end of a line wherever else it stands there. DEL is a sign no picture gives.
    var end = "@#%&!*+=\u007F".First(c => !text.Any(line => line.Contains(c)));
    return new() {
      Code = FigletLetter.RequiredCode(index),
      Lines = [.. text.Select((line, row) => line + end + (row == rows - 1 ? end : ""))],
    };
  }

  private static string _ToText(ReadOnlySpan<Cell> cells, char blank) {
    var result = new StringBuilder();
    var attribute = FigletLetter.NoColor;
    foreach (var cell in cells) {
      if (cell.Attribute != attribute) {
        attribute = cell.Attribute;
        result.Append("\u001B[0");
        if ((attribute & 0x0F) != FigletLetter.NoColor)
          result.Append(';').Append(_AnsiOf(attribute & 0x0F) + 30);
        if (attribute >> 4 != 0)
          result.Append(';').Append(_AnsiOf(attribute >> 4) + 40);
        result.Append('m');
      }

      result.Append(cell.Character.Value == _Blank ? new(blank) : cell.Character);
    }

    return attribute == FigletLetter.NoColor ? result.ToString() : result.Append("\u001B[0m").ToString();
  }

  /// <summary>The number ANSI has for a colour of the VGA; bright ones are 60 above.</summary>
  private static int _AnsiOf(int color) => ((color & 1) << 2 | color & 2 | (color & 4) >> 2) + (color >> 3) * 60;

  /// <summary>How many letters stand side by side and one below the other.</summary>
  private static (int Across, int Down) _Divide(Cell[] cells, int width) {
    var height = cells.Length / width;
    if (width % FigletFontSheet.LettersPerRow != 0) {
      var across = Enumerable.Range(1, FigletFontSheet.LettersPerRow - 1).FirstOrDefault(n => width % n == 0 && width / n <= MaxColumns);
      return across > 0 && height <= MaxRows ? (across, 1) : throw _WrongSize();
    }

    bool Fits(int down) => height % down == 0 && height / down <= MaxRows;

    // Most sheets have the letters up to ß or up to ~.
    for (var down = FullRows + 1; down > 0; --down)
      if (Fits(down) && (down <= FullRows || _EndsBlank(cells, width, height / down)))
        return (FigletFontSheet.LettersPerRow, down);

    throw _WrongSize();
  }

  /// <summary>Whether nothing stands behind ß, and something before it in the last row.</summary>
  private static bool _EndsBlank(Cell[] cells, int width, int rows) {
    var used = width / FigletFontSheet.LettersPerRow * (FigletLetter.RequiredCount % FigletFontSheet.LettersPerRow);
    var last = Enumerable.Range(cells.Length / width - rows, rows).Select(row => cells.AsMemory(row * width, width)).ToArray();
    return last.All(row => row.Span[used..].IndexOfAnyExcept(_nothing) < 0) && last.Any(row => row.Span[..used].IndexOfAnyExcept(_nothing) >= 0);
  }

  private static Cell[] _Fit(RawImage image) {
    const int cellWidth = UnsciiFont.CellWidth;
    const int cellHeight = UnsciiFont.CellHeight;
    if (image.Width < cellWidth || image.Height < cellHeight || image.Width % cellWidth != 0 || image.Height % cellHeight != 0
        || image.Width > FigletFontSheet.LettersPerRow * MaxColumns * cellWidth || image.Height > (FullRows + 1) * MaxRows * cellHeight)
      throw _WrongSize();

    var colors = ColorQuantizer.MapToPalette(image.ToBgra32(), image.Width * image.Height, TextPalette.DefaultEga).Indices;
    var columns = image.Width / cellWidth;
    var cells = new Cell[columns * (image.Height / cellHeight)];
    Dictionary<UInt128, Rune> known = [];
    Span<int> counts = stackalloc int[TextPalette.ColorCount];
    for (var i = 0; i < cells.Length; ++i) {
      var corner = i / columns * cellHeight * image.Width + i % columns * cellWidth;
      int At(int dot) => colors[corner + dot / cellWidth * image.Width + dot % cellWidth];

      counts.Clear();
      for (var dot = 0; dot < _Dots; ++dot)
        ++counts[At(dot)];

      var (ground, letter) = _ChoosePair(counts);
      var pattern = UInt128.Zero;
      for (var dot = 0; dot < _Dots; ++dot)
        pattern = pattern << 1 | (_IsNearer(At(dot), letter, ground) ? UInt128.One : UInt128.Zero);

      cells[i] = _ToCell(pattern, ground, letter, known);
    }

    return cells;
  }

  private static Cell _ToCell(UInt128 pattern, int ground, int letter, Dictionary<UInt128, Rune> known) {
    if (pattern == UInt128.Zero)
      return ground == 0 ? _nothing : new(new(_FullBlock), (byte)ground);

    if (_characters.Value.TryGetValue(pattern, out var character))
      return new(character, (byte)(ground << 4 | letter));

    // A picture without colours stays one, FIGlet knows none.
    if ((ground, letter) != (0, FigletLetter.NoColor) && _characters.Value.TryGetValue(~pattern, out character))
      return new(character, (byte)(letter << 4 | ground));

    if (!known.TryGetValue(pattern, out character))
      known[pattern] = character = _common.Value.MinBy(c => UInt128.PopCount(c.Pattern ^ pattern)).Character;

    return character.Value == _Blank && ground == 0 ? _nothing : new(character, (byte)(ground << 4 | letter));
  }

  /// <summary>The two colours that leave the least error; black is always the ground, otherwise the more frequent one.</summary>
  private static (int Ground, int Letter) _ChoosePair(ReadOnlySpan<int> counts) {
    var (ground, letter) = (0, (int)FigletLetter.NoColor);
    var least = long.MaxValue;
    for (var a = 0; a < counts.Length; ++a)
      for (var b = a + 1; b < counts.Length && counts[a] > 0; ++b) {
        if (counts[b] == 0)
          continue;

        var error = 0L;
        for (var color = 0; color < counts.Length; ++color)
          error += (long)counts[color] * Math.Min(_Distance(color, a), _Distance(color, b));
        if (error < least)
          (least, ground, letter) = (error, a, b);
      }

    if (least == long.MaxValue) {
      ground = counts.IndexOfAnyExcept(0);
      return (ground, ground == FigletLetter.NoColor ? 0 : FigletLetter.NoColor);
    }

    return ground == 0 || counts[ground] >= counts[letter] ? (ground, letter) : (letter, ground);
  }

  private static bool _IsNearer(int color, int letter, int ground) => _Distance(color, letter) < _Distance(color, ground);

  private static int _Distance(int a, int b) {
    var result = 0;
    for (var channel = 0; channel < 3; ++channel) {
      var difference = TextPalette.DefaultEga[a * 3 + channel] - TextPalette.DefaultEga[b * 3 + channel];
      result += difference * difference;
    }

    return result;
  }

  private static UInt128 _PatternOf(byte[] dots) => dots.Aggregate(UInt128.Zero, static (pattern, row) => pattern << UnsciiFont.CellWidth | row);

  private static ArgumentException _WrongSize() => new(
    $"{FigletFontFile.FormatName}: the picture is no sheet of letters. It has to be {FigletFontSheet.LettersPerRow} letters wide and 1 to {FullRows} high, "
    + $"or a single row of fewer, each of the same size up to {MaxColumns}x{MaxRows} characters of {UnsciiFont.CellWidth}x{UnsciiFont.CellHeight} pixels.");
}
