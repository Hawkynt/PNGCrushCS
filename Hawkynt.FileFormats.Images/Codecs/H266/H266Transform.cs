using System;

namespace FileFormat.Codecs.H266;

internal enum H266TransformKind : byte {
  Dct2,
  Dst7,
  Dct8,
}

/// <summary>The inverse transforms (clauses 8.7.4.1 to 8.7.4.5).</summary>
internal static class H266Transform {

  private const int _DCT_GAIN = 64;

  /// <summary>Per kind and binary logarithm of the size the matrix, one basis function after the other.</summary>
  private static readonly int[][][] _MATRICES = [_BuildDct2(), _BuildDst7(false), _BuildDst7(true)];

  /// <summary>The first sample of each of the 64 basis functions of the longest DCT-II (equation 1185).</summary>
  private static ReadOnlySpan<byte> _Dct2Column => [
    64, 91, 90, 90, 90, 90, 90, 90, 89, 88, 88, 87, 87, 86, 85, 84, 83, 83, 82, 81, 80, 79, 78, 77, 75, 73, 73, 71, 70, 69, 67, 65,
    64, 62, 61, 59, 57, 56, 54, 52, 50, 48, 46, 44, 43, 41, 38, 37, 36, 33, 31, 28, 25, 24, 22, 20, 18, 15, 13, 11, 9, 7, 4, 2,
  ];

  private static int[][] _BuildDct2() {
    var result = new int[7][];
    for (var log2 = 0; log2 < 7; ++log2) {
      var size = 1 << log2;
      var matrix = result[log2] = new int[size * size];
      for (var k = 0; k < size; ++k)
      for (var n = 0; n < size; ++n)
        matrix[k * size + n] = k == 0 ? _DCT_GAIN : _Cosine((k << (6 - log2)) * (2 * n + 1));
    }

    return result;

    // The angle counts 128ths of a half turn.
    static int _Cosine(int angle) {
      angle &= 255;
      if (angle >= 128)
        return -_Cosine(angle - 128);

      return angle == 64 ? 0 : angle > 64 ? -_Dct2Column[128 - angle] : _Dct2Column[angle];
    }
  }

  private static int[][] _BuildDst7(bool isMirrored) {
    var result = new int[7][];
    for (var log2 = 2; log2 < 6; ++log2) {
      var size = 1 << log2;
      var source = log2 switch {
        2 => H266Tables.Dst7Size4,
        3 => H266Tables.Dst7Size8,
        4 => H266Tables.Dst7Size16,
        _ => H266Tables.Dst7Size32,
      };
      var matrix = result[log2] = new int[size * size];
      for (var k = 0; k < size; ++k)
      for (var n = 0; n < size; ++n)
        matrix[k * size + n] = !isMirrored ? source[k * size + n]
          : (k & 1) == 0 ? source[k * size + size - 1 - n] : -source[k * size + size - 1 - n];
    }

    return result;
  }

  /// <summary>Turns the coefficients of a block into its residual, in place.</summary>
  /// <param name="usedWidth">How many columns hold coefficients.</param>
  /// <param name="usedHeight">How many rows hold coefficients.</param>
  internal static void Invert(
    Span<int> block, int log2Width, int log2Height, H266TransformKind horizontal, H266TransformKind vertical,
    int usedWidth, int usedHeight, int bitDepth, int range) {
    var width = 1 << log2Width;
    var height = 1 << log2Height;
    var isFlat = log2Width == 0 || log2Height == 0;
    var shift = (isFlat ? 6 : 5) + range - bitDepth;
    if (usedWidth == 1 && usedHeight == 1 && horizontal == H266TransformKind.Dct2 && vertical == H266TransformKind.Dct2) {
      var level = isFlat ? block[0] : (block[0] * _DCT_GAIN + 64) >> 7;
      block.Fill((int)(((long)level * _DCT_GAIN + (1L << (shift - 1))) >> shift));
      return;
    }

    Span<int> middle = stackalloc int[64 * 64];
    if (range > 15) {
      _InvertWide(block, log2Width, log2Height, horizontal, vertical, usedWidth, usedHeight, shift, range, middle);
      return;
    }

    ReadOnlySpan<int> source = block;
    if (log2Height > 0) {
      var matrix = _MATRICES[(int)vertical][log2Height];
      for (var y = 0; y < height; ++y) {
        var row = middle.Slice(y * width, usedWidth);
        row.Clear();
        for (var k = 0; k < usedHeight; ++k)
          H266Math.AddScaled(row, block.Slice(k * width, usedWidth), matrix[k * height + y]);
      }

      if (log2Width == 0) {
        _Round(middle[..height], shift);
        middle[..height].CopyTo(block);
        return;
      }

      for (var y = 0; y < height; ++y)
        foreach (ref var value in middle.Slice(y * width, usedWidth))
          value = H266Math.Clip((value + 64) >> 7, -(1 << range), (1 << range) - 1);
    } else {
      block[..width].CopyTo(middle);
    }

    var basis = _MATRICES[(int)horizontal][log2Width];
    for (var y = 0; y < height; ++y) {
      var row = block.Slice(y * width, width);
      row.Clear();
      for (var k = 0; k < usedWidth; ++k) {
        var factor = middle[y * width + k];
        if (factor != 0)
          H266Math.AddScaled(row, basis.AsSpan(k * width, width), factor);
      }

      _Round(row, shift);
    }
  }

  private static void _Round(Span<int> values, int shift) {
    var offset = 1 << (shift - 1);
    foreach (ref var value in values)
      value = (value + offset) >> shift;
  }

  /// <summary>The same for coefficients of more than 16 bits, whose sums need 64.</summary>
  private static void _InvertWide(
    Span<int> block, int log2Width, int log2Height, H266TransformKind horizontal, H266TransformKind vertical,
    int usedWidth, int usedHeight, int shift, int range, Span<int> middle) {
    var width = 1 << log2Width;
    var height = 1 << log2Height;
    if (log2Height == 0)
      block[..width].CopyTo(middle);
    else {
      var matrix = _MATRICES[(int)vertical][log2Height];
      var middleShift = log2Width == 0 ? shift : 7;
      for (var y = 0; y < height; ++y)
      for (var x = 0; x < usedWidth; ++x) {
        var sum = 1L << (middleShift - 1);
        for (var k = 0; k < usedHeight; ++k)
          sum += (long)block[k * width + x] * matrix[k * height + y];

        middle[y * width + x] = log2Width == 0 ? (int)(sum >> middleShift) : (int)Math.Clamp(sum >> middleShift, -(1L << range), (1L << range) - 1);
      }

      if (log2Width == 0) {
        middle[..height].CopyTo(block);
        return;
      }
    }

    var basis = _MATRICES[(int)horizontal][log2Width];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var sum = 1L << (shift - 1);
      for (var k = 0; k < usedWidth; ++k)
        sum += (long)middle[y * width + k] * basis[k * width + x];

      block[y * width + x] = (int)(sum >> shift);
    }
  }

  /// <summary>The secondary transform of the lowest frequencies (clause 8.7.4.2).</summary>
  /// <param name="mode">The intra mode after the mapping to wide angles.</param>
  internal static void InvertSecondary(Span<int> block, int log2Width, int log2Height, int mode, int index, int range) {
    var width = 1 << log2Width;
    var isLarge = log2Width >= 3 && log2Height >= 3;
    var outputs = isLarge ? 48 : 16;
    var size = isLarge ? 8 : 4;
    var inputs = log2Width == log2Height && log2Width is 2 or 3 ? 8 : 16;
    var set = mode < 0 ? 1 : H266Tables.LfnstSet[mode];
    var kernel = (isLarge ? H266Tables.Lfnst8 : H266Tables.Lfnst4).Slice((2 * set + index - 1) * 16 * outputs, 16 * outputs);
    var scan = H266Scan.Diagonal(2, 2);
    Span<int> input = stackalloc int[16];
    for (var i = 0; i < inputs; ++i)
      input[i] = block[scan.Y[i] * width + scan.X[i]];

    var isTransposed = mode > H266IntraMode.Diagonal;
    for (var i = 0; i < outputs; ++i) {
      var sum = 64L;
      for (var j = 0; j < inputs; ++j)
        sum += (long)input[j] * kernel[j * outputs + i];

      // The first four rows are whole, the others only four samples long.
      var (row, column) = i < 4 * size ? (i / size, i % size) : (4 + (i - 4 * size) / 4, i & 3);
      block[isTransposed ? column * width + row : row * width + column]
        = (int)Math.Clamp(sum >> 7, -(1L << range), (1L << range) - 1);
    }
  }
}
