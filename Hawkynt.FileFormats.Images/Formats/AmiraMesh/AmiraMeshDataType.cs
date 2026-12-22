namespace FileFormat.AmiraMesh;

/// <summary>The primitive sample types an AmiraMesh lattice can carry, by their header names.</summary>
public enum AmiraMeshDataType {
  /// <summary><c>byte</c>: unsigned 8-bit, the type of <c>Labels</c> lattices.</summary>
  Byte,
  /// <summary><c>short</c>: signed 16-bit.</summary>
  Short,
  /// <summary><c>ushort</c>: unsigned 16-bit.</summary>
  UShort,
  /// <summary><c>int</c>: signed 32-bit.</summary>
  Int,
  /// <summary><c>uint</c>: unsigned 32-bit.</summary>
  UInt,
  /// <summary><c>float</c>: IEEE 754 binary32.</summary>
  Float,
  /// <summary><c>double</c>: IEEE 754 binary64.</summary>
  Double,
}
