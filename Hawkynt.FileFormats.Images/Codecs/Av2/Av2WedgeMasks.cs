using System;
using System.Threading;

namespace FileFormat.Codecs.Av2;

/// <summary>The masks that split a block along a slanted line; each is worked out when a block first asks for it.</summary>
internal static class Av2WedgeMasks {
  private const int _MasterSize = 128;
  private const int _Types = 68;

  private static readonly byte[]?[] _masks = new byte[]?[29 * 2 * _Types];

  /// <summary>Weights of the first prediction, row by row, 0 to 64.</summary>
  internal static byte[] Get(int blockSize, bool isFlipped, int index) {
    ref var slot = ref _masks[(blockSize * 2 + (isFlipped ? 1 : 0)) * _Types + index];
    var known = Volatile.Read(ref slot);
    if (known != null)
      return known;

    var result = _Create(blockSize, isFlipped, index);
    Volatile.Write(ref slot, result);
    return result;
  }

  private static byte[] _Create(int blockSize, bool isFlipped, int index) {
    var width = Av2Tables.BlockWidth[blockSize];
    var height = Av2Tables.BlockHeight[blockSize];
    var isSharp = blockSize <= Av2Constants.Block16x16;
    var angle = _Codebook[index * 3];
    var left = _MasterSize / 2 - ((_Codebook[index * 3 + 1] * width) >> 3);
    var top = _MasterSize / 2 - ((_Codebook[index * 3 + 2] * height) >> 3);
    var result = new byte[width * height];
    for (var row = 0; row < height; ++row)
      for (var column = 0; column < width; ++column) {
        var distance = (((left + column) << 1) - _MasterSize + 1) * _Cosines[angle] + (((top + row) << 1) - _MasterSize + 1) * _Sines[angle];
        if (isSharp)
          distance *= 2;
        distance = Math.Clamp(distance, -31, 31);
        var weight = (distance >= 0 ? _PositiveWeights[distance] : 16 - _PositiveWeights[-distance]) << 2;
        result[row * width + column] = (byte)(isFlipped ? 64 - weight : weight);
      }

    return result;
  }

  private static ReadOnlySpan<sbyte> _Cosines => [4, 4, 4, 2, 2, 0, -2, -2, -4, -4, -4, -4, -4, -2, -2, 0, 2, 2, 4, 4];

  private static ReadOnlySpan<sbyte> _Sines => [0, -1, -2, -2, -4, -4, -4, -2, -2, -1, 0, 1, 2, 2, 4, 4, 4, 2, 2, 1];

  private static ReadOnlySpan<byte> _PositiveWeights => [
    8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 12, 13, 13, 13, 14, 14, 14, 14, 14, 15, 15, 15, 15, 15, 15, 15, 15, 15, 16, 16, 16, 16,
  ];

  /// <summary>Angle and offsets in eighths of the block, three values per mask.</summary>
  private static ReadOnlySpan<byte> _Codebook => [
    0, 5, 4, 0, 6, 4, 0, 7, 4, 1, 4, 4, 1, 5, 4, 1, 6, 4, 1, 7, 4, 2, 4, 4,
    2, 5, 4, 2, 6, 4, 2, 7, 4, 3, 4, 4, 3, 5, 4, 3, 6, 4, 3, 7, 4, 4, 4, 4,
    4, 4, 3, 4, 4, 2, 4, 4, 1, 5, 4, 3, 5, 4, 2, 5, 4, 1, 6, 4, 4, 6, 4, 3,
    6, 4, 2, 6, 4, 1, 7, 4, 4, 7, 3, 4, 7, 2, 4, 7, 1, 4, 8, 4, 4, 8, 3, 4,
    8, 2, 4, 8, 1, 4, 9, 4, 4, 9, 3, 4, 9, 2, 4, 9, 1, 4, 10, 3, 4, 10, 2, 4,
    10, 1, 4, 11, 3, 4, 11, 2, 4, 11, 1, 4, 12, 3, 4, 12, 2, 4, 12, 1, 4, 13, 3, 4,
    13, 2, 4, 13, 1, 4, 14, 4, 5, 14, 4, 6, 14, 4, 7, 15, 4, 5, 15, 4, 6, 15, 4, 7,
    16, 4, 5, 16, 4, 6, 16, 4, 7, 17, 5, 4, 17, 6, 4, 17, 7, 4, 18, 5, 4, 18, 6, 4,
    18, 7, 4, 19, 5, 4, 19, 6, 4, 19, 7, 4,
  ];
}
