using System;

namespace FileFormat.Codecs;

/// <summary>Motion and glyph tables shared by SMUSH codec 47 and SANM BL16.</summary>
internal static class SanmBlockTables {

  // FFmpeg sanm.c (LGPL-2.1-or-later); see the adjacent notice.
  private static readonly sbyte[] _Motion = [
    0, 0, -1, -43, 6, -43, -9, -42, 13, -41, -16, -40, 19, -39, -23, -36,
    26, -34, -2, -33, 4, -33, -29, -32, -9, -32, 11, -31, -16, -29, 32, -29,
    18, -28, -34, -26, -22, -25, -1, -25, 3, -25, -7, -24, 8, -24, 24, -23,
    36, -23, -12, -22, 13, -21, -38, -20, 0, -20, -27, -19, -4, -19, 4, -19,
    -17, -18, -8, -17, 8, -17, 18, -17, 28, -17, 39, -17, -12, -15, 12, -15,
    -21, -14, -1, -14, 1, -14, -41, -13, -5, -13, 5, -13, 21, -13, -31, -12,
    -15, -11, -8, -11, 8, -11, 15, -11, -2, -10, 1, -10, 31, -10, -23, -9,
    -11, -9, -5, -9, 4, -9, 11, -9, 42, -9, 6, -8, 24, -8, -18, -7,
    -7, -7, -3, -7, -1, -7, 2, -7, 18, -7, -43, -6, -13, -6, -4, -6,
    4, -6, 8, -6, -33, -5, -9, -5, -2, -5, 0, -5, 2, -5, 5, -5,
    13, -5, -25, -4, -6, -4, -3, -4, 3, -4, 9, -4, -19, -3, -7, -3,
    -4, -3, -2, -3, -1, -3, 0, -3, 1, -3, 2, -3, 4, -3, 6, -3,
    33, -3, -14, -2, -10, -2, -5, -2, -3, -2, -2, -2, -1, -2, 0, -2,
    1, -2, 2, -2, 3, -2, 5, -2, 7, -2, 14, -2, 19, -2, 25, -2,
    43, -2, -7, -1, -3, -1, -2, -1, -1, -1, 0, -1, 1, -1, 2, -1,
    3, -1, 10, -1, -5, 0, -3, 0, -2, 0, -1, 0, 1, 0, 2, 0,
    3, 0, 5, 0, 7, 0, -10, 1, -7, 1, -3, 1, -2, 1, -1, 1,
    0, 1, 1, 1, 2, 1, 3, 1, -43, 2, -25, 2, -19, 2, -14, 2,
    -5, 2, -3, 2, -2, 2, -1, 2, 0, 2, 1, 2, 2, 2, 3, 2,
    5, 2, 7, 2, 10, 2, 14, 2, -33, 3, -6, 3, -4, 3, -2, 3,
    -1, 3, 0, 3, 1, 3, 2, 3, 4, 3, 19, 3, -9, 4, -3, 4,
    3, 4, 7, 4, 25, 4, -13, 5, -5, 5, -2, 5, 0, 5, 2, 5,
    5, 5, 9, 5, 33, 5, -8, 6, -4, 6, 4, 6, 13, 6, 43, 6,
    -18, 7, -2, 7, 0, 7, 2, 7, 7, 7, 18, 7, -24, 8, -6, 8,
    -42, 9, -11, 9, -4, 9, 5, 9, 11, 9, 23, 9, -31, 10, -1, 10,
    2, 10, -15, 11, -8, 11, 8, 11, 15, 11, 31, 12, -21, 13, -5, 13,
    5, 13, 41, 13, -1, 14, 1, 14, 21, 14, -12, 15, 12, 15, -39, 17,
    -28, 17, -18, 17, -8, 17, 8, 17, 17, 18, -4, 19, 0, 19, 4, 19,
    27, 19, 38, 20, -13, 21, 12, 22, -36, 23, -24, 23, -8, 24, 7, 24,
    -3, 25, 1, 25, 22, 25, 34, 26, -18, 28, -32, 29, 16, 29, -11, 31,
    9, 32, 29, 32, -4, 33, 2, 33, -26, 34, 23, 36, -19, 39, 16, 40,
    -13, 41, 9, 42, -6, 43, 1, 43, 0, 0, 0, 0, 0, 0, 0, 0,
  ];

  private static readonly byte[] _Glyph4 = _MakeGlyphs(4,
    [0, 1, 2, 3, 3, 3, 3, 2, 1, 0, 0, 0, 1, 2, 2, 1],
    [0, 0, 0, 0, 1, 2, 3, 3, 3, 3, 2, 1, 1, 1, 2, 2]);
  private static readonly byte[] _Glyph8 = _MakeGlyphs(8,
    [0, 2, 5, 7, 7, 7, 7, 7, 7, 5, 2, 0, 0, 0, 0, 0],
    [0, 0, 0, 0, 1, 3, 4, 6, 7, 7, 7, 7, 6, 4, 3, 1]);

  public static (int X, int Y) Motion(int index) => (_Motion[index * 2], _Motion[index * 2 + 1]);

  public static ReadOnlySpan<byte> Glyph(int index, int size) =>
    (size == 8 ? _Glyph8 : _Glyph4).AsSpan(index * size * size, size * size);

  private enum Edge { Left, Top, Right, Bottom, Interior }
  private enum Direction { Left, Up, Right, Down, None }

  private static Edge _Edge(int x, int y, int size) => y == 0 ? Edge.Bottom
    : y == size - 1 ? Edge.Top : x == 0 ? Edge.Left : x == size - 1 ? Edge.Right : Edge.Interior;

  private static Direction _Direction(Edge a, Edge b) {
    if ((a == Edge.Left && b == Edge.Right) || (b == Edge.Left && a == Edge.Right)
      || (a == Edge.Bottom && b != Edge.Top) || (b == Edge.Bottom && a != Edge.Top))
      return Direction.Up;
    if ((a == Edge.Top && b != Edge.Bottom) || (b == Edge.Top && a != Edge.Bottom))
      return Direction.Down;
    if ((a == Edge.Left && b != Edge.Right) || (b == Edge.Left && a != Edge.Right))
      return Direction.Left;
    if ((a == Edge.Top && b == Edge.Bottom) || (b == Edge.Top && a == Edge.Bottom)
      || (a == Edge.Right && b != Edge.Left) || (b == Edge.Right && a != Edge.Left))
      return Direction.Right;
    return Direction.None;
  }

  private static byte[] _MakeGlyphs(int size, ReadOnlySpan<byte> xs, ReadOnlySpan<byte> ys) {
    var result = new byte[256 * size * size];
    for (var a = 0; a < 16; ++a)
      for (var b = 0; b < 16; ++b) {
        var direction = _Direction(_Edge(xs[a], ys[a], size), _Edge(xs[b], ys[b], size));
        var distance = Math.Max(Math.Abs(xs[a] - xs[b]), Math.Abs(ys[a] - ys[b]));
        var glyph = result.AsSpan((a * 16 + b) * size * size, size * size);
        for (var p = 0; p <= distance; ++p) {
          var x = distance == 0 ? xs[a] : (xs[a] * p + xs[b] * (distance - p) + distance / 2) / distance;
          var y = distance == 0 ? ys[a] : (ys[a] * p + ys[b] * (distance - p) + distance / 2) / distance;
          switch (direction) {
            case Direction.Up:
              for (var row = y; row >= 0; --row)
                glyph[row * size + x] = 1;
              break;
            case Direction.Down:
              for (var row = y; row < size; ++row)
                glyph[row * size + x] = 1;
              break;
            case Direction.Left:
              for (var col = x; col >= 0; --col)
                glyph[y * size + col] = 1;
              break;
            case Direction.Right:
              for (var col = x; col < size; ++col)
                glyph[y * size + col] = 1;
              break;
          }
        }
      }
    return result;
  }
}
