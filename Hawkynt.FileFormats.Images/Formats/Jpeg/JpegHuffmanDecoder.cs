using System;

namespace FileFormat.Jpeg;

/// <summary>Huffman decoding helpers using JpegBitReader + JpegHuffmanTable.</summary>
internal static class JpegHuffmanDecoder {

  /// <summary>Decodes a DC coefficient: Huffman category → receive additional bits → extend.</summary>
  public static int DecodeDc(JpegBitReader reader, JpegHuffmanTable table) {
    var category = reader.DecodeHuffman(table);
    if (category == 0)
      return 0;
    return reader.Receive(category);
  }

  /// <summary>Decodes a block of AC coefficients (indices 1..63) into zigzag-ordered coefficients.</summary>
  public static void DecodeAcBlock(JpegBitReader reader, JpegHuffmanTable table, Span<short> coefficients, int start, int end)
    => reader.DecodeAc(table, coefficients, start, end);
}
