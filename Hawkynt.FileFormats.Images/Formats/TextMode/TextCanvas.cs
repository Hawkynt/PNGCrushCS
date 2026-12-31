using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.TextMode;

/// <summary>A text screen that is written to at a cursor and grows downwards.</summary>
/// <param name="columns">Cells in a row.</param>
/// <param name="maxCells">The most cells it may have.</param>
/// <param name="format">Name of the format, for messages.</param>
internal sealed class TextCanvas<TCell>(int columns, int maxCells, string format) where TCell : struct {

  /// <summary>Cells that are always allowed, however few of them were drawn.</summary>
  private const int _SmallScreen = 1 << 16;

  /// <summary>How many cells a larger screen may have for each one that was drawn.</summary>
  private const int _MaxCellsPerDrawn = 64;

  /// <summary>How often each cell may be drawn over, on average.</summary>
  private const int _MaxLayers = 4;

  private readonly List<(int Place, TCell Cell)> _drawn = [];

  /// <summary>Row of the cursor.</summary>
  public int Row { get; private set; }

  /// <summary>Whether nothing was drawn.</summary>
  public bool IsEmpty => this._drawn.Count == 0;

  /// <summary>Column of the cursor, always within the row.</summary>
  public int Column { get; private set; }

  /// <summary>Draws a cell and moves on, into the next row after the last column.</summary>
  public void Put(TCell cell) {
    this._Draw(this.Column, cell);
    this.Advance(1);
  }

  /// <summary>Draws the rest of the row and leaves the cursor where it is.</summary>
  public void FillRow(TCell cell) {
    for (var column = this.Column; column < columns; ++column)
      this._Draw(column, cell);
  }

  private void _Draw(int column, TCell cell) {
    if (this._drawn.Count >= maxCells * _MaxLayers)
      throw new InvalidDataException($"{format}: more than {_MaxLayers} times the {maxCells} cells of the largest screen are drawn.");

    this._drawn.Add((this.Row * columns + column, cell));
  }

  /// <summary>Moves the cursor to the right, at most to the start of the next row.</summary>
  public void Advance(int count) {
    this.Column += count;
    if (this.Column >= columns)
      this.NextRow();
  }

  /// <summary>Moves the cursor to the start of the next row.</summary>
  public void NextRow() => this.MoveTo((uint)this.Row + 1, 0);

  /// <summary>Moves the cursor.</summary>
  public void MoveTo(uint row, uint column) {
    if (column >= columns)
      throw new InvalidDataException($"{format}: column {column} is beyond the {columns} of the screen.");

    // One row more than fits, for the cursor after the last cell.
    if (row > maxCells / columns)
      throw new InvalidDataException($"{format}: row {row} is beyond the {maxCells} cells that are drawn.");

    this.Row = (int)row;
    this.Column = (int)column;
  }

  /// <summary>Forgets everything drawn and starts at the upper left.</summary>
  public void Clear() {
    this._drawn.Clear();
    this.MoveTo(0, 0);
  }

  /// <summary>All cells down to the last row that was drawn to.</summary>
  /// <param name="blank">What stands where nothing was drawn.</param>
  public TCell[] ToCells(TCell blank) {
    var last = -1;
    foreach (var (place, _) in this._drawn)
      last = int.Max(last, place);

    if (last < 0)
      throw new InvalidDataException($"{format}: there is no character in it.");

    var count = (last / columns + 1) * columns;
    if (count > maxCells)
      throw new InvalidDataException($"{format}: {count} cells are more than the {maxCells} that are drawn.");
    if (count > _SmallScreen && count / _MaxCellsPerDrawn > this._drawn.Count)
      throw new InvalidDataException($"{format}: only {this._drawn.Count} of {count} cells are drawn.");

    var cells = new TCell[count];
    cells.AsSpan().Fill(blank);
    foreach (var (place, cell) in this._drawn)
      cells[place] = cell;

    return cells;
  }
}
