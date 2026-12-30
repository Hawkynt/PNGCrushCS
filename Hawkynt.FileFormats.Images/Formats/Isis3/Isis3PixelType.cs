namespace FileFormat.Isis3;

/// <summary>What the samples of a cube are, by the names its label gives them.</summary>
/// <remarks>These are the types ISIS reads and writes. The rest its label format has names for never occur in cubes.</remarks>
public enum Isis3PixelType {
  /// <summary>Whole numbers of 8 bits without a sign.</summary>
  UnsignedByte,
  /// <summary>Whole numbers of 16 bits without a sign.</summary>
  UnsignedWord,
  /// <summary>Whole numbers of 16 bits with a sign.</summary>
  SignedWord,
  /// <summary>Whole numbers of 32 bits without a sign.</summary>
  UnsignedInteger,
  /// <summary>Floating-point numbers of 32 bits.</summary>
  Real,
  /// <summary>Floating-point numbers of 64 bits.</summary>
  Double,
}
