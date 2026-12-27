namespace FileFormat.ScientificVolume;

/// <summary>What a single number of a measured volume is stored as.</summary>
/// <remarks>The complex types hold a real and an imaginary part of the type named, one after the other.</remarks>
public enum VolumeSampleType {
  /// <summary>One bit, eight to a byte.</summary>
  Bit,
  Int8,
  UInt8,
  Int16,
  UInt16,
  Int32,
  UInt32,
  Int64,
  UInt64,
  Float32,
  Float64,
  ComplexFloat32,
  ComplexFloat64,
}
