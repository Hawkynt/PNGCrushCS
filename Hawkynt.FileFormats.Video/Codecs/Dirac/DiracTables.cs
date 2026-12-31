using System;

namespace FileFormat.Codecs.Dirac;

/// <summary>
/// The constants of Dirac and SMPTE VC-2 that are agreed rather than computed.
/// </summary>
/// <remarks>
/// The default quantisation matrices are SMPTE ST 2042-1:2022 Tables D.1 to D.8. The arithmetic decoder's probability adaptation table and
/// context successor table are FFmpeg's <c>libavcodec/dirac_arith.c</c> (LGPL-2.1-or-later, see
/// THIRD-PARTY-NOTICE.FFmpeg-Dirac.txt), which in turn are the Dirac Specification 2.2.3, Annex B.
/// The base video formats are ST 2042-1:2022 Annex B (Tables B.1 to B.3).
/// </remarks>
internal static class DiracTables {

  /// <summary>
  /// ST 2042-1:2022 Tables D.1 to D.8, the default quantisation matrices: [filter][levels across only][levels both
  /// ways], each in coding order. Entry 7 is the one pair of different filters with a default, Haar without
  /// shift down the columns and LeGall along the rows. Depths past the end of a row have no default.
  /// </summary>
  private static readonly byte[][][][] _DefaultQuantMatrices = [
    [ // Deslauriers-Dubuc (9,7)
      [[0], [5, 3, 3, 0], [5, 3, 3, 0, 4, 4, 1], [5, 3, 3, 0, 4, 4, 1, 5, 5, 2], [5, 3, 3, 0, 4, 4, 1, 5, 5, 2, 6, 6, 3]],
      [[3, 0], [3, 0, 3, 3, 0], [3, 0, 3, 3, 0, 4, 4, 1], [3, 0, 3, 3, 0, 4, 4, 1, 5, 5, 2], [3, 0, 3, 3, 0, 4, 4, 1, 5, 5, 2, 6, 6, 3]],
      [[3, 0, 3], [3, 0, 3, 5, 5, 3], [3, 0, 3, 5, 5, 3, 6, 6, 4], [3, 0, 3, 5, 5, 3, 6, 6, 4, 7, 7, 5]],
      [[3, 0, 3, 5], [3, 0, 3, 5, 8, 8, 5], [3, 0, 3, 5, 8, 8, 5, 9, 9, 6]],
      [[3, 0, 3, 5, 8], [3, 0, 3, 5, 8, 10, 10, 8]],
    ],
    [ // LeGall (5,3)
      [[0], [4, 2, 2, 0], [4, 2, 2, 0, 4, 4, 2], [4, 2, 2, 0, 4, 4, 2, 5, 5, 3], [4, 2, 2, 0, 4, 4, 2, 5, 5, 3, 7, 7, 5]],
      [[2, 0], [2, 0, 3, 3, 1], [2, 0, 3, 3, 1, 4, 4, 2], [2, 0, 3, 3, 1, 4, 4, 2, 6, 6, 4], [2, 0, 3, 3, 1, 4, 4, 2, 6, 6, 4, 8, 8, 6]],
      [[2, 0, 3], [2, 0, 3, 6, 6, 4], [2, 0, 3, 6, 6, 4, 7, 7, 5], [2, 0, 3, 6, 6, 4, 7, 7, 5, 9, 9, 7]],
      [[2, 0, 3, 6], [2, 0, 3, 6, 8, 8, 6], [2, 0, 3, 6, 8, 8, 6, 10, 10, 8]],
      [[2, 0, 3, 6, 8], [2, 0, 3, 6, 8, 11, 11, 9]],
    ],
    [ // Deslauriers-Dubuc (13,7)
      [[0], [5, 3, 3, 0], [5, 3, 3, 0, 4, 4, 1], [5, 3, 3, 0, 4, 4, 1, 5, 5, 2], [5, 3, 3, 0, 4, 4, 1, 5, 5, 2, 6, 6, 3]],
      [[3, 0], [3, 0, 3, 3, 0], [3, 0, 3, 3, 0, 4, 4, 1], [3, 0, 3, 3, 0, 4, 4, 1, 5, 5, 2], [3, 0, 3, 3, 0, 4, 4, 1, 5, 5, 2, 6, 6, 3]],
      [[3, 0, 3], [3, 0, 3, 5, 5, 2], [3, 0, 3, 5, 5, 2, 6, 6, 4], [3, 0, 3, 5, 5, 2, 6, 6, 4, 7, 7, 5]],
      [[3, 0, 3, 5], [3, 0, 3, 5, 8, 8, 5], [3, 0, 3, 5, 8, 8, 5, 9, 9, 6]],
      [[3, 0, 3, 5, 8], [3, 0, 3, 5, 8, 10, 10, 8]],
    ],
    [ // Haar without shift
      [[0], [8, 4, 4, 0], [12, 8, 8, 4, 4, 4, 0], [16, 12, 12, 8, 8, 8, 4, 4, 4, 0], [20, 16, 16, 12, 12, 12, 8, 8, 8, 4, 4, 4, 0]],
      [[4, 0], [10, 6, 4, 4, 0], [14, 10, 8, 8, 4, 4, 4, 0], [18, 14, 12, 12, 8, 8, 8, 4, 4, 4, 0], [22, 18, 16, 16, 12, 12, 12, 8, 8, 8, 4, 4, 4, 0]],
      [[6, 2, 0], [12, 8, 6, 4, 4, 0], [16, 12, 10, 8, 8, 4, 4, 4, 0], [20, 16, 14, 12, 12, 8, 8, 8, 4, 4, 4, 0]],
      [[8, 4, 2, 0], [14, 10, 8, 6, 4, 4, 0], [18, 14, 12, 10, 8, 8, 4, 4, 4, 0]],
      [[10, 6, 4, 2, 0], [16, 12, 10, 8, 6, 4, 4, 0]],
    ],
    [ // Haar with one shift
      [[0], [8, 4, 4, 0], [8, 4, 4, 0, 4, 4, 0], [8, 4, 4, 0, 4, 4, 0, 4, 4, 0], [8, 4, 4, 0, 4, 4, 0, 4, 4, 0, 4, 4, 0]],
      [[4, 0], [6, 2, 4, 4, 0], [6, 2, 4, 4, 0, 4, 4, 0], [6, 2, 4, 4, 0, 4, 4, 0, 4, 4, 0], [6, 2, 4, 4, 0, 4, 4, 0, 4, 4, 0, 4, 4, 0]],
      [[4, 0, 2], [4, 0, 2, 4, 4, 0], [4, 0, 2, 4, 4, 0, 4, 4, 0], [4, 0, 2, 4, 4, 0, 4, 4, 0, 4, 4, 0]],
      [[4, 0, 2, 4], [4, 0, 2, 4, 6, 6, 2], [4, 0, 2, 4, 6, 6, 2, 6, 6, 2]],
      [[4, 0, 2, 4, 6], [4, 0, 2, 4, 6, 8, 8, 4]],
    ],
    [ // Fidelity
      [[0], [0, 4, 4, 8], [0, 4, 4, 8, 8, 8, 12], [0, 4, 4, 8, 8, 8, 12, 13, 13, 17], [0, 4, 4, 8, 8, 8, 12, 13, 13, 17, 17, 17, 21]],
      [[0, 4], [0, 4, 6, 6, 10], [0, 4, 6, 6, 10, 11, 11, 15], [0, 4, 6, 6, 10, 11, 11, 15, 15, 15, 19], [0, 4, 6, 6, 10, 11, 11, 15, 15, 15, 19, 19, 19, 23]],
      [[0, 4, 6], [0, 4, 6, 8, 8, 12], [0, 4, 6, 8, 8, 12, 13, 13, 17], [0, 4, 6, 8, 8, 12, 13, 13, 17, 17, 17, 21]],
      [[0, 4, 6, 8], [0, 4, 6, 8, 11, 11, 15], [0, 4, 6, 8, 11, 11, 15, 15, 15, 19]],
      [[0, 4, 6, 8, 11], [0, 4, 6, 8, 11, 13, 13, 17]],
    ],
    [ // Daubechies (9,7)
      [[0], [3, 1, 1, 0], [3, 1, 1, 0, 4, 4, 2], [3, 1, 1, 0, 4, 4, 2, 6, 6, 5], [3, 1, 1, 0, 4, 4, 2, 6, 6, 5, 9, 9, 7]],
      [[1, 0], [1, 0, 3, 3, 2], [1, 0, 3, 3, 2, 6, 6, 4], [1, 0, 3, 3, 2, 6, 6, 4, 8, 8, 7], [1, 0, 3, 3, 2, 6, 6, 4, 8, 8, 7, 11, 11, 9]],
      [[1, 0, 3], [1, 0, 3, 6, 6, 5], [1, 0, 3, 6, 6, 5, 9, 9, 8], [1, 0, 3, 6, 6, 5, 9, 9, 8, 11, 11, 10]],
      [[1, 0, 3, 6], [1, 0, 3, 6, 10, 10, 8], [1, 0, 3, 6, 10, 10, 8, 12, 12, 11]],
      [[1, 0, 3, 6, 10], [1, 0, 3, 6, 10, 13, 13, 12]],
    ],
    [ // Haar without shift, LeGall (5,3) along the rows
      [[0], [6, 4, 2, 0], [6, 4, 2, 0, 5, 3, 1], [6, 4, 2, 0, 5, 3, 1, 6, 4, 2], [6, 4, 2, 0, 5, 3, 1, 6, 4, 2, 6, 5, 2]],
      [[2, 0], [3, 1, 4, 2, 0], [3, 1, 4, 2, 0, 5, 3, 1], [3, 1, 4, 2, 0, 5, 3, 1, 6, 4, 2], [3, 1, 4, 2, 0, 5, 3, 1, 6, 4, 2, 6, 5, 2]],
      [[2, 0, 3], [2, 0, 3, 6, 4, 2], [2, 0, 3, 6, 4, 2, 6, 5, 2], [2, 0, 3, 6, 4, 2, 6, 5, 2, 7, 5, 3]],
      [[2, 0, 3, 6], [2, 0, 3, 6, 8, 7, 4], [2, 0, 3, 6, 8, 7, 4, 9, 7, 5]],
      [[2, 0, 3, 6, 8], [2, 0, 3, 6, 8, 11, 9, 7]],
    ],
  ];

  /// <summary>
  /// The default quantisation matrix of a transform by [level, orientation], or <see langword="null"/> where Annex D
  /// has none and the picture must bring its own (12.4.5.3).
  /// </summary>
  internal static int[,]? DefaultQuantMatrix(int wavelet, int horizontalWavelet, int depth, int horizontalDepth) {
    var filter = wavelet == horizontalWavelet ? wavelet
      : (wavelet, horizontalWavelet) == (DiracInverseWavelet.HaarNoShift, DiracInverseWavelet.LeGall53) ? 7
      : -1;
    if (filter < 0 || horizontalDepth >= _DefaultQuantMatrices[filter].Length || depth >= _DefaultQuantMatrices[filter][horizontalDepth].Length)
      return null;

    var values = _DefaultQuantMatrices[filter][horizontalDepth][depth];
    var matrix = new int[Math.Max(depth + horizontalDepth, 1), 4];
    var at = 0;
    foreach (var (level, orientation) in DiracCoefficientPlane.CodingOrder(depth, horizontalDepth))
      matrix[level, orientation] = values[at++];
    return matrix;
  }

  /// <summary>The arithmetic decoder's probability-of-zero update, indexed by the top eight bits of a context.</summary>
  internal static readonly ushort[] ArithmeticProbability = [
    0, 2, 5, 8, 11, 15, 20, 24,
    29, 35, 41, 47, 53, 60, 67, 74,
    82, 89, 97, 106, 114, 123, 132, 141,
    150, 160, 170, 180, 190, 201, 211, 222,
    233, 244, 256, 267, 279, 291, 303, 315,
    327, 340, 353, 366, 379, 392, 405, 419,
    433, 447, 461, 475, 489, 504, 518, 533,
    548, 563, 578, 593, 609, 624, 640, 656,
    672, 688, 705, 721, 738, 754, 771, 788,
    805, 822, 840, 857, 875, 892, 910, 928,
    946, 964, 983, 1001, 1020, 1038, 1057, 1076,
    1095, 1114, 1133, 1153, 1172, 1192, 1211, 1231,
    1251, 1271, 1291, 1311, 1332, 1352, 1373, 1393,
    1414, 1435, 1456, 1477, 1498, 1520, 1541, 1562,
    1584, 1606, 1628, 1649, 1671, 1694, 1716, 1738,
    1760, 1783, 1806, 1828, 1851, 1874, 1897, 1920,
    1935, 1942, 1949, 1955, 1961, 1968, 1974, 1980,
    1985, 1991, 1996, 2001, 2006, 2011, 2016, 2021,
    2025, 2029, 2033, 2037, 2040, 2044, 2047, 2050,
    2053, 2056, 2058, 2061, 2063, 2065, 2066, 2068,
    2069, 2070, 2071, 2072, 2072, 2072, 2072, 2072,
    2072, 2071, 2070, 2069, 2068, 2066, 2065, 2063,
    2060, 2058, 2055, 2052, 2049, 2045, 2042, 2038,
    2033, 2029, 2024, 2019, 2013, 2008, 2002, 1996,
    1989, 1982, 1975, 1968, 1960, 1952, 1943, 1934,
    1925, 1916, 1906, 1896, 1885, 1874, 1863, 1851,
    1839, 1827, 1814, 1800, 1786, 1772, 1757, 1742,
    1727, 1710, 1694, 1676, 1659, 1640, 1622, 1602,
    1582, 1561, 1540, 1518, 1495, 1471, 1447, 1422,
    1396, 1369, 1341, 1312, 1282, 1251, 1219, 1186,
    1151, 1114, 1077, 1037, 995, 952, 906, 857,
    805, 750, 690, 625, 553, 471, 376, 255,
  ];

  /// <summary>The eighth-pel bilinear weights [y fraction][x fraction][tap] of the four nearest half-pel samples.</summary>
  internal static readonly byte[,,] EighthPelWeights = {
    { { 16, 0, 0, 0 }, { 12, 4, 0, 0 }, { 8, 8, 0, 0 }, { 4, 12, 0, 0 } },
    { { 12, 0, 4, 0 }, { 9, 3, 3, 1 }, { 6, 6, 2, 2 }, { 3, 9, 1, 3 } },
    { { 8, 0, 8, 0 }, { 6, 2, 6, 2 }, { 4, 4, 4, 4 }, { 2, 6, 2, 6 } },
    { { 4, 0, 12, 0 }, { 3, 1, 9, 3 }, { 2, 2, 6, 6 }, { 1, 3, 3, 9 } },
  };

  /// <summary>Dirac Specification Table 11.1: the block lengths of the four preset block parameter sets.</summary>
  internal static readonly byte[] PresetBlockLength = [4, 12, 16, 24];

  /// <summary>The preset frame rates of ST 2042-1:2022 Table 8, index 1 to 16 (index 0 is custom; Dirac stops at 10).</summary>
  internal static readonly (int Numerator, int Denominator)[] PresetFrameRates = [
    (0, 0),
    (24_000, 1_001), (24, 1), (25, 1), (30_000, 1_001), (30, 1),
    (50, 1), (60_000, 1_001), (60, 1), (15_000, 1_001), (25, 2),
    (48, 1), (48_000, 1_001), (96, 1), (100, 1), (120_000, 1_001), (120, 1),
  ];

  /// <summary>The preset pixel aspect ratios of ST 2042-1:2022 Table 9, index 1 to 6.</summary>
  internal static readonly (int Numerator, int Denominator)[] PresetAspectRatios = [
    (0, 0), (1, 1), (10, 11), (12, 11), (40, 33), (16, 11), (4, 3),
  ];

  /// <summary>The preset signal ranges of ST 2042-1:2022 Table 10, index 1 to 8 (Dirac stops at 4): (luma offset, luma excursion, chroma offset, chroma excursion).</summary>
  internal static readonly (int LumaOffset, int LumaExcursion, int ChromaOffset, int ChromaExcursion)[] PresetSignalRanges = [
    (0, 0, 0, 0),
    (0, 255, 128, 255),
    (16, 219, 128, 224),
    (64, 876, 512, 896),
    (256, 3504, 2048, 3584),
    (0, 1023, 512, 1023),
    (0, 4095, 2048, 4095),
    (4096, 56064, 32768, 57344),
    (0, 65535, 32768, 65535),
  ];

  /// <summary>ST 2042-1:2022 Table 11: (primaries, matrix, transfer) of each preset colour specification, index 0 to 7.</summary>
  internal static readonly (int Primaries, int Matrix, int Transfer)[] PresetColorSpecs = [
    (0, 0, 0), (1, 1, 0), (2, 1, 0), (0, 0, 0), (3, 2, 3), (4, 4, 0), (4, 4, 4), (4, 4, 5),
  ];

  /// <summary>One row of ST 2042-1 Annex B.</summary>
  internal readonly record struct BaseVideoFormat(
    int Width, int Height, int ChromaFormat, bool Interlaced, bool TopFieldFirst,
    int FrameRateNumerator, int FrameRateDenominator, int AspectNumerator, int AspectDenominator,
    int CleanWidth, int CleanHeight, int LeftOffset, int TopOffset,
    int SignalRangeIndex, int ColorPrimaries, int ColorMatrix, int TransferFunction);

  /// <summary>ST 2042-1:2022 Tables B.1 to B.3, by <c>base_video_format</c>.</summary>
  /// <remarks>The signal range column names the Table 11 preset whose four values the annex lists.</remarks>
  internal static readonly BaseVideoFormat[] BaseVideoFormats = [
    new(640, 480, 2, false, false, 24_000, 1_001, 1, 1, 640, 480, 0, 0, 1, 0, 0, 0),
    new(176, 120, 2, false, false, 15_000, 1_001, 10, 11, 176, 120, 0, 0, 1, 1, 1, 0),
    new(176, 144, 2, false, true, 25, 2, 12, 11, 176, 144, 0, 0, 1, 2, 1, 0),
    new(352, 240, 2, false, false, 15_000, 1_001, 10, 11, 352, 240, 0, 0, 1, 1, 1, 0),
    new(352, 288, 2, false, true, 25, 2, 12, 11, 352, 288, 0, 0, 1, 2, 1, 0),
    new(704, 480, 2, false, false, 15_000, 1_001, 10, 11, 704, 480, 0, 0, 1, 1, 1, 0),
    new(704, 576, 2, false, true, 25, 2, 12, 11, 704, 576, 0, 0, 1, 2, 1, 0),
    new(720, 480, 1, true, false, 30_000, 1_001, 10, 11, 704, 480, 8, 0, 3, 1, 1, 0),
    new(720, 576, 1, true, true, 25, 1, 12, 11, 704, 576, 8, 0, 3, 2, 1, 0),
    new(1280, 720, 1, false, true, 60_000, 1_001, 1, 1, 1280, 720, 0, 0, 3, 0, 0, 0),
    new(1280, 720, 1, false, true, 50, 1, 1, 1, 1280, 720, 0, 0, 3, 0, 0, 0),
    new(1920, 1080, 1, true, true, 30_000, 1_001, 1, 1, 1920, 1080, 0, 0, 3, 0, 0, 0),
    new(1920, 1080, 1, true, true, 25, 1, 1, 1, 1920, 1080, 0, 0, 3, 0, 0, 0),
    new(1920, 1080, 1, false, true, 60_000, 1_001, 1, 1, 1920, 1080, 0, 0, 3, 0, 0, 0),
    new(1920, 1080, 1, false, true, 50, 1, 1, 1, 1920, 1080, 0, 0, 3, 0, 0, 0),
    new(2048, 1080, 0, false, true, 24, 1, 1, 1, 2048, 1080, 0, 0, 4, 3, 2, 3),
    new(4096, 2160, 0, false, true, 24, 1, 1, 1, 4096, 2160, 0, 0, 4, 3, 2, 3),
    new(3840, 2160, 1, false, true, 60_000, 1_001, 1, 1, 3840, 2160, 0, 0, 3, 4, 4, 0),
    new(3840, 2160, 1, false, true, 50, 1, 1, 1, 3840, 2160, 0, 0, 3, 4, 4, 0),
    new(7680, 4320, 1, false, true, 60_000, 1_001, 1, 1, 7680, 4320, 0, 0, 3, 4, 4, 0),
    new(7680, 4320, 1, false, true, 50, 1, 1, 1, 7680, 4320, 0, 0, 3, 4, 4, 0),
    new(1920, 1080, 1, false, true, 24_000, 1_001, 1, 1, 1920, 1080, 0, 0, 3, 0, 0, 0),
    new(720, 486, 1, true, false, 30_000, 1_001, 10, 11, 720, 486, 0, 0, 3, 0, 0, 0),
  ];

  /// <summary>
  /// ST 2042-1:2022 13.3.2 <c>quant_factor(index)</c>, widened so every index a slice can state is representable.
  /// </summary>
  internal static Int128 QuantFactor(int index) {
    var quarter = index >> 2;
    var baseValue = Int128.One << quarter;
    return (index & 3) switch {
      0 => 4 * baseValue,
      1 => (503_829 * baseValue + 52_958) / 105_917,
      2 => (665_857 * baseValue + 58_854) / 117_708,
      _ => (440_253 * baseValue + 32_722) / 65_444,
    };
  }

  /// <summary>ST 2042-1:2022 13.3.2 <c>quant_offset(index)</c> for intra data.</summary>
  internal static Int128 IntraQuantOffset(int index) => index switch {
    0 => 1,
    1 => 2,
    _ => (QuantFactor(index) + 1) / 2,
  };

  /// <summary>Dirac Specification 13.3.2: the quantisation offset of inter (predicted) residue.</summary>
  internal static Int128 InterQuantOffset(int index) => index == 0 ? 1 : (QuantFactor(index) * 3 + 4) / 8;
}
