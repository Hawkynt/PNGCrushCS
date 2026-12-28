namespace FileFormat.NetCdf;

/// <summary>What the numbers of a netCDF variable or attribute are stored as; all of them have their high byte first.</summary>
public enum NetCdfType {
  /// <summary>Eight bits with a sign, unless an attribute called <c>_Unsigned</c> says otherwise.</summary>
  Byte = 1,

  /// <summary>A character.</summary>
  Char = 2,

  /// <summary>Sixteen bits with a sign.</summary>
  Short = 3,

  /// <summary>32 bits with a sign.</summary>
  Int = 4,

  /// <summary>A floating-point number of 32 bits.</summary>
  Float = 5,

  /// <summary>A floating-point number of 64 bits.</summary>
  Double = 6,

  /// <summary>Eight bits without a sign; only in CDF-5.</summary>
  UByte = 7,

  /// <summary>Sixteen bits without a sign; only in CDF-5.</summary>
  UShort = 8,

  /// <summary>32 bits without a sign; only in CDF-5.</summary>
  UInt = 9,

  /// <summary>64 bits with a sign; only in CDF-5.</summary>
  Int64 = 10,

  /// <summary>64 bits without a sign; only in CDF-5.</summary>
  UInt64 = 11,
}
