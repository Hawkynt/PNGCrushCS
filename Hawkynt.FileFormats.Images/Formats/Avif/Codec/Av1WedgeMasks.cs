using System;

namespace FileFormat.Avif.Codec;

/// <summary>The wedge masks of AV1 7.11.3.11, built once per block size.</summary>
internal static class Av1WedgeMasks {

  private const int _MASTER_SIZE = 64;
  private const int _WEDGE_TYPES = 16;
  private const int _HORIZONTAL = 0;
  private const int _VERTICAL = 1;
  private const int _OBLIQUE_27 = 2;
  private const int _OBLIQUE_63 = 3;
  private const int _OBLIQUE_117 = 4;
  private const int _OBLIQUE_153 = 5;

  private static readonly byte[][] _MASTERS = _BuildMasters();
  private static readonly byte[]?[] _MASKS = new byte[]?[Av1Constants.BlockSizesAll];

  /// <summary>The weights of the first prediction for a block, row by row without gaps.</summary>
  public static ReadOnlySpan<byte> Get(Av1BlockSize blockSize, int sign, int index) {
    var area = Av1StructureTables.BlockWidth[(int)blockSize] * Av1StructureTables.BlockHeight[(int)blockSize];
    var masks = _MASKS[(int)blockSize] ??= _Build(blockSize);
    return masks.AsSpan((sign * _WEDGE_TYPES + index) * area, area);
  }

  private static byte[][] _BuildMasters() {
    var result = new byte[6][];
    for (var i = 0; i < result.Length; ++i)
      result[i] = new byte[_MASTER_SIZE * _MASTER_SIZE];

    for (var i = 0; i < _MASTER_SIZE; ++i) {
      var isEven = (i & 1) == 0;
      var shift = _MASTER_SIZE / 4 - (i + 1) / 2;
      var slope = isEven ? Av1InterTables.WedgeMasterObliqueEven : Av1InterTables.WedgeMasterObliqueOdd;
      for (var j = 0; j < _MASTER_SIZE; ++j) {
        var oblique = slope[Math.Clamp(j - shift, 0, _MASTER_SIZE - 1)];
        var vertical = Av1InterTables.WedgeMasterVertical[j];
        result[_OBLIQUE_63][i * _MASTER_SIZE + j] = oblique;
        result[_OBLIQUE_27][j * _MASTER_SIZE + i] = oblique;
        result[_OBLIQUE_117][i * _MASTER_SIZE + _MASTER_SIZE - 1 - j] = (byte)(64 - oblique);
        result[_OBLIQUE_153][(_MASTER_SIZE - 1 - j) * _MASTER_SIZE + i] = (byte)(64 - oblique);
        result[_VERTICAL][i * _MASTER_SIZE + j] = vertical;
        result[_HORIZONTAL][j * _MASTER_SIZE + i] = vertical;
      }
    }

    return result;
  }

  private static byte[] _Build(Av1BlockSize blockSize) {
    int width = Av1StructureTables.BlockWidth[(int)blockSize];
    int height = Av1StructureTables.BlockHeight[(int)blockSize];
    var area = width * height;
    var shape = height > width ? 0 : height < width ? 1 : 2;
    var result = new byte[2 * _WEDGE_TYPES * area];
    for (var wedge = 0; wedge < _WEDGE_TYPES; ++wedge) {
      var code = Av1InterTables.WedgeCodebook.AsSpan((shape * _WEDGE_TYPES + wedge) * 3, 3);
      var master = _MASTERS[code[0]];
      var start = (_MASTER_SIZE / 2 - ((code[2] * height) >> 3)) * _MASTER_SIZE
        + _MASTER_SIZE / 2 - ((code[1] * width) >> 3);

      var sum = 0;
      for (var i = 0; i < width; ++i)
        sum += master[start + i];
      for (var i = 1; i < height; ++i)
        sum += master[start + i * _MASTER_SIZE];
      var average = (sum + (width + height - 1) / 2) / (width + height - 1);
      var flipped = average < 32 ? 1 : 0;

      var same = result.AsSpan((flipped * _WEDGE_TYPES + wedge) * area, area);
      var inverse = result.AsSpan(((1 - flipped) * _WEDGE_TYPES + wedge) * area, area);
      for (var i = 0; i < height; ++i)
        for (var j = 0; j < width; ++j) {
          var value = master[start + i * _MASTER_SIZE + j];
          same[i * width + j] = value;
          inverse[i * width + j] = (byte)(64 - value);
        }
    }

    return result;
  }
}
