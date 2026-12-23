namespace FileFormat.Lepton;

/// <summary>The fixed tables of the Lepton model, copied from lepton_jpeg_rust's <c>consts.rs</c>.</summary>
/// <remarks>
/// Coefficients are held "transposed": index <c>x * 8 + y</c> for horizontal frequency x and
/// vertical frequency y, which is the layout every predictor in the model is written against.
/// </remarks>
internal static class LeptonTables {

  public static readonly byte[] RasterToZigzag = [
    0, 1, 5, 6, 14, 15, 27, 28, 2, 4, 7, 13, 16, 26, 29, 42, 3, 8, 12, 17, 25, 30, 41, 43, 9, 11,
    18, 24, 31, 40, 44, 53, 10, 19, 23, 32, 39, 45, 52, 54, 20, 22, 33, 38, 46, 51, 55, 60, 21, 34,
    37, 47, 50, 56, 59, 61, 35, 36, 48, 49, 57, 58, 62, 63,
  ];

  public static readonly byte[] ZigzagToTransposed = [
    0, 8, 1, 2, 9, 16, 24, 17, 10, 3, 4, 11, 18, 25, 32, 40, 33, 26, 19, 12, 5, 6, 13, 20, 27, 34,
    41, 48, 56, 49, 42, 35, 28, 21, 14, 7, 15, 22, 29, 36, 43, 50, 57, 58, 51, 44, 37, 30, 23, 31,
    38, 45, 52, 59, 60, 53, 46, 39, 47, 54, 61, 62, 55, 63,
  ];

  /// <summary>The 49 interior coefficients (both frequencies non-zero) in zigzag order, transposed.</summary>
  public static readonly byte[] Unzigzag49Transposed = [
    9, 17, 10, 11, 18, 25, 33, 26, 19, 12, 13, 20, 27, 34, 41, 49, 42, 35, 28, 21, 14, 15, 22, 29,
    36, 43, 50, 57, 58, 51, 44, 37, 30, 23, 31, 38, 45, 52, 59, 60, 53, 46, 39, 47, 54, 61, 62, 55,
    63,
  ];

  /// <summary>1-D IDCT basis at the block edge, scaled by 8192; the DC term is zeroed on purpose.</summary>
  public static readonly int[] IcosBased8192Scaled = [0, 11363, 10703, 9633, 8192, 6436, 4433, 2260];

  /// <summary>The same basis with alternating sign, for the far edge of the block.</summary>
  public static readonly int[] IcosBased8192ScaledPm = [8192, -11363, 10703, -9633, 8192, -6436, 4433, -2260];

  /// <summary>Approximate largest magnitude of each edge coefficient, horizontal edge first.</summary>
  public static readonly ushort[] FrequencyMax = [931, 985, 968, 1020, 968, 1020, 1020, 932, 985, 967, 1020, 969, 1020, 1020];

  /// <summary>Context bin for a neighbourhood non-zero estimate (0..25).</summary>
  public static readonly byte[] NonZeroToBin = [
    0, 1, 2, 3, 4, 4, 5, 5, 5, 6, 6, 6, 6, 7, 7, 7, 7, 7, 7, 7, 7, 8, 8, 8, 8, 8,
  ];

  /// <summary>Context bin for the number of interior non-zeros still to come (1..49).</summary>
  public static readonly byte[] NonZeroToBin7x7 = [
    0, 0, 1, 2, 3, 3, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
    8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
  ];

  /// <summary>Bits below this length in an edge coefficient are coded as plain noise.</summary>
  public const int ResidualNoiseFloor = 7;

  /// <summary>Largest magnitude, in bits, a coefficient may have (values up to 2047).</summary>
  public const int MaxExponent = 11;

  public static int BitLength(uint value) => 32 - System.Numerics.BitOperations.LeadingZeroCount(value);

  /// <summary>0 for zero, 1 for positive, 2 for negative.</summary>
  public static int SignIndex(short value) => value == 0 ? 0 : value > 0 ? 1 : 2;
}
