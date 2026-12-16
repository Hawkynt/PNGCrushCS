using System;
using System.IO;

namespace FileFormat.Codecs.Imm4;

/// <summary>IMM4's fixed prefix codes, including reserved prefixes.</summary>
/// <remarks>Table values from FFmpeg imm4.c (Paul B Mahol, LGPL-2.1-or-later).</remarks>
internal static class Imm4Vlc {
  private static readonly int[] _Chroma = _FromLengths(
    [0, 1, 2, 3, 0, 1, 2, 3, 0],
    [-6, 6, 6, 6, 4, 3, 3, 3, 1], 6);
  private static readonly int[] _Mode = _FromLengths(
    [0, 52, 0, 20, 0, 35, 19, 50, 51, 34, 18, 33, 17, 4, 48, 3, 32, 16, 2, 1, 0],
    [-8, 9, -9, 9, -9, 8, 8, 8, 7, 7, 7, 7, 7, 6, 6, 5, 4, 4, 3, 3, 1], 9);
  private static readonly int[] _Coefficients = _FromLengths(
    [
    0, 16514, 16387, 11, 10, 19969, 19841, 19713, 19585, 1154, 1026, 898,
    770, 642, 387, 259, 132, 12, 133, 2945, 3073, 20097, 20225, 20353,
    20481, 134, 260, 515, 643, 771, 1282, 3201, 3329, 20609, 20737, 20865,
    20993, 21121, 21249, 21377, 21505, 0, 9, 8, 19457, 19329, 19201, 19073,
    18945, 18817, 18689, 18561, 16386, 2817, 2689, 2561, 2433, 2305, 2177, 2049,
    1921, 514, 386, 7, 6, 18433, 18305, 18177, 18049, 17921, 17793, 17665,
    17537, 1793, 1665, 258, 131, 5, 17409, 17281, 17153, 17025, 1537, 1409,
    1281, 4, 16897, 16769, 16641, 16513, 1153, 1025, 897, 769, 130, 3,
    641, 513, 385, 16385, 1, 129, 257, 2,
    ],
    [
    -9, 11, 11, 11, 11, 10, 10, 10, 10, 10, 10, 10,
    10, 10, 10, 10, 10, 11, 11, 11, 11, 11, 11, 11,
    11, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12,
    12, 12, 12, 12, 12, 7, 10, 10, 9, 9, 9, 9,
    9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
    9, 9, 9, 9, 9, 8, 8, 8, 8, 8, 8, 8,
    8, 8, 8, 8, 8, 8, 7, 7, 7, 7, 7, 7,
    7, 7, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
    5, 5, 5, 4, 2, 3, 4, 4,
    ], 12);
  private static readonly int[] _Luma = _FromCodes(
    [3, 5, 4, 9, 3, 7, 2, 11, 2, 3, 5, 10, 4, 8, 6, 3],
    [4, 5, 5, 4, 5, 4, 6, 4, 5, 6, 4, 4, 4, 4, 4, 2], 6);

  internal static int Chroma(ref Imm4BitReader reader) => _Read(ref reader, _Chroma, 6);
  internal static int Mode(ref Imm4BitReader reader) => _Read(ref reader, _Mode, 9);
  internal static int Coefficient(ref Imm4BitReader reader) => _Read(ref reader, _Coefficients, 12);
  internal static int Luma(ref Imm4BitReader reader) => _Read(ref reader, _Luma, 6);

  private static int[] _FromLengths(int[] symbols, int[] lengths, int width) {
    var table = new int[1 << width];
    var position = 0;
    for (var i = 0; i < lengths.Length; ++i) {
      var length = Math.Abs(lengths[i]);
      var count = 1 << (width - length);
      if (lengths[i] > 0)
        Array.Fill(table, (symbols[i] << 4) | length, position, count);
      position += count;
    }
    return table;
  }

  private static int[] _FromCodes(int[] codes, int[] lengths, int width) {
    var table = new int[1 << width];
    for (var i = 0; i < lengths.Length; ++i) {
      var shift = width - lengths[i];
      Array.Fill(table, (i << 4) | lengths[i], codes[i] << shift, 1 << shift);
    }
    return table;
  }

  private static int _Read(ref Imm4BitReader reader, int[] table, int width) {
    var entry = table[reader.Peek(width)];
    var length = entry & 15;
    if (length == 0)
      throw new InvalidDataException("IMM4 uses a reserved VLC prefix.");
    reader.Read(length);
    return entry >> 4;
  }
}
