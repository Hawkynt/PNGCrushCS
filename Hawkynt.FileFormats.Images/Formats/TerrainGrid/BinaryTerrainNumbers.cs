namespace FileFormat.TerrainGrid;

/// <summary>How a binary terrain file stores its numbers.</summary>
public enum BinaryTerrainNumbers {

  /// <summary>Signed whole numbers of 16 bits.</summary>
  Int16,

  /// <summary>Signed whole numbers of 32 bits.</summary>
  Int32,

  /// <summary>Floating-point numbers of single precision.</summary>
  Single,
}
