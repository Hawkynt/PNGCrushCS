namespace FileFormat.Ecw;

/// <summary>What the bands of an ECW picture mean.</summary>
public enum EcwColourModel : byte {

  /// <summary>Not stated; the bands are shown as they are.</summary>
  Unspecified = 0,

  /// <summary>One band of luminance.</summary>
  Greyscale = 1,

  /// <summary>Luminance and two colour differences, as in JPEG.</summary>
  YCbCr = 2,

  /// <summary>Any number of independent bands.</summary>
  Multiband = 3,

  /// <summary>Red, green and blue.</summary>
  Rgb = 4,
}

/// <summary>What the cell sizes of an ECW picture are measured in.</summary>
public enum EcwCellUnit : byte {

  /// <summary>Not stated.</summary>
  None = 0,

  /// <summary>Metres.</summary>
  Metres = 1,

  /// <summary>Degrees.</summary>
  Degrees = 2,

  /// <summary>Feet.</summary>
  Feet = 3,

  /// <summary>Stated to be unknown.</summary>
  Unknown = 4,
}

/// <summary>How the coefficients of one subband are packed within a tile.</summary>
internal enum EcwEncoding : byte {
  Raw = 1,
  Prefix = 2,
  Arithmetic = 3,
  ArithmeticDeltas = 4,
  Empty = 5,
  ZeroRuns = 6,
}
