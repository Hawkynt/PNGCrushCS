namespace FileFormat.Crunch;

/// <summary>Which of the two incompatible crunch codecs wrote the level and palette streams.</summary>
/// <remarks>
/// Both write the same header, signature and version; nothing in the file tells them apart. The
/// reader tries the likelier one first and keeps whichever decodes the whole file cleanly. See SPEC.md.
/// </remarks>
public enum CrunchVariant : byte {

  /// <summary>Rich Geldreich's original crunch (Binomial): 2x2-block chunks walked in serpentine order, delta-coded palette indices.</summary>
  Binomial = 0,

  /// <summary>Unity's fork: per-block endpoint references in raster order, XOR-coded selector palettes, ETC formats.</summary>
  Unity = 1,
}
