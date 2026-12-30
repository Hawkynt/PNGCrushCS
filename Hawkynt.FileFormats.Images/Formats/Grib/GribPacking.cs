namespace FileFormat.Grib;

/// <summary>How the numbers of a field are packed.</summary>
public enum GribPacking {

  /// <summary>Whole numbers of one width, with an offset and two scales.</summary>
  Simple,

  /// <summary>Whole numbers in groups, each with an offset and a width of its own.</summary>
  Complex,

  /// <summary>Groups like <see cref="Complex"/>, of the differences between neighbours.</summary>
  SpatialDifferencing,

  /// <summary>Floating-point numbers as they are.</summary>
  IeeeFloat,

  /// <summary>Like <see cref="Simple"/>, compressed as a JPEG 2000 codestream.</summary>
  Jpeg2000,

  /// <summary>Like <see cref="Simple"/>, compressed as a PNG picture.</summary>
  Png,

  /// <summary>Like <see cref="Simple"/>, compressed by CCSDS 121.0-B, the coding also known as Szip.</summary>
  Ccsds,

  /// <summary>Levels and how often each is repeated, as Japanese radar data come.</summary>
  RunLength,

  /// <summary>Like <see cref="Simple"/>, of the logarithms.</summary>
  Logarithmic,

  /// <summary>Second-order packing of GRIB 1 with one group for each row.</summary>
  SecondOrderRowByRow,

  /// <summary>Second-order packing of GRIB 1 with groups of one width, marked in a bitmap.</summary>
  SecondOrderConstantWidth,

  /// <summary>Second-order packing of GRIB 1 with groups of different widths, marked in a bitmap.</summary>
  SecondOrderGeneral,

  /// <summary>Second-order packing of GRIB 1 as ECMWF extended it, with lengths and differences.</summary>
  SecondOrderExtended,

  /// <summary>Coefficients of waves around the sphere, which are no grid.</summary>
  Spectral,

  /// <summary>Anything else.</summary>
  Unknown,
}
