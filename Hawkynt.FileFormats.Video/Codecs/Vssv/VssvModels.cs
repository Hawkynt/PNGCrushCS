using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.Vssv;

/// <summary>The fixed tables of the macroblock layer (SPEC.md §3.2, §3.8, §3.9), copied as the vendor codec holds them.</summary>
internal static class VssvTables {

  /// <summary>The zig-zag scan of an 8x8 block, as raster positions.</summary>
  internal static readonly byte[] Scan8 = [
    0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6,
    7, 14, 21, 28, 35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31,
    39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
  ];

  /// <summary>The zig-zag scan of a 4x4 block, as raster positions.</summary>
  internal static readonly byte[] Scan4 = [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

  /// <summary>The starting frequency of the zero symbol of each 8x8 level-class model, by raster position.</summary>
  internal static readonly byte[] ZeroFrequency8 = [
    1, 2, 2, 4, 4, 4, 4, 4, 2, 2, 4, 4, 4, 4, 4, 4, 2, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
    4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
  ];

  /// <summary>The starting frequency of the zero symbol of each 4x4 level-class model, by raster position.</summary>
  internal static readonly byte[] ZeroFrequency4 = [1, 2, 2, 4, 2, 2, 4, 4, 2, 4, 4, 4, 4, 4, 4, 4];

  /// <summary>Which of the 22 magnitude models an 8x8 raster position uses.</summary>
  internal static readonly byte[] MagnitudeClass8 = [
    0, 1, 3, 6, 13, 13, 15, 15, 2, 4, 7, 10, 13, 13, 15, 15, 5, 8, 11, 11, 16, 16, 19, 19,
    9, 12, 11, 11, 16, 16, 21, 21, 14, 14, 17, 17, 21, 21, 21, 21, 14, 14, 17, 17, 21, 21, 21, 21,
    18, 18, 20, 21, 21, 21, 21, 21, 18, 18, 20, 21, 21, 21, 21, 21,
  ];

  /// <summary>The smallest magnitude of each magnitude symbol.</summary>
  internal static readonly short[] MagnitudeBase = [2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 16, 24, 40, 72, 136, 264, 520, 1032, 2056];

  /// <summary>The raw bits that follow each magnitude symbol.</summary>
  internal static readonly byte[] MagnitudeBits = [0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];

  /// <summary>The largest magnitude the coding can state.</summary>
  internal const int LargestMagnitude = 2056 + 2047;

  /// <summary>The dequantiser's left shift per frame quantiser.</summary>
  internal static readonly byte[] DequantiserShift = [
    2, 2, 2, 2, 3, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 4, 5, 5, 5, 5, 5, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 7,
  ];

  /// <summary>The post-transform scale per frame quantiser, in units of 2^-20.</summary>
  internal static readonly int[] DequantiserScale = [
    655904, 735328, 826432, 926304, 520016, 584240, 655808, 736672, 826496, 928400, 521328, 584232,
    655848, 736632, 826456, 924136, 518664, 584236, 651644, 736628, 819800, 924156, 518650, 577590,
    651644, 726120, 819808, 941256, 1058922, 1155178, 668791, 747471,
  ];

  /// <summary>The highest frame quantiser the dequantiser tables reach.</summary>
  internal const int LargestQuantiser = 31;

  /// <summary>Per raster position, the already-scanned neighbours and the weight each adds to the context.</summary>
  internal static readonly (int Position, int Weight)[][] Neighbours8 = _Neighbours(8, Scan8);

  internal static readonly (int Position, int Weight)[][] Neighbours4 = _Neighbours(4, Scan4);

  /// <summary>The neighbourhood rule of SPEC.md §3.8, applied to every raster position of an n x n block.</summary>
  private static (int, int)[][] _Neighbours(int n, byte[] scan) {
    var order = new int[n * n];
    for (var i = 0; i < scan.Length; ++i)
      order[scan[i]] = i;

    var result = new (int, int)[n * n][];
    for (var p = 0; p < n * n; ++p) {
      var column = p % n;
      var list = new List<(int, int)>(4);
      if (column != 0)
        list.Add((p - 1, 1));
      if (p >= n)
        list.Add((p - n, 2));
      if (p >= n && column != 0)
        list.Add((p - n - 1, 4));
      if (column != n - 1 && p >= n && order[p - n + 1] < order[p])
        list.Add((p - n + 1, 8));
      else if (column != 0 && p < n * n - n && order[p + n - 1] < order[p])
        list.Add((p + n - 1, 8));
      result[p] = [.. list];
    }
    return result;
  }
}

/// <summary>Every adaptive model of the macroblock layer, created afresh by each sequence header (SPEC.md §3.2).</summary>
internal sealed class VssvModels {

  internal const int EndOfBlock = 3;

  internal readonly VssvFrequencyModel Skip = new(2, 2, 0x40);
  internal readonly VssvFrequencyModel SkipKind = new(2, 2, 0x80);
  internal readonly VssvFrequencyModel Intra = new(2, 2, 0x20);
  internal readonly VssvFrequencyModel IntraMode = new(8, 2, 0x80);
  internal readonly VssvFrequencyModel Partition = new(7, 8, 0x200);
  internal readonly VssvFrequencyModel[] VectorClass = [new(17, 0x40, 0x2000), new(17, 0x40, 0x2000)];
  internal readonly VssvFrequencyModel[] VectorSign = [new(2, 2, 0x80), new(2, 2, 0x80)];

  /// <summary>Coded-block-pattern models: [set][21].</summary>
  internal readonly VssvFrequencyModel[][] Pattern = [_Many(21, 2, 8, 0x100), _Many(21, 2, 8, 0x100)];

  /// <summary>8x8 level classes: [set][context 0..15][raster position].</summary>
  internal readonly VssvFrequencyModel[][][] Level8 = [_Levels(8, 0x400), _Levels(8, 0x400)];

  internal readonly VssvFrequencyModel[][] Magnitude8 = [_Many(22, 19, 8, 0x800), _Many(22, 19, 8, 0x800)];

  /// <summary>4x4 level classes: [set][context 0..15][raster position].</summary>
  internal readonly VssvFrequencyModel[][][] Level4 = [_Levels(4, 0x800), _Levels(4, 0x800)];

  internal readonly VssvFrequencyModel[][] Magnitude4 = [_Many(16, 19, 8, 0x1000), _Many(16, 19, 8, 0x1000)];

  private static VssvFrequencyModel[] _Many(int models, int symbols, int increment, int limit) {
    var result = new VssvFrequencyModel[models];
    for (var i = 0; i < models; ++i)
      result[i] = new(symbols, increment, limit);
    return result;
  }

  /// <summary>The level-class models of one set, with end of block taken out where it cannot occur.</summary>
  private static VssvFrequencyModel[][] _Levels(int n, int limit) {
    var scan = n == 8 ? VssvTables.Scan8 : VssvTables.Scan4;
    var zero = n == 8 ? VssvTables.ZeroFrequency8 : VssvTables.ZeroFrequency4;
    var result = new VssvFrequencyModel[16][];
    for (var context = 0; context < 16; ++context) {
      var models = new VssvFrequencyModel[n * n];
      for (var p = 0; p < models.Length; ++p)
        models[p] = new(4, 2, limit, zero[p]);

      if (context < 8 || (context & 3) == 0) {
        int previous = scan[1];
        for (var z = 2; z < n * n; ++z) {
          int current = scan[z];
          var diagonal = previous == current - (n - 1) || previous == current + (n - 1);
          var remove = diagonal
            ? context < 8
            : (previous == current - 1 || previous == current - n) && (context & 3) == 0;
          if (remove)
            models[current].Remove(EndOfBlock);
          previous = current;
        }
      }

      result[context] = models;
    }
    return result;
  }
}
