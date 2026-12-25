namespace FileFormat.Codecs;

/// <summary>The source picture layout an ASLC stream codes, named by the FourCC in its codec header.</summary>
public enum AslcSource {
  /// <summary><c>RGBY</c>: 24-bit RGB, three full-size planes.</summary>
  Rgb24,

  /// <summary><c>RGBa</c>: 32-bit RGB, three full-size planes; alpha is not coded.</summary>
  Rgb32,

  /// <summary><c>RGB8</c>: one full-size plane of 8-bit samples (the codec's greyscale mode).</summary>
  Grey,

  /// <summary><c>YUY2</c> (also written <c>YUYV</c>): 4:2:2, planes Y, U, V.</summary>
  Yuy2,

  /// <summary><c>UYVY</c>: 4:2:2, planes Y, U, V.</summary>
  Uyvy,

  /// <summary><c>YVYU</c>: 4:2:2, planes Y, V, U.</summary>
  Yvyu,

  /// <summary><c>YV12</c>: 4:2:0, planes Y, V, U.</summary>
  Yv12,

  /// <summary><c>I420</c>: 4:2:0, planes Y, U, V.</summary>
  I420,
}

/// <summary>How each ASLC plane record is coded.</summary>
public enum AslcEntropyCoder {
  /// <summary>Entropy coding off: each plane is stored as raw residual bytes.</summary>
  None,

  /// <summary>LZW with codes up to 12 bits (coder 0, parameter 1).</summary>
  Lzw12,

  /// <summary>LZW with codes up to 16 bits (coder 0, parameter 2), the vendor's "maximum compression" preset.</summary>
  Lzw16,

  /// <summary>Static Huffman code (coder 3), the vendor's default "real-time" preset.</summary>
  Huffman,
}

/// <summary>Configuration of the ASLC encoder. The defaults are the vendor encoder's defaults.</summary>
public sealed record AslcEncoderOptions {
  /// <summary>Source layout written into the codec header. RGB and grey sources take any lossless RGB picture;
  /// a 4:2:2 source needs a <c>Yuv422P8</c> picture and a 4:2:0 source a <c>Yuv420P8</c> picture.</summary>
  public AslcSource Source { get; init; } = AslcSource.Rgb24;

  /// <summary>Median prediction (on by default).</summary>
  public bool Prediction { get; init; } = true;

  /// <summary>Codes B and R as differences from G (RGB sources only; on by default).</summary>
  public bool Decorrelation { get; init; } = true;

  /// <summary>Interlace correction: each field is coded as one half of the planes (off by default).</summary>
  public bool Interlace { get; init; }

  /// <summary>Plane record coder (Huffman by default).</summary>
  public AslcEntropyCoder Coder { get; init; } = AslcEntropyCoder.Huffman;
}
