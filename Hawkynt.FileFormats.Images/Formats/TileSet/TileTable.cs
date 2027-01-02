using System.Collections.Generic;

namespace FileFormat.TileSet;

/// <summary>One map or coverage of a GeoPackage.</summary>
public sealed class TileTable {

  internal TileTable() { }

  /// <summary>The name of the table.</summary>
  public required string Name { get; init; }

  /// <summary>The name for people.</summary>
  public string? Identifier { get; init; }

  /// <summary>What the map shows.</summary>
  public string? Description { get; init; }

  /// <summary>The coordinate system the places are in.</summary>
  public required TileReferenceSystem ReferenceSystem { get; init; }

  /// <summary>The left edge of the grid of tiles, in the units of the coordinate system.</summary>
  public double MinimumX { get; init; }

  /// <summary>The upper edge of the grid of tiles, in the units of the coordinate system.</summary>
  public double MaximumY { get; init; }

  /// <summary>The levels that have tiles, the finest first.</summary>
  public required IReadOnlyList<TileLevel> Levels { get; init; }

  /// <summary>Whether the samples are measurements, such as heights, and no colours.</summary>
  public bool IsCoverage { get; init; }

  /// <summary>The width and height of a pixel of each of the <see cref="Levels"/>, in the units of the coordinate system.</summary>
  public required IReadOnlyList<(double Width, double Height)> PixelSizes { get; init; }
}

/// <summary>A coordinate system of a GeoPackage.</summary>
/// <param name="Id">Its number in the file; -1 and 0 stand for an undefined Cartesian and an undefined geographic one.</param>
/// <param name="Name">Its name.</param>
/// <param name="Organization">Who gave it its <paramref name="Code"/>, such as EPSG.</param>
/// <param name="Code">Its number there.</param>
/// <param name="Definition">Its definition as well-known text.</param>
public sealed record TileReferenceSystem(int Id, string Name, string Organization, int Code, string Definition) {

  /// <summary>The undefined Cartesian system, in which pictures without a place are written.</summary>
  public static TileReferenceSystem Undefined { get; } = new(-1, "Undefined Cartesian SRS", "NONE", -1, "undefined");
}
