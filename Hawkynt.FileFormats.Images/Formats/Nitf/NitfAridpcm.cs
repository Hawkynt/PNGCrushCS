using System;
using System.IO;

namespace FileFormat.Nitf;

/// <summary>Decodes ARIDPCM, adaptive recursive interpolated differential pulse code modulation (IC = C2), at 0.75 bits a pixel.</summary>
/// <remarks>
/// Converted from GDAL's <c>nitfaridpcm.cpp</c> (MIT), which follows MIL-STD-188-197. A picture is cut into squares of
/// eight by eight. Two bits for each say how busy it is, and with that how many bits its samples get. A square starts
/// with its lower right sample, and every further one is the mean of its neighbours that are known already and a
/// difference from a table, on a grid that gets finer in three steps.
/// </remarks>
internal static class NitfAridpcm {

  private const int _SQUARE = 8;

  /// <summary>How many bits a square has.</summary>
  private static readonly int[] _squareBits = [23, 47, 74, 173];

  /// <summary>How many bits a sample of each of the four levels has, by how busy the square is.</summary>
  private static readonly int[][] _sampleBits = [[8, 5, 0, 0], [8, 5, 2, 0], [8, 6, 4, 0], [8, 7, 4, 2]];

  /// <summary>How many samples precede those of a level.</summary>
  private static readonly int[] _levelStart = [0, 1, 4, 16];

  /// <summary>The place of a sample in the code by its column, and by its row within that, both from the lower right.</summary>
  private static readonly byte[] _order = [
    1, 18, 6, 30, 3, 42, 12, 54,
    17, 19, 29, 31, 41, 43, 53, 55,
    5, 21, 7, 33, 11, 45, 13, 57,
    20, 22, 32, 34, 44, 46, 56, 58,
    2, 24, 9, 36, 4, 48, 15, 60,
    23, 25, 35, 37, 47, 49, 59, 61,
    8, 27, 10, 39, 14, 51, 16, 63,
    26, 28, 38, 40, 50, 52, 62, 64,
  ];

  /// <summary>The differences of the second level, by how busy the square is.</summary>
  /// <remarks>
  /// GDAL lists 31 of the 32 differences of calm squares and has a 0 at the end. That the missing one is the 10 is a
  /// conclusion: the positive half then mirrors the negative one, and the dark smears are gone from the ends of the scale.
  /// </remarks>
  private static readonly short[][] _differences2 = [
    [-71, -49, -38, -32, -27, -23, -20, -17, -14, -12, -10, -8, -6, -4, -3, -1, 1, 2, 4, 6, 8, 10, 12, 14, 16, 19, 22, 26, 31, 37, 46, 72],
    [-71, -49, -38, -32, -27, -23, -20, -17, -14, -12, -10, -8, -6, -4, -3, -1, 1, 2, 4, 6, 8, 10, 12, 14, 16, 19, 22, 26, 31, 37, 46, 72],
    [
      -109, -82, -68, -59, -52, -46, -41, -37, -33, -30, -27, -25, -22, -20, -18, -16, -15, -13, -11, -10,
      -9, -8, -7, -6, -5, -4, -3, -2, -1, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10,
      11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 24, 26, 28, 31, 35, 38, 42, 47, 52,
      60, 69, 85, 118,
    ],
    [
      -159, -134, -122, -113, -106, -100, -94, -88, -83, -79, -76, -72, -69, -66, -63, -61, -58, -56, -54, -52,
      -50, -48, -47, -45, -43, -42, -40, -39, -37, -36, -35, -33, -32, -31, -30, -29, -28, -27, -25, -24,
      -23, -22, -21, -20, -19, -18, -17, -16, -15, -14, -13, -12, -11, -10, -9, -8, -7, -6, -5, -4,
      -3, -2, -1, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16,
      17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36,
      37, 38, 39, 40, 41, 42, 43, 45, 48, 52, 56, 60, 64, 68, 73, 79, 85, 92, 100, 109,
      118, 130, 144, 159, 177, 196, 217, 236,
    ],
  ];

  /// <summary>The differences of the third level.</summary>
  private static readonly short[][] _differences3 = [
    [],
    [-24, -6, 6, 24],
    [-68, -37, -23, -15, -9, -6, -3, -1, 1, 4, 7, 10, 16, 24, 37, 70],
    [-117, -72, -50, -36, -25, -17, -10, -5, -1, 3, 7, 14, 25, 45, 82, 166],
  ];

  /// <summary>The differences of the fourth level.</summary>
  private static readonly short[][] _differences4 = [
    [],
    [],
    [],
    [-47, -8, 4, 43],
  ];

  private static readonly short[][][] _differences = [[], _differences2, _differences3, _differences4];

  public static byte[] Decode(ReadOnlySpan<byte> data, int width, int height) {
    var (across, down) = ((width + _SQUARE - 1) / _SQUARE, (height + _SQUARE - 1) / _SQUARE);
    var stride = across * _SQUARE;
    if ((long)across * down * (2 + _squareBits[0]) > data.Length * 8L)
      throw new InvalidDataException($"An ARIDPCM image of {width}x{height} pixels does not fit into {data.Length} bytes.");

    var picture = new byte[stride * down * _SQUARE];
    Span<int> grid = stackalloc int[9 * 9];
    var position = across * down * 2;
    for (var square = 0; square < across * down; ++square) {
      var (column, row) = (square % across, square / across);
      var busy = _Bits(data, square * 2, 2);
      _Square(data, position, busy, picture, stride, column, row, grid);
      position += _squareBits[busy];
    }

    var result = new byte[width * height];
    for (var y = 0; y < height; ++y)
      picture.AsSpan(y * stride, width).CopyTo(result.AsSpan(y * width));

    return result;
  }

  private static int _Bits(ReadOnlySpan<byte> data, int first, int count) {
    if (first + count > data.Length * 8)
      throw new InvalidDataException("The ARIDPCM image ends within a square.");

    var result = 0;
    for (var i = first; i < first + count; ++i)
      result = result << 1 | data[i >> 3] >> 7 - (i & 7) & 1;

    return result;
  }

  /// <summary>Decodes a square into a grid that has one more row and column, for the edges of the squares above and to the left.</summary>
  /// <remarks>Rows and columns of the grid count from the lower right.</remarks>
  private static void _Square(ReadOnlySpan<byte> data, int position, int busy, byte[] picture, int stride, int column, int row, Span<int> grid) {
    var corner = row * _SQUARE * stride + column * _SQUARE;
    var first = _Bits(data, position, _sampleBits[busy][0]);
    grid[0] = first;
    for (var i = 0; i <= _SQUARE; i += 2) {
      grid[i * 9 + 8] = column > 0 && i < _SQUARE ? picture[corner + (_SQUARE - 1 - i) * stride - 1] : first;
      grid[8 * 9 + i] = row > 0 && i < _SQUARE ? picture[corner - stride + _SQUARE - 1 - i] : first;
    }

    grid[8 * 9 + 8] = column > 0 && row > 0 ? picture[corner - stride - 1] : first;

    for (var step = 4; step > 0; step >>= 1) {
      for (var i = 0; i < _SQUARE; i += 2 * step)
        for (var j = 0; j < _SQUARE; j += 2 * step) {
          var (here, left, above, both) = (grid[i * 9 + j], grid[i * 9 + j + 2 * step], grid[(i + 2 * step) * 9 + j], grid[(i + 2 * step) * 9 + j + 2 * step]);
          var (leftValue, aboveValue, bothValue) = ((here + left) / 2, (here + above) / 2, (here + left + above + both) / 4);
          grid[i * 9 + j + step] = leftValue + _Difference(data, position, busy, i, j + step);
          grid[(i + step) * 9 + j] = aboveValue + _Difference(data, position, busy, i + step, j);
          grid[(i + step) * 9 + j + step] = bothValue + _Difference(data, position, busy, i + step, j + step);
        }

      // At the edge of the picture, the square is its own neighbour.
      for (var i = step; i < _SQUARE; i += 2 * step) {
        if (column == 0)
          grid[i * 9 + 8] = grid[i * 9];
        if (row == 0)
          grid[8 * 9 + i] = grid[i];
      }
    }

    for (var i = 0; i < _SQUARE; ++i)
      for (var j = 0; j < _SQUARE; ++j)
        picture[corner + (_SQUARE - 1 - i) * stride + _SQUARE - 1 - j] = (byte)Math.Clamp(grid[i * 9 + j], 0, 255);
  }

  private static int _Difference(ReadOnlySpan<byte> data, int position, int busy, int i, int j) {
    var place = _order[i + j * _SQUARE] - 1;
    var level = place < 4 ? 1 : place < 16 ? 2 : 3;
    var bits = _sampleBits[busy];
    if (bits[level] == 0)
      return 0;

    position += (place - _levelStart[level]) * bits[level];
    for (var l = 0; l < level; ++l)
      position += bits[l] * (l == 0 ? 1 : _levelStart[l + 1] - _levelStart[l]);

    return _differences[level][busy][_Bits(data, position, bits[level])];
  }
}
