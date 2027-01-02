namespace FileFormat.DatumShiftGrid;

/// <summary>How the values of a NOAA .b grid are stored.</summary>
public enum NoaaBGridKind {

  /// <summary>Heights in metres, as whole tenths above or below 3000 m in 16 bits.</summary>
  Heights = -1,

  /// <summary>Whole numbers of 32 bits.</summary>
  Int32 = 0,

  /// <summary>Floating-point numbers of single precision.</summary>
  Single = 1,

  /// <summary>Whole numbers of 16 bits.</summary>
  Int16 = 2,
}
