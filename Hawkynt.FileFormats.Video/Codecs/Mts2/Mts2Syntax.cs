using System;
using System.IO;
using System.Collections.Generic;
using FileFormat.Codecs.MsMpeg4;

namespace FileFormat.Codecs.Mts2;

// Converted from FFmpeg mss4.c and mss34dsp.c, copyright (c) 2012 Konstantin Shishkov.
// LGPL-2.1-or-later; see THIRD-PARTY-NOTICE.FFmpeg.txt.
internal static class Mts2Syntax {
  internal sealed class Bits(byte[] data) {
    private long _position;
    internal int Read(int count = 1) {
      if (count < 0 || (long)this._position + count > (long)data.Length * 8)
        throw new InvalidDataException("MTS2 truncated bitstream.");
      var value = 0;
      for (var i = 0; i < count; ++i, ++this._position)
        value = (value << 1) | ((data[(int)(this._position >> 3)] >> (7 - (int)(this._position & 7))) & 1);
      return value;
    }
  }

  internal sealed class Huffman {
    private readonly Dictionary<(int Length, int Code), int> _decode = [];
    private readonly Dictionary<int, (int Length, int Code)> _encode = [];

    internal Huffman(int[] counts, int[]? symbols = null) {
      var code = 0;
      var index = 0;
      for (var length = 1; length <= counts.Length; ++length) {
        code <<= 1;
        for (var i = 0; i < counts[length - 1]; ++i) {
          var symbol = symbols == null ? index : symbols[index];
          this._decode.Add((length, code), symbol);
          this._encode.Add(symbol, (length, code));
          ++index;
          ++code;
        }
      }
    }

    internal int Read(Bits bits) {
      var code = 0;
      for (var length = 1; length <= 16; ++length) {
        code = (code << 1) | bits.Read();
        if (this._decode.TryGetValue((length, code), out var value))
          return value;
      }
      throw new InvalidDataException("MTS2 invalid Huffman code.");
    }

    internal void Write(MsMpeg4BitWriter bits, int symbol) {
      var (length, code) = this._encode[symbol];
      bits.Write(code, length);
    }
  }

  internal static readonly Huffman[] Dc = [
    new([0,1,5,1,1,1,1,2]), new([0,3,1,1,1,1,1,1,1,2])
  ];
  internal static readonly Huffman[] Vector = [
    new([0,2,2,3,2], [0,7,6,5,8,4,3,1,2]),
    new([0,1,5,1,2], [0,2,3,4,5,6,7,1,8])
  ];
  internal static readonly int[][] VectorLengths = [[4,2,3,1],[4,1,2,3]];
  internal static readonly Huffman Ac0 = new([0,2,1,3,3,2,4,3,5,5,4,4,0,0,1,125], [1,2,3,0,4,17,5,18,33,49,65,6,19,81,97,7,34,113,20,50,129,145,161,8,35,66,177,193,21,82,209,240,36,51,98,114,130,9,10,22,23,24,25,26,37,38,39,40,41,42,52,53,54,55,56,57,58,67,68,69,70,71,72,73,74,83,84,85,86,87,88,89,90,99,100,101,102,103,104,105,106,115,116,117,118,119,120,121,122,131,132,133,134,135,136,137,138,146,147,148,149,150,151,152,153,154,162,163,164,165,166,167,168,169,170,178,179,180,181,182,183,184,185,186,194,195,196,197,198,199,200,201,202,210,211,212,213,214,215,216,217,218,225,226,227,228,229,230,231,232,233,234,241,242,243,244,245,246,247,248,249,250]);
  internal static readonly int[] Quant0 = [16,11,10,16,24,40,51,61,12,12,14,19,26,58,60,55,14,13,16,24,40,57,69,56,14,17,22,29,51,87,80,62,18,22,37,56,68,109,103,77,24,35,55,64,81,104,113,92,49,64,78,87,103,121,120,101,72,92,95,98,112,100,103,99];
  internal static readonly Huffman Ac1 = new([0,2,1,2,4,4,3,4,7,5,4,4,0,1,2,119], [0,1,2,3,17,4,5,33,49,6,18,65,81,7,97,113,19,34,50,129,8,20,66,145,161,177,193,9,35,51,82,240,21,98,114,209,10,22,36,52,225,37,241,23,24,25,26,38,39,40,41,42,53,54,55,56,57,58,67,68,69,70,71,72,73,74,83,84,85,86,87,88,89,90,99,100,101,102,103,104,105,106,115,116,117,118,119,120,121,122,130,131,132,133,134,135,136,137,138,146,147,148,149,150,151,152,153,154,162,163,164,165,166,167,168,169,170,178,179,180,181,182,183,184,185,186,194,195,196,197,198,199,200,201,202,210,211,212,213,214,215,216,217,218,226,227,228,229,230,231,232,233,234,242,243,244,245,246,247,248,249,250]);
  internal static readonly int[] Quant1 = [17,18,24,47,99,99,99,99,18,21,26,66,99,99,99,99,24,26,56,99,99,99,99,99,47,66,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99,99];

  internal static readonly int[] Zigzag = [
    0,1,8,16,9,2,3,10,17,24,32,25,18,11,4,5,
    12,19,26,33,40,48,41,34,27,20,13,6,7,14,21,28,
    35,42,49,56,57,50,43,36,29,22,15,23,30,37,44,51,
    58,59,52,45,38,31,39,46,53,60,61,54,47,55,62,63
  ];

  internal static int Coefficient(Bits bits, int length) {
    if (length == 0)
      return 0;
    var value = bits.Read(length);
    return value < (1 << (length - 1)) ? value - (1 << length) + 1 : value;
  }

  internal static void WriteCoefficient(MsMpeg4BitWriter bits, Huffman table, int value) {
    var length = 0;
    for (var n = Math.Abs(value); n != 0; n >>= 1)
      ++length;
    table.Write(bits, length);
    if (length != 0)
      bits.Write(value < 0 ? value + (1 << length) - 1 : value, length);
  }

  internal static int Quantize(int value, int quality) => quality >= 50
    ? (value * (200 - 2 * quality) + 50) / 100
    : (5000 * value / quality + 50) / 100;

  // Signed wrapping and arithmetic shifts reproduce the reference's integer transform.
  internal static void Inverse(int[] block) {
    for (var i = 0; i < 8; ++i)
      _Transform(block, i * 8, 1, false);
    for (var i = 0; i < 8; ++i)
      _Transform(block, i, 8, true);
    for (var i = 0; i < 64; ++i)
      block[i] = Math.Clamp(block[i] + 128, 0, 255);
  }

  private static void _Transform(int[] block, int start, int step, bool column) {
    unchecked {
      int At(int i) => block[start + i * step];
      int Scale(int value) => column ? (value + 32) << 16 : (value << 16) + 0x2000;
      var t0 = -39409 * At(7) - 58980 * At(1);
      var t1 = 39410 * At(1) - 58980 * At(7);
      var t2 = -33410 * At(5) - 167963 * At(3);
      var t3 = 33410 * At(3) - 167963 * At(5);
      var t4 = At(3) + At(7);
      var t5 = At(1) + At(5);
      var t6 = 77062 * t4 + 51491 * t5;
      var t7 = 77062 * t5 - 51491 * t4;
      var t8 = 35470 * At(2) - 85623 * At(6);
      var t9 = 35470 * At(6) + 85623 * At(2);
      var a = Scale(At(0) - At(4));
      var b = Scale(At(0) + At(4));
      var shift = column ? 22 : 13;
      block[start] = (t1 + t6 + t9 + b) >> shift;
      block[start + step] = (t3 + t7 + t8 + a) >> shift;
      block[start + step * 2] = (t2 + t6 - t8 + a) >> shift;
      block[start + step * 3] = (t0 + t7 - t9 + b) >> shift;
      block[start + step * 4] = (-(t0 + t7) - t9 + b) >> shift;
      block[start + step * 5] = (-(t2 + t6) - t8 + a) >> shift;
      block[start + step * 6] = (-(t3 + t7) + t8 + a) >> shift;
      block[start + step * 7] = (-(t1 + t6) + t9 + b) >> shift;
    }
  }
}
