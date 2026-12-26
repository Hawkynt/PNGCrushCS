namespace FileFormat.AperioSvs;

/// <summary>What one directory of an Aperio slide holds.</summary>
public enum AperioSvsRole {

  /// <summary>A tiled pyramid level; the first is the full-resolution baseline.</summary>
  Level = 0,

  /// <summary>The stripped overview that follows the baseline.</summary>
  Thumbnail,

  /// <summary>The slide label photograph (NewSubfileType 1).</summary>
  Label,

  /// <summary>The macro photograph of the whole glass slide (NewSubfileType 9).</summary>
  Macro,

  /// <summary>A stripped directory that is none of the above.</summary>
  Other,
}
