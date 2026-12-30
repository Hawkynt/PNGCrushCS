namespace FileFormat.Gipl;

/// <summary>What the voxels of a GIPL volume are stored as; the codes are the file's own.</summary>
/// <remarks>
/// The codes are ITK's and IRTK's. Both also name complex numbers (144, 160, 192, 193) and 3-D vectors (66 to 69),
/// but neither reads nor writes them and no description of their layout was found, so they are refused.
/// </remarks>
public enum GiplImageType : ushort {
  /// <summary>A mask: one byte a voxel, 0 or 1, as ITK reads it.</summary>
  Binary = 1,
  Char = 7,
  UChar = 8,
  Short = 15,
  UShort = 16,
  UInt = 31,
  Int = 32,
  Float = 64,
  Double = 65,
}
