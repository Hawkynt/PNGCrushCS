using System.Collections.Generic;

namespace FileFormat.Minc;

/// <summary>A dimension of a volume: a direction in space, time, a frequency, or the parts of a vector.</summary>
/// <param name="Name">What it is called: <c>xspace</c> grows from the patient's left to right, <c>yspace</c> from back to front and <c>zspace</c> from the feet up; others are <c>time</c>, <c>xfrequency</c> and <c>vector_dimension</c>.</param>
/// <param name="Length">How many voxels there are along it.</param>
public sealed record MincDimension(string Name, int Length) {

  internal const string X = "xspace";
  internal const string Y = "yspace";
  internal const string Z = "zspace";

  /// <summary>The dimension along which the parts of a vector lie, mostly red, green and blue.</summary>
  internal const string VECTOR = "vector_dimension";

  /// <summary>The names libminc knows.</summary>
  internal static readonly string[] Known = [X, Y, Z, "time", "tfrequency", "xfrequency", "yfrequency", "zfrequency", VECTOR];

  /// <summary>Where the centre of the first voxel lies along <see cref="DirectionCosines"/>, mostly in millimetres.</summary>
  public double Start { get; init; }

  /// <summary>How far it is from one voxel to the next; below zero where the voxels run against the direction.</summary>
  public double Step { get; init; } = 1;

  /// <summary>The direction in the world, as the file has it; empty for what is not in space.</summary>
  public IReadOnlyList<double> DirectionCosines { get; init; } = _DefaultCosines(Name);

  /// <summary>Where each voxel lies, where their distances differ, or <c>null</c>.</summary>
  public IReadOnlyList<double>? Positions { get; init; }

  /// <summary>What it is measured in, or <c>null</c>.</summary>
  public string? Units { get; init; }

  /// <summary>Which axis of the world it is made for: 0 for x, 1 for y, 2 for z, or -1.</summary>
  internal int WorldAxis => WorldAxisOf(this.Name);

  internal static int WorldAxisOf(string name) => name switch {
    X or "xfrequency" => 0,
    Y or "yfrequency" => 1,
    Z or "zfrequency" => 2,
    _ => -1,
  };

  private static double[] _DefaultCosines(string name) => WorldAxisOf(name) switch {
    0 => [1, 0, 0],
    1 => [0, 1, 0],
    2 => [0, 0, 1],
    _ => [],
  };

  /// <summary>Where a voxel lies along the direction.</summary>
  internal double PositionOf(int index) => this.Positions is { } places && index < places.Count ? places[index] : this.Start + index * this.Step;
}
