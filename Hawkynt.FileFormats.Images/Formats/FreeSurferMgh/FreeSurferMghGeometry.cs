using System.Numerics;

namespace FileFormat.FreeSurferMgh;

/// <summary>Where a volume's voxels lie in the scanner, in millimetres to the right, to the front and upwards (RAS).</summary>
/// <param name="Spacing">How far apart voxels are along a row, from row to row, and from slice to slice.</param>
/// <param name="Column">The direction a row runs in.</param>
/// <param name="Row">The direction from one row to the next.</param>
/// <param name="Slice">The direction from one slice to the next.</param>
/// <param name="Center">Where the middle of the volume lies.</param>
public readonly record struct FreeSurferMghGeometry(Vector3 Spacing, Vector3 Column, Vector3 Row, Vector3 Slice, Vector3 Center) {

  /// <summary>What FreeSurfer takes a volume to be that does not say: coronal slices a millimetre apart, seen from behind.</summary>
  public static FreeSurferMghGeometry Coronal { get; } = new(Vector3.One, new(-1, 0, 0), new(0, 0, -1), new(0, 1, 0), Vector3.Zero);

  /// <summary>The matrix that takes a voxel's column, row and slice to its place, for a volume of this size.</summary>
  /// <returns>Three rows of four numbers; the fourth, 0 0 0 1, is left out.</returns>
  public double[,] VoxelToRas(int width, int height, int depth) {
    var result = new double[3, 4];
    for (var axis = 0; axis < 3; ++axis) {
      result[axis, 0] = (double)this.Column[axis] * this.Spacing.X;
      result[axis, 1] = (double)this.Row[axis] * this.Spacing.Y;
      result[axis, 2] = (double)this.Slice[axis] * this.Spacing.Z;
      result[axis, 3] = this.Center[axis] - (result[axis, 0] * width + result[axis, 1] * height + result[axis, 2] * depth) / 2;
    }

    return result;
  }
}

/// <summary>How a volume was scanned, as the footer behind the voxels states it.</summary>
/// <param name="RepetitionTime">TR in milliseconds.</param>
/// <param name="FlipAngle">The flip angle in radians.</param>
/// <param name="EchoTime">TE in milliseconds.</param>
/// <param name="InversionTime">TI in milliseconds.</param>
/// <param name="FieldOfView">The largest side of the volume in millimetres.</param>
public readonly record struct FreeSurferMghScanParameters(float RepetitionTime, float FlipAngle, float EchoTime, float InversionTime, float FieldOfView);
