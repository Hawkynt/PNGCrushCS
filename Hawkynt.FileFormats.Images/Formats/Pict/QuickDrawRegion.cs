using System.Collections.Generic;
using System.IO;

namespace FileFormat.Pict;

/// <summary>A region of QuickDraw: a rectangle, or the rows where its outline turns on or off.</summary>
internal sealed class QuickDrawRegion {

  private const int _END = 0x7FFF;

  /// <summary>From each of these rows on, the columns where the inside starts and ends; empty for a rectangle.</summary>
  private readonly List<(int Top, int[] Columns)> _bands = [];

  public QuickDrawRect Bounds { get; private init; }

  public static QuickDrawRegion ReadFrom(ref QuickDrawReader reader) {
    var size = reader.U16();
    if (size < 10)
      throw new InvalidDataException($"A QuickDraw region of {size} bytes is too short.");

    var bounds = reader.Rect();
    var result = new QuickDrawRegion { Bounds = bounds };
    var words = new QuickDrawReader(reader.Take(size - 10));
    var inside = new SortedSet<int>();
    while (words.Remaining >= 2) {
      var row = words.I16();
      if (row == _END)
        break;

      for (var column = words.I16(); column != _END; column = words.I16())
        if (!inside.Remove(column))
          inside.Add(column);

      result._bands.Add((row, [.. inside]));
    }

    return result;
  }

  /// <summary>Whether everything within a rectangle is inside.</summary>
  public bool Covers(QuickDrawRect area) => this._bands.Count == 0 && this.Bounds.Contains(area);

  /// <summary>Tells for each column of a row, starting at <paramref name="left"/>, whether it is inside.</summary>
  public void Row(int row, int left, bool[] inside) {
    if (this._bands.Count == 0) {
      for (var i = 0; i < inside.Length; ++i)
        inside[i] = row >= this.Bounds.Top && row < this.Bounds.Bottom && left + i >= this.Bounds.Left && left + i < this.Bounds.Right;

      return;
    }

    int[] columns = [];
    foreach (var (top, turns) in this._bands) {
      if (top > row)
        break;

      columns = turns;
    }

    var (next, isInside) = (0, false);
    for (var i = 0; i < inside.Length; ++i) {
      for (; next < columns.Length && columns[next] <= left + i; ++next)
        isInside = !isInside;

      inside[i] = isInside;
    }
  }
}
