namespace FileFormat.JpegXs;

/// <summary>The decorrelation between components (Cpih).</summary>
internal enum JpegXsColorTransform {
  /// <summary>Every component stands for itself.</summary>
  None = 0,
  /// <summary>The reversible transform of R, G, B to luma and two colour differences.</summary>
  Reversible = 1,
  /// <summary>Star-Tetrix, for the four planes of a Bayer mosaic.</summary>
  StarTetrix = 3,
}
