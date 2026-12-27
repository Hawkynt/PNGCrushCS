namespace FileFormat.TkImgRaw;

/// <summary>What a sample of a TkImg RAW file is, named as the <c>PixelType=</c> line names it.</summary>
public enum TkImgRawPixelType {
  /// <summary><c>double</c>: an IEEE 754 binary64 number.</summary>
  Double,
  /// <summary><c>float</c>: an IEEE 754 binary32 number.</summary>
  Float,
  /// <summary><c>int</c>: an unsigned 32-bit number.</summary>
  Int,
  /// <summary><c>short</c>: an unsigned 16-bit number.</summary>
  Short,
  /// <summary><c>byte</c>: an unsigned 8-bit number.</summary>
  Byte,
}
