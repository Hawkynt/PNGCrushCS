namespace FileFormat.Sai2;

/// <summary>What a layer of a SAI 2 document consists of.</summary>
public enum Sai2LayerKind {
  Raster,

  /// <summary>A folder of layers.</summary>
  Folder,
  Text,

  /// <summary>Filled outlines.</summary>
  Shape,

  /// <summary>Strokes.</summary>
  Linework,
  PerspectiveRuler,
  PerspectiveGrid,

  /// <summary>One that is not known.</summary>
  Unknown
}
