namespace FileFormat.Ecat;

/// <summary>How the numbers of an ECAT 7 matrix are stored: the <c>data_type</c> of its subheader.</summary>
public enum EcatDataType : ushort {
  /// <summary>Bytes, read unsigned as nibabel and TPCCLIB read them.</summary>
  Byte = 1,
  /// <summary>16-bit whole numbers in VAX (little-endian) order.</summary>
  VaxInt16 = 2,
  /// <summary>32-bit whole numbers in VAX (little-endian) order.</summary>
  VaxInt32 = 3,
  /// <summary>VAX F-floating numbers.</summary>
  VaxFloat32 = 4,
  /// <summary>IEEE single precision, big-endian.</summary>
  IeeeFloat32 = 5,
  /// <summary>16-bit whole numbers, big-endian (Sun).</summary>
  SunInt16 = 6,
  /// <summary>32-bit whole numbers, big-endian (Sun).</summary>
  SunInt32 = 7,
}

/// <summary>What an ECAT 7 file holds: the <c>file_type</c> of its main header.</summary>
public enum EcatFileType : ushort {
  Unknown = 0,
  Scan2D = 1,
  Image16 = 2,
  Attenuation = 3,
  Normalization2D = 4,
  PolarMap = 5,
  Volume8 = 6,
  Volume16 = 7,
  Projection = 8,
  Projection16 = 9,
  Image8 = 10,
  Scan3D = 11,
  Scan3D8 = 12,
  Normalization3D = 13,
  Scan3DFit = 14,
}
