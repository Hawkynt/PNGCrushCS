namespace FileFormat.FreeSurferMgh;

/// <summary>What the voxels of a FreeSurfer volume are stored as; every number is big-endian.</summary>
/// <remarks>
/// FreeSurfer numbers four more types (long, bitmap, double complex and RGB) that neither its reader nor its
/// writer of this format takes, so there are no such files.
/// </remarks>
public enum FreeSurferMghDataType {

  /// <summary>One unsigned byte.</summary>
  UChar = 0,

  /// <summary>A signed 32-bit number; volumes of labels have these.</summary>
  Int = 1,

  /// <summary>A 32-bit floating-point number.</summary>
  Float = 3,

  /// <summary>A signed 16-bit number.</summary>
  Short = 4,

  /// <summary>A tensor: 32-bit floating-point numbers in nine frames, whatever number of frames the header states.</summary>
  Tensor = 6,

  /// <summary>A complex number: two 32-bit floating-point numbers, the real part first.</summary>
  FloatComplex = 7,

  /// <summary>An unsigned 16-bit number.</summary>
  UShort = 10,
}
