namespace FileFormat.Dng;

/// <summary>How <see cref="DngWriter"/> stores a raw image's samples.</summary>
public enum DngCompression {

  /// <summary>16-bit samples in one strip (compression 1).</summary>
  Uncompressed = 0,

  /// <summary>Lossless JPEG in 256×256 tiles (compression 7), as Adobe DNG Converter and cameras write it.</summary>
  LosslessJpeg = 7,

  /// <summary>GoPro's lossy VC-5 Bayer raw tile (compression 9).</summary>
  Vc5 = 9,
}
