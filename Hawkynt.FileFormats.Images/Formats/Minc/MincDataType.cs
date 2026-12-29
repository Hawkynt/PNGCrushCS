namespace FileFormat.Minc;

/// <summary>What the voxels of a volume are stored as.</summary>
/// <remarks>MINC 1 and libminc have the types up to 32 bits and <see cref="Float64"/>; the others are read where a file has them.</remarks>
public enum MincDataType {
  /// <summary>Whole numbers of 8 bits with a sign.</summary>
  Int8,
  /// <summary>Whole numbers of 8 bits without a sign.</summary>
  UInt8,
  /// <summary>Whole numbers of 16 bits with a sign.</summary>
  Int16,
  /// <summary>Whole numbers of 16 bits without a sign.</summary>
  UInt16,
  /// <summary>Whole numbers of 32 bits with a sign.</summary>
  Int32,
  /// <summary>Whole numbers of 32 bits without a sign.</summary>
  UInt32,
  /// <summary>Whole numbers of 64 bits with a sign.</summary>
  Int64,
  /// <summary>Whole numbers of 64 bits without a sign.</summary>
  UInt64,
  /// <summary>Floating-point numbers of 16 bits.</summary>
  Float16,
  /// <summary>Floating-point numbers of 32 bits.</summary>
  Float32,
  /// <summary>Floating-point numbers of 64 bits.</summary>
  Float64,
}
