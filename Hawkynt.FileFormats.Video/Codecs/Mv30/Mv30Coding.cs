using System;
using System.IO;
using FileFormat.Codecs.Mpeg;

namespace FileFormat.Codecs;

// Derived from FFmpeg libavcodec/mv30.c (Copyright 2020 Paul B Mahol)
// and libavcodec/aandcttab.c, LGPL-2.1-or-later. See THIRD-PARTY-NOTICE.Mv30.txt.
internal static class Mv30Coding {

  private static ReadOnlySpan<byte> _Luma => [
    12,12,15,19,25,34,40,48, 12,12,18,22,27,44,47,46,
    17,18,21,26,35,46,52,47, 18,20,24,28,40,61,59,51,
    20,24,32,43,50,72,72,63, 25,31,42,48,58,72,81,75,
    38,46,54,61,71,84,88,85, 50,61,65,68,79,78,86,91,
  ];

  private static ReadOnlySpan<byte> _Chroma => [
    12,16,24,47,99,99,99,99, 16,21,26,66,99,99,99,99,
    24,26,56,99,99,99,99,99, 47,66,99,99,99,99,99,99,
    99,99,99,99,99,99,99,99, 99,99,99,99,99,99,99,99,
    99,99,99,99,99,99,99,99, 99,99,99,99,99,99,99,99,
  ];

  private static ReadOnlySpan<ushort> _Aan => [
    16384,22725,21407,19266,16384,12873,8867,4520,
    22725,31521,29692,26722,22725,17855,12299,6270,
    21407,29692,27969,25172,21407,16819,11585,5906,
    19266,26722,25172,22654,19266,15137,10426,5315,
    16384,22725,21407,19266,16384,12873,8867,4520,
    12873,17855,16819,15137,12873,10114,6967,3552,
    8867,12299,11585,10426,8867,6967,4799,2446,
    4520,6270,5906,5315,4520,3552,2446,1247,
  ];

  internal static ReadOnlySpan<byte> Scan => [
    0,1,8,9,16,2,3,10,17,24,32,25,18,11,4,5,
    12,19,26,33,40,48,41,34,27,20,13,6,7,14,21,28,
    35,42,49,56,57,50,43,36,29,22,15,23,30,37,44,51,
    58,59,52,45,38,31,39,46,53,60,61,54,47,55,62,63,
  ];

  private static ReadOnlySpan<byte> _Lengths => [2,2,3,3,3,4,5,6,7,8,9,9];
  private static ReadOnlySpan<ushort> _Codes => [0,1,4,5,6,14,30,62,126,254,510,511];

  internal static int QuantStep(int quality, bool chroma, int index) {
    var factor = quality < 50 ? 5000 / Math.Max(quality, 1) : 200 - Math.Min(quality, 100) * 2;
    return Math.Clamp(((chroma ? _Chroma : _Luma)[index] * factor + 50) / 100, 1, 32767);
  }

  internal static int[] QuantTable(int quality, bool chroma) {
    var table = new int[64];
    for (var i = 0; i < table.Length; ++i)
      table[i] = unchecked((short)((_Aan[i] * QuantStep(quality, chroma, i) + 2048) >> 12));
    return table;
  }

  internal static int[] ReadValues(ref MpegBitReader reader, int count) {
    var values = new int[count];
    for (var i = 0; i < count;) {
      var code = 0;
      var symbol = -1;
      for (var length = 1; length <= 9 && symbol < 0; ++length) {
        code = (code << 1) | reader.ReadBit();
        for (var n = 0; n < _Lengths.Length; ++n)
          if (_Lengths[n] == length && _Codes[n] == code) {
            symbol = n;
            break;
          }
      }

      if (symbol < 0)
        throw new InvalidDataException("Invalid MV30 coefficient code.");
      if (symbol == 0) {
        var large = reader.ReadBit() != 0;
        var run = reader.ReadBits(large ? 6 : 3) + (large ? 9 : 1);
        if (run > count - i)
          throw new InvalidDataException("MV30 zero run exceeds its coefficient partition.");
        i += run;
      } else {
        var negative = reader.ReadBit() != 0;
        var magnitude = (1 << (symbol - 1)) + reader.ReadBits(symbol - 1);
        values[i++] = negative ? -magnitude : magnitude;
      }
    }

    return values;
  }

  internal static void WriteValues(MpegBitWriter writer, ReadOnlySpan<int> values) {
    for (var i = 0; i < values.Length;) {
      var value = values[i++];
      if (value == 0) {
        var run = 1;
        while (run < 72 && i < values.Length && values[i] == 0) {
          ++run;
          ++i;
        }

        writer.WriteBits(0, 2);
        writer.WriteBit(run > 8 ? 1 : 0);
        writer.WriteBits(run > 8 ? run - 9 : run - 1, run > 8 ? 6 : 3);
        continue;
      }

      var magnitude = Math.Abs(value);
      if (magnitude > 2047)
        throw new InvalidDataException("MV30 coefficient exceeds its signed magnitude alphabet.");
      var symbol = 1;
      for (var n = magnitude; n > 1; n >>= 1)
        ++symbol;
      writer.WriteBits(_Codes[symbol], _Lengths[symbol]);
      writer.WriteBit(value < 0 ? 1 : 0);
      writer.WriteBits(magnitude - (1 << (symbol - 1)), symbol - 1);
    }
  }

  internal static void Inverse(Span<int> block) {
    for (var x = 0; x < 8; ++x)
      _InverseLine(block[x..], 8);
    for (var y = 0; y < 8; ++y)
      _InverseLine(block[(y * 8)..], 1);
  }

  // The format uses the AAN butterfly with signed arithmetic shifts after wrapping products.
  private static void _InverseLine(Span<int> b, int s) {
    unchecked {
      var even0 = b[0] + b[4*s];
      var even1 = b[0] - b[4*s];
      var even2 = b[2*s] + b[6*s];
      var even3 = ((b[2*s] - b[6*s]) * 362 >> 8) - even2;
      var a = even0 + even2;
      var d = even0 - even2;
      var c = even1 - even3;
      var e = even1 + even3;
      var odd0 = b[5*s] + b[3*s];
      var odd1 = b[5*s] - b[3*s];
      var odd2 = b[s] + b[7*s];
      var odd3 = b[s] - b[7*s];
      var f = odd0 + odd2;
      var g = (odd3 + odd1) * 473 >> 8;
      var h = (odd1 * -669 >> 8) - f + g;
      var j = ((odd2 - odd0) * 362 >> 8) - h;
      var k = (odd3 * 277 >> 8) - g + j;
      b[0] = a + f;
      b[s] = e + h;
      b[2*s] = c + j;
      b[3*s] = d - k;
      b[4*s] = d + k;
      b[5*s] = c - j;
      b[6*s] = e - h;
      b[7*s] = a - f;
    }
  }
}
