namespace FileFormat.AperioSvs;

/// <summary>How the writer codes the tiles of the pyramid levels.</summary>
public enum AperioSvsCompression {

  /// <summary>Aperio's JPEG 2000 with the reversible colour transform (TIFF compression 33005), lossless.</summary>
  Jpeg2000Rgb = 0,

  /// <summary>Baseline JPEG (TIFF compression 7) of YCbCr 4:2:0, lossy.</summary>
  Jpeg,

  /// <summary>LZW (TIFF compression 5) of RGB, lossless.</summary>
  Lzw,

  /// <summary>No compression.</summary>
  None,
}
