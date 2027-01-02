using System;
using System.Collections.Generic;

namespace FileFormat.SurferGrid;

/// <summary>Where the outermost nodes of a grid lie.</summary>
/// <param name="MinimumX">X of the first column.</param>
/// <param name="MaximumX">X of the last column.</param>
/// <param name="MinimumY">Y of the lowest row.</param>
/// <param name="MaximumY">Y of the highest row.</param>
public readonly record struct SurferGridBounds(double MinimumX, double MaximumX, double MinimumY, double MaximumY);

/// <summary>What the three grid files of Golden Software's Surfer have in common: a net of nodes with a value each.</summary>
public abstract class SurferGrid {

  /// <summary>The number Surfer writes for a node without data.</summary>
  public const double DefaultBlankValue = 1.70141e38;

  /// <summary>How many columns of nodes the grid has.</summary>
  public int Width { get; init; }

  /// <summary>How many rows of nodes the grid has.</summary>
  public int Height { get; init; }

  /// <summary>X of the first column of nodes.</summary>
  public double MinimumX { get; init; }

  /// <summary>Y of the lowest row of nodes.</summary>
  public double MinimumY { get; init; }

  /// <summary>The smallest value as the file states it, or <c>null</c> to have the writer find it.</summary>
  public double? MinimumZ { get; init; }

  /// <summary>The largest value as the file states it, or <c>null</c> to have the writer find it.</summary>
  public double? MaximumZ { get; init; }

  /// <summary>The values, highest row first.</summary>
  public double[] Values { get; init; } = [];

  /// <summary>Where the outermost nodes lie.</summary>
  public abstract SurferGridBounds Bounds { get; }

  /// <summary>Whether a node of this value holds no data.</summary>
  /// <remarks>
  /// Every number from the blank value up counts, as Golden Software states it for version 1 of the Surfer 7 file.
  /// The sliver below it is for text with the last digit rounded down.
  /// </remarks>
  public virtual bool IsNoData(double value) => double.IsNaN(value) || value >= DefaultBlankValue * (1 - 1e-10);

  /// <summary>What places the grid, by the names it has as text entries of a picture.</summary>
  internal virtual IEnumerable<(string Name, double Value)> Placement {
    get {
      var bounds = this.Bounds;
      yield return ("XMin", bounds.MinimumX);
      yield return ("XMax", bounds.MaximumX);
      yield return ("YMin", bounds.MinimumY);
      yield return ("YMax", bounds.MaximumY);
    }
  }

  /// <summary>The range of the values for the header: as stated, or counted without the nodes that hold no data.</summary>
  internal (double Minimum, double Maximum) ValueRange() {
    if (this.MinimumZ is { } low && this.MaximumZ is { } high)
      return (low, high);

    var minimum = double.PositiveInfinity;
    var maximum = double.NegativeInfinity;
    foreach (var value in this.Values) {
      if (this.IsNoData(value))
        continue;

      minimum = Math.Min(minimum, value);
      maximum = Math.Max(maximum, value);
    }

    return minimum > maximum
      ? (this.MinimumZ ?? DefaultBlankValue, this.MaximumZ ?? DefaultBlankValue)
      : (this.MinimumZ ?? minimum, this.MaximumZ ?? maximum);
  }

  /// <summary>Refuses a grid that cannot be written.</summary>
  internal void CheckWritable() {
    if (this.Width < 1 || this.Height < 1 || (long)this.Width * this.Height != this.Values.Length)
      throw new ArgumentException($"The grid holds {this.Values.Length} values for {this.Width}x{this.Height} nodes.");

    foreach (var (name, value) in this.Placement)
      if (!double.IsFinite(value))
        throw new ArgumentException($"The grid's {name} is not a finite number.");
  }
}
