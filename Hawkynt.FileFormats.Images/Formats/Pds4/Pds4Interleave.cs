namespace FileFormat.Pds4;

/// <summary>In which order the axes of an array with bands are written.</summary>
public enum Pds4Interleave {
  /// <summary>One band after the other.</summary>
  BandSequential,
  /// <summary>The rows of all bands, one after the other.</summary>
  LineInterleaved,
  /// <summary>All bands of a pixel side by side.</summary>
  SampleInterleaved,
}
