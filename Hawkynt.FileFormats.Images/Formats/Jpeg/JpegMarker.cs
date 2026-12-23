namespace FileFormat.Jpeg;

/// <summary>JPEG marker byte constants (ITU-T T.81).</summary>
internal static class JpegMarker {
  public const byte Prefix = 0xFF;

  // Start/End
  public const byte SOI = 0xD8;
  public const byte EOI = 0xD9;

  // Frame markers
  public const byte SOF0 = 0xC0; // Baseline DCT
  public const byte SOF1 = 0xC1; // Extended sequential DCT
  public const byte SOF2 = 0xC2; // Progressive DCT
  public const byte SOF3 = 0xC3; // Lossless (sequential), Huffman
  public const byte SOF5 = 0xC5; // Differential sequential DCT (hierarchical), Huffman
  public const byte SOF6 = 0xC6; // Differential progressive DCT (hierarchical), Huffman
  public const byte SOF7 = 0xC7; // Differential lossless (hierarchical), Huffman
  public const byte SOF9 = 0xC9; // Extended sequential DCT, arithmetic
  public const byte SOF10 = 0xCA; // Progressive DCT, arithmetic
  public const byte SOF11 = 0xCB; // Lossless (sequential), arithmetic
  public const byte SOF13 = 0xCD; // Differential sequential DCT (hierarchical), arithmetic
  public const byte SOF14 = 0xCE; // Differential progressive DCT (hierarchical), arithmetic
  public const byte SOF15 = 0xCF; // Differential lossless (hierarchical), arithmetic

  /// <summary>Define arithmetic coding conditioning (ITU-T T.81 B.2.4.3).</summary>
  public const byte DAC = 0xCC;

  /// <summary>Define hierarchical progression; only a hierarchical file has one.</summary>
  public const byte DHP = 0xDE;

  // Huffman table
  public const byte DHT = 0xC4;

  // Quantization table
  public const byte DQT = 0xDB;

  /// <summary>The segment Adobe writes to say what was done to a four-component picture.</summary>
  public const byte APP14 = 0xEE;

  // Restart interval
  public const byte DRI = 0xDD;

  // Start of scan
  public const byte SOS = 0xDA;

  // Restart markers
  public const byte RST0 = 0xD0;
  public const byte RST7 = 0xD7;

  // Application markers
  public const byte APP0 = 0xE0;
  public const byte APP1 = 0xE1;
  public const byte APP15 = 0xEF;

  // Comment
  public const byte COM = 0xFE;

  public static bool IsRst(byte marker) => marker >= RST0 && marker <= RST7;
  public static bool IsApp(byte marker) => marker >= APP0 && marker <= APP15;
  public static bool IsSof(byte marker) => marker >= SOF0 && marker <= SOF15 && marker != DHT && marker != 0xC8 && marker != DAC;
}
