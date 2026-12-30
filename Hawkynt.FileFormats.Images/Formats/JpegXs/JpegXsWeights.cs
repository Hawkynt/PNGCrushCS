using System;
using System.Collections.Generic;
using System.Linq;

namespace FileFormat.JpegXs;

/// <summary>The weight tables of the lossy mode.</summary>
/// <remarks>
/// The tables for five horizontal levels are those of ISO/IEC 21122-1 Annex H. Fewer levels leave
/// out the coarsest bands. A single component takes the luma column, and an alpha component repeats
/// it behind the colours.
/// </remarks>
internal static class JpegXsWeights {

  /// <summary>Marks a band that a vertically sub-sampled component does not have.</summary>
  private const byte _No = 255;

  // Three columns (luma and two colour differences) for every step, coarsest first.
  private static readonly (byte[] Gain, byte[] Priority)[] _Full = [
    ([3, 2, 2, 2, 1, 1, 2, 1, 1, 1, 0, 0, 1, 0, 0, 1, 0, 0],
      [6, 8, 7, 1, 4, 5, 12, 14, 15, 0, 2, 3, 9, 11, 10, 13, 16, 17]),
    ([4, 2, 2, 3, 2, 2, 2, 1, 1, 2, 1, 1, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0],
      [21, 1, 0, 15, 19, 18, 5, 9, 8, 14, 17, 16, 2, 4, 3, 7, 13, 11, 6, 12, 10, 20, 23, 22]),
    ([4, 3, 3, 3, 2, 2, 3, 2, 2, 2, 1, 1, 2, 1, 1, 2, 1, 1, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0],
      [12, 15, 14, 3, 11, 10, 24, 26, 27, 0, 4, 5, 18, 21, 20, 19, 23, 22, 13, 16, 17, 2, 9, 6, 1, 7, 8, 25, 28, 29]),
  ];

  private static readonly (byte[] Gain, byte[] Priority)[] _Half = [
    ([2, 2, 2, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0],
      [8, 7, 6, 5, 3, 4, 13, 12, 14, 1, 0, 2, 9, 11, 10, 16, 15, 17]),
    ([2, 2, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
      [0, 1, 2, 18, 19, 20, 6, 7, 8, 15, 16, 17, 3, 4, 5, 10, 12, 14, 9, 11, 13, 21, 22, 23]),
    ([3, 3, 3, 2, 2, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
      [14, 13, 12, 9, 11, 10, 25, 24, 26, 0, 1, 2, 19, 20, 18, 23, 22, 21, 17, 15, 16, 4, 8, 5, 3, 6, 7, 28, 27, 29]),
  ];

  private static readonly (byte[] Gain, byte[] Priority)[] _Quarter = [
    ([], []),
    ([3, 3, 3, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 0, 0, 1, 0, 0, 1, _No, _No, 0, _No, _No],
      [9, 16, 15, 7, 13, 12, 17, 3, 2, 6, 11, 10, 14, 1, 0, 19, 5, 4, 18, _No, _No, 8, _No, _No]),
    ([3, 3, 3, 3, 2, 2, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, _No, _No, 0, _No, _No, 1, 1, 1, 1, 1, 1, 0, 0, 0],
      [0, 13, 12, 25, 7, 6, 8, 17, 16, 18, 5, 4, 3, 15, 14, 2, _No, _No, 1, _No, _No, 24, 22, 20, 23, 21, 19, 11, 10, 9]),
  ];

  /// <summary>Neutral weights, for coding without loss: <paramref name="bands"/> bands, one after the other.</summary>
  public static byte[] Neutral(int bands) => [.. Enumerable.Range(0, bands).SelectMany(band => new[] { (byte)0, (byte)band })];

  /// <summary>The body of the WGT marker for a lossy picture.</summary>
  public static byte[] Lossy(JpegXsComponent[] components, int levelsX, int levelsY) {
    var chroma = components.Length >= 3 ? components[1] : default;
    var table = (chroma.SubsamplingX, chroma.SubsamplingY) switch {
      (1, 1) => _Full,
      (2, 2) => _Quarter,
      _ => _Half,
    };
    var (gain, priority) = table[levelsY];
    List<(byte Gain, int Rank)> bands = [];
    for (var at = 3 * (5 - levelsX); at < gain.Length; at += 3)
      for (var i = 0; i < components.Length; ++i) {
        // The planes of a mosaic and a lone component are all luma; alpha comes last.
        var column = components.Length == 1 || i == 3 ? 0 : i;
        if (gain[at + column] != _No)
          bands.Add((gain[at + column], priority[at + column] + (i == 3 ? 256 : 0)));
      }

    var ranks = bands.Select(band => band.Rank).Order().ToList();
    return [.. bands.SelectMany(band => new[] { band.Gain, (byte)ranks.IndexOf(band.Rank) })];
  }
}
