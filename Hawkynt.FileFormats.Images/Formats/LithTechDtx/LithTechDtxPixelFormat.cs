namespace FileFormat.LithTechDtx;

/// <summary>The engine's <c>BPPIdent</c>: how a version -5 texture stores its pixels.</summary>
public enum LithTechDtxPixelFormat : byte {
  /// <summary>8-bit palettized; a version -5 file storing 0 means <see cref="Bgra32"/>, as the engine reads it.</summary>
  Palettized8 = 0,

  /// <summary>8-bit RGB; refused, no sample or description of its layout.</summary>
  Rgb8 = 1,

  /// <summary>16-bit; refused, the file does not say which 16-bit layout.</summary>
  Rgb16 = 2,

  /// <summary>32-bit, stored blue, green, red, alpha.</summary>
  Bgra32 = 3,

  /// <summary>S3TC DXT1 blocks.</summary>
  Dxt1 = 4,

  /// <summary>S3TC DXT3 blocks.</summary>
  Dxt3 = 5,

  /// <summary>S3TC DXT5 blocks.</summary>
  Dxt5 = 6,

  /// <summary>8-bit indices with a 32-bit palette in a section after the mip-maps (PlayStation 2 releases).</summary>
  Palettized32 = 7,

  /// <summary>24-bit; refused, no sample.</summary>
  Rgb24 = 8,
}
