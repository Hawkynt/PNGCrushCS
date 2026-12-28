namespace FileFormat.Pds4;

/// <summary>What the elements of an array are, by the names a label gives them: LSB stores the low byte first, MSB the high byte.</summary>
/// <remarks>The dictionary also has names for strings of bits. No label says how long those are, and none is read.</remarks>
public enum Pds4DataType {
  /// <summary>Whole numbers of 8 bits without a sign.</summary>
  UnsignedByte,
  /// <summary>Whole numbers of 8 bits with a sign.</summary>
  SignedByte,
  /// <summary>Whole numbers of 16 bits without a sign, low byte first.</summary>
  UnsignedLSB2,
  /// <summary>Whole numbers of 16 bits without a sign, high byte first.</summary>
  UnsignedMSB2,
  /// <summary>Whole numbers of 16 bits with a sign, low byte first.</summary>
  SignedLSB2,
  /// <summary>Whole numbers of 16 bits with a sign, high byte first.</summary>
  SignedMSB2,
  /// <summary>Whole numbers of 32 bits without a sign, low byte first.</summary>
  UnsignedLSB4,
  /// <summary>Whole numbers of 32 bits without a sign, high byte first.</summary>
  UnsignedMSB4,
  /// <summary>Whole numbers of 32 bits with a sign, low byte first.</summary>
  SignedLSB4,
  /// <summary>Whole numbers of 32 bits with a sign, high byte first.</summary>
  SignedMSB4,
  /// <summary>Whole numbers of 64 bits without a sign, low byte first.</summary>
  UnsignedLSB8,
  /// <summary>Whole numbers of 64 bits without a sign, high byte first.</summary>
  UnsignedMSB8,
  /// <summary>Whole numbers of 64 bits with a sign, low byte first.</summary>
  SignedLSB8,
  /// <summary>Whole numbers of 64 bits with a sign, high byte first.</summary>
  SignedMSB8,
  /// <summary>Floating-point numbers of 32 bits, low byte first.</summary>
  IEEE754LSBSingle,
  /// <summary>Floating-point numbers of 32 bits, high byte first.</summary>
  IEEE754MSBSingle,
  /// <summary>Floating-point numbers of 64 bits, low byte first.</summary>
  IEEE754LSBDouble,
  /// <summary>Floating-point numbers of 64 bits, high byte first.</summary>
  IEEE754MSBDouble,
  /// <summary>Complex numbers of twice 32 bits, low byte first.</summary>
  ComplexLSB8,
  /// <summary>Complex numbers of twice 32 bits, high byte first.</summary>
  ComplexMSB8,
  /// <summary>Complex numbers of twice 64 bits, low byte first.</summary>
  ComplexLSB16,
  /// <summary>Complex numbers of twice 64 bits, high byte first.</summary>
  ComplexMSB16,
}
