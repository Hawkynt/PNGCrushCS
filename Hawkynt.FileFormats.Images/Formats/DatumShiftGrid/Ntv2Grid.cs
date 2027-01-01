using System;
using System.Collections.Generic;

namespace FileFormat.DatumShiftGrid;

/// <summary>One grid of an NTv2 file: a net of parallels and meridians with four numbers at each crossing.</summary>
/// <remarks>Angles are in the unit the file states. Longitudes are positive to the west, as the file has them.</remarks>
public sealed class Ntv2Grid {

  /// <summary>How many numbers a node has.</summary>
  public const int BandCount = 4;

  /// <summary>Name of the grid, at most eight characters.</summary>
  public string Name { get; init; } = "GRID";

  /// <summary>Name of the coarser grid this one refines, or <c>NONE</c>.</summary>
  public string Parent { get; init; } = "NONE";

  /// <summary>When the grid was made, in any form.</summary>
  public string Created { get; init; } = "";

  /// <summary>When the grid was last changed, in any form.</summary>
  public string Updated { get; init; } = "";

  /// <summary>Latitude of the lowest row.</summary>
  public double South { get; init; }

  /// <summary>Latitude of the highest row.</summary>
  public double North { get; init; }

  /// <summary>Longitude of the last column, positive to the west.</summary>
  public double East { get; init; }

  /// <summary>Longitude of the first column, positive to the west.</summary>
  public double West { get; init; }

  /// <summary>Angle between two rows.</summary>
  public double LatitudeStep { get; init; }

  /// <summary>Angle between two columns.</summary>
  public double LongitudeStep { get; init; }

  /// <summary>
  /// The four numbers of all nodes, highest row first and from west to east: shift of latitude, shift of longitude
  /// (positive to the west), accuracy of the latitude and of the longitude.
  /// </summary>
  public IReadOnlyList<float[]> Bands { get; init; } = [];

  /// <summary>How many columns the limits make.</summary>
  public int Width => _Count(this.East, this.West, this.LongitudeStep);

  /// <summary>How many rows the limits make.</summary>
  public int Height => _Count(this.South, this.North, this.LatitudeStep);

  /// <summary>The nodes from one limit to the other, or 0 where they make no net.</summary>
  private static int _Count(double from, double to, double step) {
    var count = Math.Floor((to - from) / step + 1.5);
    return double.IsFinite(from) && double.IsFinite(to) && double.IsFinite(step) && step > 0 && count is >= 1 and <= int.MaxValue ? (int)count : 0;
  }

  /// <summary>What keeps this grid from being written, or <c>null</c>.</summary>
  internal string? Fault() {
    var nodes = (long)this.Width * this.Height;
    if (nodes == 0)
      return $"The limits of grid {this.Name} make no net.";
    if (this.Bands.Count != BandCount)
      return $"Grid {this.Name} has {this.Bands.Count} numbers for each node instead of {BandCount}.";

    foreach (var band in this.Bands)
      if (band.Length != nodes)
        return $"Grid {this.Name} holds {band.Length} values for {this.Width}x{this.Height} nodes.";

    return null;
  }
}
