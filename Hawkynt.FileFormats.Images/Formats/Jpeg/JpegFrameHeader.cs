namespace FileFormat.Jpeg;

/// <summary>Parsed SOF (Start of Frame) data.</summary>
internal sealed class JpegFrameHeader {
  public byte Precision { get; init; }
  public int Width { get; init; }
  public int Height { get; init; }
  public JpegComponentInfo[] Components { get; init; } = [];
  public bool IsProgressive { get; init; }

  /// <summary>The second byte of the SOF marker the frame came from; it names the coding process.</summary>
  public byte SofMarker { get; init; } = JpegMarker.SOF0;

  /// <summary>Whether the entropy-coded data is arithmetic (QM-coder) rather than Huffman coded: SOF9 to SOF15.</summary>
  public bool IsArithmetic => this.SofMarker >= JpegMarker.SOF9;

  /// <summary>Whether the frame holds predicted samples rather than DCT coefficients: SOF3, SOF7, SOF11, SOF15.</summary>
  public bool IsLossless => (this.SofMarker & 0x03) == 0x03;

  /// <summary>Whether the frame belongs to a hierarchical (differential) process: SOF5 to SOF7, SOF13 to SOF15.</summary>
  public bool IsHierarchical => (this.SofMarker & 0x07) >= 0x05;
}
