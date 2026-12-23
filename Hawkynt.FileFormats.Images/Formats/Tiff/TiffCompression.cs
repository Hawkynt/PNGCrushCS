namespace FileFormat.Tiff;

public enum TiffCompression {
  None = 0,
  PackBits = 1,
  Lzw = 2,
  Deflate = 3,
  DeflateUltra = 4,
  DeflateHyper = 5,

  /// <summary>Zstandard (50000), one frame per strip.</summary>
  Zstd = 6,

  /// <summary>LZMA (34925): one .xz stream of LZMA2 per strip.</summary>
  Lzma = 7,

  /// <summary>JBIG (34661), for one-bit pictures.</summary>
  Jbig = 8,

  /// <summary>Lossless WebP (50001), for eight-bit RGB and RGBA.</summary>
  WebP = 9,

  /// <summary>Lossless JPEG XL (50002), one codestream per strip.</summary>
  JpegXl = 10,

  /// <summary>JPEG 2000 (34712), one codestream per strip, for eight-bit grey and RGB.</summary>
  Jpeg2000 = 11,

  /// <summary>SGILOG (34676): LogL for one sample, LogLuv for three; the samples become 32-bit floats.</summary>
  SgiLog = 12,

  /// <summary>PixarLog (32909) of eight-bit, sixteen-bit or 32-bit float samples.</summary>
  PixarLog = 13,

  /// <summary>Lossless LERC (34887), a LERC2 blob per strip with no further compression.</summary>
  Lerc = 14,
}
