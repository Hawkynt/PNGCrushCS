using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Mpeg;

namespace FileFormat.Codecs.Mimic;

/// <summary>Mimic's fixed run/amplitude codebook and column-first scan.</summary>
internal static class MimicTables {

  // FFmpeg mimic.c: huffsyms, huffbits and col_zag.
  private static readonly byte[] _Symbols = [
    0x10, 0x20, 0x30, 0x00, 0x11, 0x40, 0x50, 0x12, 0x13, 0x21, 0x31, 0x60,
    0x14, 0x15, 0x16, 0x22, 0x41, 0x17, 0x18, 0x23, 0x24, 0x25, 0x32, 0x42,
    0x51, 0x61, 0x70, 0x19, 0x1A, 0x1B, 0x1C, 0x1D, 0x1E, 0x1F, 0x26, 0x27,
    0x28, 0x29, 0x2A, 0x2B, 0x2C, 0x2D, 0x2E, 0x33, 0x34, 0x35, 0x36, 0x37,
    0x38, 0x39, 0x3A, 0x3B, 0x3C, 0x3D, 0x3E, 0x43, 0x44, 0x45, 0x46, 0x47,
    0x48, 0x49, 0x4A, 0x4B, 0x4C, 0x4D, 0x4E, 0x52, 0x53, 0x54, 0x55, 0x56,
    0x57, 0x58, 0x59, 0x5A, 0x5B, 0x5C, 0x5D, 0x5E, 0x62, 0x63, 0x64, 0x65,
    0x66, 0x67, 0x68, 0x69, 0x6A, 0x6B, 0x6C, 0x6D, 0x6E, 0x71, 0x72, 0x73,
    0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x7B, 0x7C, 0x7D, 0x7E,
  ];
  private static readonly byte[] _Lengths = [
    2,  2,  3,  4,  4,  4,  5,  5,  6,  6,  6,  6,  7,  7,  7,  7,  8,  8,
     8,  8,  9,  9,  9,  9, 10, 10, 10, 10, 11, 11, 11, 11, 12, 12, 12, 12,
    13, 13, 13, 13, 14, 14, 14, 14, 15, 15, 15, 15, 16, 16, 16, 16, 17, 17,
    17, 17, 18, 18, 18, 18, 19, 19, 19, 19, 20, 20, 20, 20, 21, 21, 21, 21,
    22, 22, 22, 22, 23, 23, 23, 23, 24, 24, 24, 24, 25, 25, 25, 25, 26, 26,
    26, 26, 27, 27, 27, 27, 28, 28, 28, 28, 29, 29, 29, 29, 30, 30, 30,
  ];
  internal static readonly byte[] Scan = [
    0,  8,  1,  2,  9, 16, 24, 17,
    10,  3,  4, 11, 18, 25, 32, 40,
    33, 26, 19, 12,  5,  6, 13, 20,
    27, 34, 41, 48, 56, 49, 42, 35,
    28, 21, 14,  7, 15, 22, 29, 36,
    43, 50, 57, 58, 51, 44, 37, 30,
    23, 31, 38, 45, 52, 59, 39, 46,
    53, 60, 61, 54, 47, 55, 62, 63,
  ];

  private static readonly Dictionary<int, int>[] _Decode = new Dictionary<int, int>[31];
  private static readonly (int Code, int Length)[] _Encode = new (int, int)[128];

  static MimicTables() {
    var code = 0;
    var previousLength = 0;
    for (var i = 0; i < _Symbols.Length; ++i) {
      var length = _Lengths[i];
      code <<= length - previousLength;
      (_Decode[length] ??= new()).Add(code, _Symbols[i]);
      _Encode[_Symbols[i]] = (code, length);
      ++code;
      previousLength = length;
    }
  }

  internal static int ReadSymbol(ref MpegBitReader bits) {
    var code = 0;
    for (var length = 1; length <= 30; ++length) {
      code = (code << 1) | bits.ReadBit();
      if (_Decode[length] is { } entries && entries.TryGetValue(code, out var symbol))
        return symbol;
    }
    throw new InvalidDataException("Invalid Mimic coefficient VLC.");
  }

  internal static bool HasSymbol(int symbol) => _Encode[symbol].Length != 0;

  internal static void WriteSymbol(MpegBitWriter bits, int symbol) {
    var (code, length) = _Encode[symbol];
    if (length == 0)
      throw new InvalidDataException("Unrepresentable Mimic coefficient VLC.");
    bits.WriteBits(code, length);
  }

  internal static int Scale(int quality, bool chroma)
    => Math.Clamp(10000 - quality, chroma ? 1000 : 2000, 10000) * 4;

  internal static bool LegalSize(int width, int height)
    => (width, height) is (160, 120) or (320, 240);

  internal static void SwapWords(Span<byte> payload) {
    for (var i = 0; i < payload.Length; i += 4)
      payload.Slice(i, 4).Reverse();
  }
}
