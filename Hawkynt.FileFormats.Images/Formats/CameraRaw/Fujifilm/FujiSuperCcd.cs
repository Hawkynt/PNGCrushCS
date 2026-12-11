using System;

namespace FileFormat.CameraRaw;

/// <summary>Turns Fujifilm's 45-degree SuperCCD layout upright.</summary>
internal static class FujiSuperCcd {

  /// <summary>Rotates an interpolated linear RGB picture stored in the diagonal layout.</summary>
  /// <param name="rgb">Three floats per pixel, row-major, in the stored (diagonal) layout.</param>
  /// <param name="width">Stored width.</param>
  /// <param name="height">Stored height.</param>
  /// <param name="layoutWidth">The sensor's <see cref="CameraRawSensor.FujiLayoutWidth"/>.</param>
  internal static (float[] Rgb, int Width, int Height) Rotate(float[] rgb, int width, int height, int layoutWidth)
    => throw new NotSupportedException("SuperCCD layouts are not rendered yet.");

  /// <summary>The size <see cref="Rotate"/> produces for a stored geometry.</summary>
  internal static (int Width, int Height) OutputSize(int width, int height, int layoutWidth)
    => throw new NotSupportedException("SuperCCD layouts are not rendered yet.");
}
