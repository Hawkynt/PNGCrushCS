namespace FileFormat.Hdf5;

/// <summary>What kind of values a type describes.</summary>
public enum Hdf5TypeClass {
  /// <summary>Whole numbers.</summary>
  Integer = 0,

  /// <summary>Floating-point numbers.</summary>
  Float = 1,

  /// <summary>Points in time.</summary>
  Time = 2,

  /// <summary>Text of a fixed length.</summary>
  Text = 3,

  /// <summary>Bits.</summary>
  BitField = 4,

  /// <summary>Bytes only the one who wrote them understands.</summary>
  Opaque = 5,

  /// <summary>Several values with names.</summary>
  Compound = 6,

  /// <summary>Places of other objects in the file.</summary>
  Reference = 7,

  /// <summary>Whole numbers with names.</summary>
  Enumeration = 8,

  /// <summary>Text or a list of any length.</summary>
  VariableLength = 9,

  /// <summary>A fixed number of values of one type.</summary>
  Array = 10,

  /// <summary>A real and an imaginary part.</summary>
  Complex = 11,
}
