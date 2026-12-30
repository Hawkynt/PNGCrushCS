namespace FileFormat.Sai;

/// <summary>What a layer of a SAI document consists of. The numbers are those of the file.</summary>
public enum SaiLayerKind {
  Raster = 3,

  /// <summary>One value a pixel; what the application calls it is not known.</summary>
  SingleChannel4 = 4,

  /// <summary>Strokes, not pixels.</summary>
  Linework = 5,
  Mask = 6,

  /// <summary>One value a pixel; what the application calls it is not known.</summary>
  SingleChannel7 = 7,

  /// <summary>A folder of layers.</summary>
  Set = 8
}
