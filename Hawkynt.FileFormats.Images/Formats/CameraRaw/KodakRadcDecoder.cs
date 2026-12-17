using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Kodak RADC entropy and mosaic reconstruction, shared by QuickTake 150 and Kodak raws.</summary>
internal static class KodakRadcDecoder {

  // Successive (code length, signed symbol) pairs in each of 18 prefix tables.
  private static readonly sbyte[] _Codes = [
    1, 1, 2, 3, 3, 4, 4, 2, 5, 7, 6, 5, 7, 6, 7, 8,
    1, 0, 2, 1, 3, 3, 4, 4, 5, 2, 6, 7, 7, 6, 8, 5,
    8, 8, 2, 1, 2, 3, 3, 0, 3, 2, 3, 4, 4, 6, 5, 5,
    6, 7, 6, 8, 2, 0, 2, 1, 2, 3, 3, 2, 4, 4, 5, 6,
    6, 7, 7, 5, 7, 8, 2, 1, 2, 4, 3, 0, 3, 2, 3, 3,
    4, 7, 5, 5, 6, 6, 6, 8, 2, 3, 3, 1, 3, 2, 3, 4,
    3, 5, 3, 6, 4, 7, 5, 0, 5, 8, 2, 3, 2, 6, 3, 0,
    3, 1, 4, 4, 4, 5, 4, 7, 5, 2, 5, 8, 2, 4, 2, 7,
    3, 3, 3, 6, 4, 1, 4, 2, 4, 5, 5, 0, 5, 8, 2, 6,
    3, 1, 3, 3, 3, 5, 3, 7, 3, 8, 4, 0, 5, 2, 5, 4,
    2, 0, 2, 1, 3, 2, 3, 3, 4, 4, 4, 5, 5, 6, 5, 7,
    4, 8, 1, 0, 2, 2, 2, -2, 1, -3, 1, 3, 2, -17, 2, -5,
    2, 5, 2, 17, 2, -7, 2, 2, 2, 9, 2, 18, 2, -18, 2, -9,
    2, -2, 2, 7, 2, -28, 2, 28, 3, -49, 3, -9, 3, 9, 4, 49,
    5, -79, 5, 79, 2, -1, 2, 13, 2, 26, 3, 39, 4, -16, 5, 55,
    6, -37, 6, 76, 2, -26, 2, -13, 2, 1, 3, -39, 4, 16, 5, -55,
    6, -76, 6, 37,
  ];
  private static readonly ushort[] _Huffman = _BuildHuffman();
  private static readonly ushort[] _Curve = _BuildCurve();

  private static ushort[] _BuildHuffman() {
    var lookup = new ushort[18 * 256];
    var at = 0;
    for (var i = 0; i < _Codes.Length; i += 2) {
      var length = _Codes[i];
      var token = unchecked((byte)_Codes[i + 1]);
      var count = 256 >> length;
      Array.Fill(lookup, (ushort)((length << 8) | token), at, count);
      at += count;
    }
    return lookup;
  }

  private static ushort[] _BuildCurve() {
    int[] points = [0, 0, 1280, 1344, 2320, 3616, 3328, 8000, 4095, 16383, 65535, 16383];
    var result = new ushort[65536];
    for (var i = 2; i < points.Length; i += 2)
      for (var x = points[i - 2]; x <= points[i]; ++x)
        result[x] = (ushort)((float)(x - points[i - 2]) / (points[i] - points[i - 2]) * (points[i + 1] - points[i - 1]) + points[i - 1] + 0.5f);
    return result;
  }

  private static int _Token(ref RawMsbBitReader bits, int tree) {
    var entry = _Huffman[tree * 256 + bits.Peek(8)];
    bits.Consume(entry >> 8);
    return unchecked((sbyte)entry);
  }

  private static int _Predict(short[,] plane, int y, int x, bool green)
    => green ? (plane[y - 1, x + 1] + 2 * plane[y - 1, x] + plane[y, x + 1]) / 4
      : (plane[y - 1, x] + plane[y, x + 1]) / 2;

  private static void _Block(ref RawMsbBitReader bits, short[,] plane, int column, int tree, int scale, bool green, int absoluteBits) {
    for (var y = 1; y < 3; ++y)
      for (var x = column + 1; x >= column; --x) {
        var value = tree == 8
          ? ((bits.Read(absoluteBits) << (8 - absoluteBits)) | (1 << (7 - absoluteBits))) * scale
          : _Predict(plane, y, x, green) + (tree == 0 ? 0 : _Token(ref bits, tree + 10) * 16);
        plane[y, x] = unchecked((short)value);
      }
  }

  public static ushort[] Decode(ReadOnlySpan<byte> payload, int width, int height, int absoluteBits = 5) {
    if (width <= 0 || width > 768 || width % 4 != 0 || height <= 0 || height > 512 || height % 4 != 0 || absoluteBits is not (5 or 6))
      throw new InvalidDataException("Invalid Kodak RADC geometry or sample coding.");

    var bits = new RawMsbBitReader(payload);
    var samples = new ushort[width * height];
    var half = width / 2;
    var planes = new short[3][,];
    for (var c = 0; c < 3; ++c) {
      var plane = planes[c] = new short[3, half + 2];
      for (var y = 0; y < 3; ++y)
        for (var x = 0; x < half + 2; ++x)
          plane[y, x] = 2048;
    }

    Span<int> previousScale = stackalloc int[3] { 16, 16, 16 };
    Span<int> scales = stackalloc int[3];
    for (var row = 0; row < height; row += 4) {
      for (var c = 0; c < 3; ++c) {
        scales[c] = bits.Read(6);
        if (scales[c] == 0)
          throw new InvalidDataException("Kodak RADC multiplier is zero.");
      }

      for (var c = 0; c < 3; ++c) {
        var plane = planes[c];
        var scale = scales[c];
        var green = c == 0;
        var factor = ((0x1000000 / previousScale[c] + 0x7ff) >> 12) * scale;
        var shift = factor > 65564 ? 10 : 12;
        var rounding = (1 << (shift - 1)) - 1;
        factor <<= 12 - shift;
        for (var y = 0; y < 3; ++y)
          for (var x = 0; x < half + 2; ++x)
            plane[y, x] = unchecked((short)(Math.Min(int.MaxValue, (long)plane[y, x] * factor + rounding) >> shift));
        previousScale[c] = scale;

        for (var pass = 0; pass < (green ? 2 : 1); ++pass) {
          plane[1, half] = plane[2, half] = (short)(scale << 7);
          var tree = 1;
          var column = half;
          while (column > 0) {
            tree = _Token(ref bits, tree);
            if (tree != 0) {
              column -= 2;
              _Block(ref bits, plane, column, tree, scale, green, absoluteBits);
              continue;
            }

            int repetitions;
            do {
              repetitions = column > 2 ? _Token(ref bits, 9) + 1 : 1;
              for (var rep = 0; rep < Math.Min(8, repetitions) && column > 0; ++rep) {
                column -= 2;
                _Block(ref bits, plane, column, 0, scale, green, absoluteBits);
                if ((rep & 1) == 0)
                  continue;
                var step = _Token(ref bits, 10) * 16;
                for (var y = 1; y < 3; ++y)
                  for (var x = column; x <= column + 1; ++x)
                    plane[y, x] = unchecked((short)(plane[y, x] + step));
              }
            } while (repetitions == 9 && column > 0);
          }

          for (var y = 0; y < 2; ++y)
            for (var x = 0; x < half; ++x) {
              var value = (ushort)Math.Max(0, (plane[y + 1, x] << 4) / scale);
              var targetY = green ? row + pass * 2 + y : row + y * 2 + c - 1;
              var targetX = green ? x * 2 + y : x * 2 + 2 - c;
              samples[targetY * width + targetX] = value;
            }

          var offset = green ? 1 : 0;
          for (var x = 0; x < half + 2 - offset; ++x)
            plane[0, x + offset] = plane[2, x];
        }
      }

      for (var y = row; y < row + 4; ++y)
        for (var x = 1 - (y & 1); x < width; x += 2) {
          var at = y * width;
          var left = x > 0 ? x - 1 : x + 1;
          var right = x + 1 < width ? x + 1 : x - 1;
          var value = (samples[at + x] - 2048) * 2 + (samples[at + left] + samples[at + right]) / 2;
          samples[at + x] = unchecked((ushort)Math.Max(0, value));
        }
    }

    for (var i = 0; i < samples.Length; ++i)
      samples[i] = _Curve[samples[i]];
    return samples;
  }
}
