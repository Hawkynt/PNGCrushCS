namespace FileFormat.JpegXt;

/// <summary>What a JPEG XT file was coded as, by the compatibility brands of its file type box.</summary>
public enum JpegXtProfile {
  /// <summary>No profile is named: a legacy JPEG carrying XT boxes, or a part 3 file outside every profile.</summary>
  Legacy,
  /// <summary>ISO/IEC 18477-6, intermediate dynamic range (brand <c>irfp</c>).</summary>
  IntermediateRange,
  /// <summary>ISO/IEC 18477-7 profile A (brand <c>xrdd</c>).</summary>
  HdrProfileA,
  /// <summary>ISO/IEC 18477-7 profile B (brand <c>xrxd</c>).</summary>
  HdrProfileB,
  /// <summary>ISO/IEC 18477-7 profile C (brand <c>xrad</c>).</summary>
  HdrProfileC,
  /// <summary>ISO/IEC 18477-7 profile D (brand <c>xrrf</c>).</summary>
  HdrProfileD,
  /// <summary>ISO/IEC 18477-8, lossless and near-lossless (brand <c>lsfp</c>).</summary>
  Lossless,
}
