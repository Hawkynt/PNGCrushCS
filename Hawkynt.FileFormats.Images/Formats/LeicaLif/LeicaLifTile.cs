namespace FileFormat.LeicaLif;

/// <summary>Where the stage was for a tile of a mosaic, or for a position of an experiment with several.</summary>
/// <param name="FieldX">The column of the tile.</param>
/// <param name="FieldY">The row of the tile.</param>
/// <param name="X">The position of the stage in metres.</param>
/// <param name="Y">The position of the stage in metres.</param>
/// <param name="Z">The position of the stage in metres.</param>
public sealed record LeicaLifTile(int FieldX, int FieldY, double X, double Y, double Z);
