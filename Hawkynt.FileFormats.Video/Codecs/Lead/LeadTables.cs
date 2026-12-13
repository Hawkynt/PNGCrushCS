using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Mpeg;

namespace FileFormat.Codecs.Lead;

/// <summary>Fixed LEAD entropy codes and JPEG Annex K quantization matrices.</summary>
/// <remarks>Tables from FFmpeg leaddata.h, jpegtabs.h and jpegquanttables.c (LGPL-2.1-or-later).</remarks>
internal static class LeadTables {
  internal static readonly Huffman LumaDc = new([
    2, 3, 3, 3, 3, 3, 4, 5, 6, 7, 8, 9
  ], [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]);
  internal static readonly Huffman ChromaDc = new([
    2, 2, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11
  ], [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]);
  internal static readonly Huffman LumaAc = new([
    2, 2, 3, 4, 4, 4, 5, 5, 5, 6, 6, 7, 7, 7, 7, 8, 
    8, 8, 9, 9, 9, 9, 9, 10, 10, 10, 10, 10, 11, 11, 11, 11, 
    12, 12, 12, 12, 15, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16
  ], [
    1, 2, 3, 0, 4, 17, 5, 18, 33, 49, 65, 6, 19, 81, 97, 7, 
    34, 113, 20, 50, 129, 145, 161, 8, 35, 66, 177, 193, 21, 82, 209, 240, 
    36, 51, 98, 114, 130, 9, 10, 22, 23, 24, 25, 26, 37, 38, 39, 40, 
    41, 42, 52, 53, 54, 55, 56, 57, 58, 67, 68, 69, 70, 71, 72, 73, 
    74, 83, 84, 85, 86, 87, 88, 89, 90, 99, 100, 101, 102, 103, 104, 105, 
    106, 115, 116, 117, 118, 119, 120, 121, 122, 131, 132, 133, 134, 135, 136, 137, 
    138, 146, 147, 148, 149, 150, 151, 152, 153, 154, 162, 163, 164, 165, 166, 167, 
    168, 169, 170, 178, 179, 180, 181, 182, 183, 184, 185, 186, 194, 195, 196, 197, 
    198, 199, 200, 201, 202, 210, 211, 212, 213, 214, 215, 216, 217, 218, 225, 226, 
    227, 228, 229, 230, 231, 232, 233, 234, 241, 242, 243, 244, 245, 246, 247, 248, 
    249, 250
  ]);
  internal static readonly Huffman ChromaAc = new([
    2, 2, 3, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 7, 7, 7, 
    8, 8, 8, 8, 9, 9, 9, 9, 9, 9, 9, 10, 10, 10, 10, 10, 
    11, 11, 11, 11, 12, 12, 12, 12, 14, 15, 15, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 
    16, 16
  ], [
    0, 1, 2, 3, 17, 4, 5, 33, 49, 6, 18, 65, 81, 7, 97, 113, 
    19, 34, 50, 129, 8, 20, 66, 145, 161, 177, 193, 9, 35, 51, 82, 240, 
    21, 98, 114, 209, 10, 22, 36, 52, 225, 37, 241, 23, 24, 25, 26, 38, 
    39, 40, 41, 42, 53, 54, 55, 56, 57, 58, 67, 68, 69, 70, 71, 72, 
    73, 74, 83, 84, 85, 86, 87, 88, 89, 90, 99, 100, 101, 102, 103, 104, 
    105, 106, 115, 116, 117, 118, 119, 120, 121, 122, 130, 131, 132, 133, 134, 135, 
    136, 137, 138, 146, 147, 148, 149, 150, 151, 152, 153, 154, 162, 163, 164, 165, 
    166, 167, 168, 169, 170, 178, 179, 180, 181, 182, 183, 184, 185, 186, 194, 195, 
    196, 197, 198, 199, 200, 201, 202, 210, 211, 212, 213, 214, 215, 216, 217, 218, 
    226, 227, 228, 229, 230, 231, 232, 233, 234, 242, 243, 244, 245, 246, 247, 248, 
    249, 250
  ]);

  private static readonly byte[] _LumaQuant = [
    16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55, 
    14, 13, 16, 24, 40, 57, 69, 56, 14, 17, 22, 29, 51, 87, 80, 62, 
    18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92, 
    49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99
  ];
  private static readonly byte[] _ChromaQuant = [
    17, 18, 24, 47, 99, 99, 99, 99, 18, 21, 26, 66, 99, 99, 99, 99, 
    24, 26, 56, 99, 99, 99, 99, 99, 47, 66, 99, 99, 99, 99, 99, 99, 
    99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 
    99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99
  ];

  internal static int QuantizeStep(bool chroma, int position, int quality)
    => Math.Clamp(quality * (chroma ? _ChromaQuant : _LumaQuant)[position] / 50, 2, 32767);

  internal sealed class Huffman {
    private readonly Dictionary<int, int> _decode = [];
    private readonly (int Code, int Length)[] _encode = new (int, int)[256];

    internal Huffman(byte[] lengths, byte[] symbols) {
      // The reference lists codes in increasing order, with their individual lengths.
      var next = 0;
      for (var i = 0; i < lengths.Length; ++i) {
        var length = lengths[i];
        var code = next >> (16 - length);
        this._decode.Add((1 << length) | code, symbols[i]);
        this._encode[symbols[i]] = (code, length);
        next += 1 << (16 - length);
      }
    }

    internal int Read(ref MpegBitReader bits) {
      var prefix = 1;
      for (var length = 1; length <= 16; ++length) {
        prefix = (prefix << 1) | bits.ReadBit();
        if (this._decode.TryGetValue(prefix, out var symbol))
          return symbol;
      }

      throw new InvalidDataException("Invalid LEAD MCMP Huffman code.");
    }

    internal void Write(MpegBitWriter bits, int symbol) {
      var (code, length) = this._encode[symbol];
      if (length == 0)
        throw new InvalidDataException("Unrepresentable LEAD MCMP Huffman symbol.");
      bits.WriteBits(code, length);
    }
  }
}
