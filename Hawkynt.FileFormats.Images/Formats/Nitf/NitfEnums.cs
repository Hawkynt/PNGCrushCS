namespace FileFormat.Nitf;

/// <summary>The versions of the format, which differ in the lengths of their fields.</summary>
public enum NitfVersion {

  /// <summary>NITF 1.1, of which only files of the test suite are around.</summary>
  Nitf11,

  /// <summary>NITF 2.0 of MIL-STD-2500A.</summary>
  Nitf20,

  /// <summary>NITF 2.1 of MIL-STD-2500B and C.</summary>
  Nitf21,

  /// <summary>NSIF 1.0 of STANAG 4545, which is NITF 2.1 with another name in front.</summary>
  Nsif10,
}

/// <summary>What the samples of an image are packed with (IC).</summary>
public enum NitfCompression {

  /// <summary>Nothing (NC, NM).</summary>
  None,

  /// <summary>The coding of group 3 facsimile, for one bit a pixel (C1, M1).</summary>
  Bilevel,

  /// <summary>Adaptive recursive interpolated differential pulse code modulation (C2, M2), of the first versions.</summary>
  Aridpcm,

  /// <summary>JPEG with 8 or 12 bits (C3, M3).</summary>
  Jpeg,

  /// <summary>Vector quantization (C4, M4), which CADRG and CIB maps use.</summary>
  VectorQuantization,

  /// <summary>Lossless JPEG (C5, M5).</summary>
  LosslessJpeg,

  /// <summary>JPEG 2000 (C8, M8).</summary>
  Jpeg2000,

  /// <summary>Something that is not read.</summary>
  Other,
}

/// <summary>What the samples of an image are (PVTYPE).</summary>
public enum NitfSampleType {

  /// <summary>Whole numbers from 0 (INT), or single bits (B).</summary>
  Unsigned,

  /// <summary>Whole numbers in two's complement (SI).</summary>
  Signed,

  /// <summary>Floating-point numbers (R).</summary>
  Real,

  /// <summary>Pairs of floating-point numbers (C).</summary>
  Complex,
}

/// <summary>In which order the samples of several bands follow each other (IMODE).</summary>
public enum NitfInterleave {

  /// <summary>Band after band within every block (B).</summary>
  Block,

  /// <summary>All bands of a pixel together (P).</summary>
  Pixel,

  /// <summary>Band after band within every row of a block (R).</summary>
  Row,

  /// <summary>All blocks of a band before those of the next (S).</summary>
  Sequential,
}
