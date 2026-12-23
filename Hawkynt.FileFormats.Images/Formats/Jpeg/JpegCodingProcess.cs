namespace FileFormat.Jpeg;

/// <summary>The ITU-T T.81 coding process a JPEG file was, or is to be, written with.</summary>
/// <remarks>
/// The reader reports the process of the file it read, and the writer keeps to it, so a file read
/// and written back stays what it was. Hierarchical processes (SOF5-SOF7, SOF13-SOF15) and lossless
/// arithmetic coding (SOF11) are refused by name when read and cannot be written.
/// </remarks>
public enum JpegCodingProcess {

  /// <summary>DCT with Huffman coding: baseline, extended sequential or progressive (SOF0, SOF1, SOF2).</summary>
  Huffman = 0,

  /// <summary>Sequential DCT with arithmetic coding (SOF9).</summary>
  ArithmeticSequential,

  /// <summary>Progressive DCT with arithmetic coding (SOF10).</summary>
  ArithmeticProgressive,

  /// <summary>Lossless, predictive, with Huffman coding (SOF3, T.81 process 14): 2 to 16 bits a sample.</summary>
  Lossless,
}
