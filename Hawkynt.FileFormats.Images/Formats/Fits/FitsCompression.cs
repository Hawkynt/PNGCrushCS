namespace FileFormat.Fits;

/// <summary>The tile codecs of the FITS tiled image compression convention (ZCMPTYPE).</summary>
public enum FitsCompressionAlgorithm {

  /// <summary>RICE_1: differences Rice-coded in blocks; lossless for integers. fpack's default.</summary>
  Rice = 0,

  /// <summary>GZIP_1: the big-endian samples deflated with gzip; lossless for integers and floating point.</summary>
  Gzip1,

  /// <summary>GZIP_2: like GZIP_1, with the bytes of the samples grouped by significance before deflating.</summary>
  Gzip2,

  /// <summary>HCOMPRESS_1: R. White's H-transform coder for two-dimensional tiles; lossless at scale 0, lossy above.</summary>
  Hcompress,

  /// <summary>PLIO_1: IRAF's run-length code for integer masks from 0 to 2^24 - 1.</summary>
  Plio,

  /// <summary>NOCOMPRESS: the samples stored as they are. Read only: CFITSIO itself cannot read it back.</summary>
  NoCompress,
}

/// <summary>How a FITS image is, or is to be, stored as a tile-compressed BINTABLE (<c>.fz</c>, as fpack writes).</summary>
/// <param name="Algorithm">The tile codec.</param>
/// <remarks>
/// The reader reports how the file it read was compressed; the writer compresses the same way, so a
/// file read and written back stays compressed. Floating-point images are written losslessly with
/// GZIP_1 or GZIP_2 only (ZQUANTIZ = 'NONE'); quantising them for the other codecs is not done.
/// </remarks>
public sealed record FitsCompression(FitsCompressionAlgorithm Algorithm) {

  /// <summary>Tile width in pixels (ZTILE1); 0 means the whole image width.</summary>
  public int TileWidth { get; init; }

  /// <summary>Tile height in pixels (ZTILE2); 0 means the codec's default: 16 rows for HCOMPRESS_1, one row otherwise.</summary>
  public int TileHeight { get; init; }

  /// <summary>Pixels a RICE_1 coding block (ZVAL1); fpack always uses 32.</summary>
  public int RiceBlockSize { get; init; } = 32;

  /// <summary>HCOMPRESS_1 scale (ZVAL1): 0 is lossless; the writer accepts only 0.</summary>
  public float HcompressScale { get; init; }

  /// <summary>HCOMPRESS_1 smoothing on decompression (ZVAL2).</summary>
  public bool HcompressSmoothing { get; init; }
}
