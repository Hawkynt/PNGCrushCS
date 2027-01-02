namespace FileFormat.Heightfield;

/// <summary>Where the points of a Leveller heightfield lie.</summary>
/// <param name="X">The first column, in units of the coordinate system.</param>
/// <param name="Y">The first row.</param>
/// <param name="StepX">From a column to the next.</param>
/// <param name="StepY">From a row to the next.</param>
public readonly record struct LevellerPlacement(double X, double Y, double StepX, double StepY);
