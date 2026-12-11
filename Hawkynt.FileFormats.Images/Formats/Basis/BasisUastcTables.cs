using System;

namespace FileFormat.Basis;

/// <summary>The constant tables UASTC LDR 4x4 is defined by, copied value for value from basis_universal.</summary>
/// <remarks>
/// Source: <c>transcoder/basisu_transcoder.cpp</c> and <c>transcoder/basisu_transcoder_uastc.h</c> of
/// basis_universal v2.50.0 (Apache-2.0). The mode tables are indexed by the UASTC mode 0..18; the
/// partition tables by the "common pattern" a two- or three-subset block stores, which names one of
/// the partitionings BC7 and ASTC have in common so the format can be transcoded to either without a
/// search. A re-derived table is a wrong table, so nothing here is worked out, only carried across.
/// </remarks>
internal static class BasisUastcTables {

  /// <summary>Number of UASTC LDR modes (0..18).</summary>
  public const int TotalModes = 19;

  /// <summary>Mode 8 is the solid-colour block.</summary>
  public const int SolidColorMode = 8;

  public const int TotalCommonPartitions2 = 30;
  public const int TotalCommonPartitions3 = 11;
  public const int TotalBc73Astc2CommonPartitions = 19;

  /// <summary>Number of ASTC integer-sequence ranges (BISE), see ASTC tables 81 and 93.</summary>
  public const int TotalAstcRanges = 21;

  // g_uastc_mode_huff_codes: { code, length } of the prefix that names each mode, plus one reserved code.
  public static ReadOnlySpan<uint> ModeHuffCodes => [
    0x1, 4, 0x35, 6, 0x1D, 5, 0x3, 5,
    0x13, 5, 0xB, 5, 0x1B, 5, 0x7, 5,
    0x17, 5, 0xF, 5, 0x2, 3, 0x0, 2,
    0x6, 3, 0x1F, 5, 0xD, 5, 0x5, 7,
    0x15, 6, 0x25, 6, 0x9, 4, 0x45, 7,
  ];

  // g_uastc_huff_modes: the mode named by the low seven bits of the first byte (19 = reserved).
  public static ReadOnlySpan<byte> HuffModes => [
    11,0,10,3,11,15,12,7,11,18,10,5,11,14,12,9,11,0,10,4,11,16,12,8,11,18,10,6,11,2,12,13,11,0,10,3,11,17,12,7,11,18,10,5,11,14,12,9,11,0,10,4,11,1,12,8,11,18,10,6,11,2,12,13,11,0,10,3,11,
    19,12,7,11,18,10,5,11,14,12,9,11,0,10,4,11,16,12,8,11,18,10,6,11,2,12,13,11,0,10,3,11,17,12,7,11,18,10,5,11,14,12,9,11,0,10,4,11,1,12,8,11,18,10,6,11,2,12,13,
  ];

  public static ReadOnlySpan<byte> ModeWeightBits => [4, 2, 3, 2, 2, 3, 2, 2, 0, 2, 4, 2, 3, 1, 2, 4, 2, 2, 5];
  public static ReadOnlySpan<byte> ModeWeightRanges => [8, 2, 5, 2, 2, 5, 2, 2, 0, 2, 8, 2, 5, 0, 2, 8, 2, 2, 11];
  public static ReadOnlySpan<byte> ModeEndpointRanges => [19, 20, 8, 7, 12, 20, 18, 12, 0, 8, 13, 13, 19, 20, 20, 20, 20, 20, 11];
  public static ReadOnlySpan<byte> ModeSubsets => [1, 1, 2, 3, 2, 1, 1, 2, 0, 2, 1, 1, 1, 1, 1, 1, 2, 1, 1];
  public static ReadOnlySpan<byte> ModePlanes => [1, 1, 1, 1, 1, 1, 2, 1, 0, 1, 1, 2, 1, 2, 1, 1, 1, 2, 1];
  public static ReadOnlySpan<byte> ModeComps => [3, 3, 3, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 4, 4, 2, 2, 2, 3];
  public static ReadOnlySpan<byte> ModeHasEtc1Bias => [1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 0, 0, 0, 1, 1, 1, 1, 1, 1];
  public static ReadOnlySpan<byte> ModeHasBc1Hint0 => [1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1];
  public static ReadOnlySpan<byte> ModeHasBc1Hint1 => [1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 0, 0, 0, 1, 1, 1, 1, 1, 1];
  public static ReadOnlySpan<byte> ModeCem => [8, 8, 8, 8, 8, 8, 8, 8, 0, 12, 12, 12, 12, 12, 12, 4, 4, 4, 8];
  public static ReadOnlySpan<byte> ModeHasAlpha => [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0];
  public static ReadOnlySpan<byte> ModeTotalHintBits => [15, 15, 15, 15, 15, 15, 15, 15, 0, 23, 17, 17, 17, 23, 23, 23, 23, 23, 15];

  // g_astc_bise_range_table: { bits, trits, quints } per range.
  public static ReadOnlySpan<byte> BiseRanges => [
    1, 0, 0, 0, 1, 0, 2, 0, 0, 0, 0, 1,
    1, 1, 0, 3, 0, 0, 1, 0, 1, 2, 1, 0,
    4, 0, 0, 2, 0, 1, 3, 1, 0, 5, 0, 0,
    3, 0, 1, 4, 1, 0, 6, 0, 0, 4, 0, 1,
    5, 1, 0, 7, 0, 0, 5, 0, 1, 6, 1, 0,
    8, 0, 0,
  ];

  // g_astc_endpoint_unquant_params: the B bit-string and C constant of ASTC's endpoint unquantisation,
  // "taken right from the ASTC spec" (table 107). An empty string is a range that needs neither.
  private static readonly (string B, int C)[] _EndpointUnquantParams = [
    ("", 0), ("", 0), ("", 0), ("", 0),
    ("000000000", 204), ("", 0), ("000000000", 113), ("b000b0bb0", 93),
    ("", 0), ("b0000bb00", 54), ("cb000cbcb", 44), ("", 0),
    ("cb0000cbc", 26), ("dcb000dcb", 22), ("", 0), ("dcb0000dc", 13),
    ("edcb000ed", 11), ("", 0), ("edcb0000e", 6), ("fedcb000f", 5),
    ("", 0),
  ];

  // g_astc_bc7_common_partitions2: { bc7 partition, astc seed, invert }.
  public static ReadOnlySpan<ushort> CommonPartitions2AstcSeed => [
    28, 20, 16, 29, 91, 9, 107, 72, 149, 204, 50, 114, 496, 17, 78, 39,
    252, 828, 43, 156, 116, 210, 476, 273, 684, 359, 246, 195, 694, 524,
  ];
  public static ReadOnlySpan<byte> CommonPartitions2Bc7 => [
    0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
    17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 29, 32, 33, 52,
  ];
  public static ReadOnlySpan<byte> CommonPartitions2Invert => [
    0, 0, 1, 0, 1, 0, 1, 1, 0, 1, 0, 1, 1, 1, 0, 1,
    1, 1, 0, 0, 0, 1, 1, 0, 1, 0, 1, 1, 1, 1,
  ];

  // g_bc7_3_astc2_common_partitions: { bc7 3-subset partition, astc 2-subset seed, k }.
  public static ReadOnlySpan<byte> Bc73Astc2Bc73 => [10, 11, 0, 2, 8, 13, 1, 33, 40, 20, 21, 58, 3, 32, 59, 34, 20, 14, 31];
  public static ReadOnlySpan<ushort> Bc73Astc2AstcSeed => [36, 48, 61, 137, 161, 183, 226, 281, 302, 307, 479, 495, 593, 594, 605, 799, 812, 988, 993];
  public static ReadOnlySpan<byte> Bc73Astc2K => [4, 4, 3, 4, 5, 4, 2, 2, 3, 4, 0, 3, 0, 2, 1, 3, 1, 4, 3];

  // g_astc_bc7_common_partitions3: { bc7 partition, astc seed, astc-to-bc7 permutation }.
  public static ReadOnlySpan<byte> CommonPartitions3Bc7 => [4, 8, 9, 10, 11, 12, 13, 20, 35, 36, 57];
  public static ReadOnlySpan<ushort> CommonPartitions3AstcSeed => [260, 74, 32, 156, 183, 15, 745, 0, 335, 902, 254];
  public static ReadOnlySpan<byte> CommonPartitions3Perm => [0, 5, 5, 2, 2, 0, 4, 1, 1, 5, 0];

  // g_astc_bc7_patterns2 [30][16]
  public static ReadOnlySpan<byte> Patterns2 => [
    0,0,1,1,0,0,1,1,0,0,1,1,0,0,1,1, 0,0,0,1,0,0,0,1,0,0,0,1,0,0,0,1, 1,0,0,0,1,0,0,0,1,0,0,0,1,0,0,0, 0,0,0,1,0,0,1,1,0,0,1,1,0,1,1,1,
    1,1,1,1,1,1,1,0,1,1,1,0,1,1,0,0, 0,0,1,1,0,1,1,1,0,1,1,1,1,1,1,1, 1,1,1,0,1,1,0,0,1,0,0,0,0,0,0,0, 1,1,1,1,1,1,1,0,1,1,0,0,1,0,0,0,
    0,0,0,0,0,0,0,0,0,0,0,1,0,0,1,1, 1,1,0,0,1,0,0,0,0,0,0,0,0,0,0,0, 0,0,0,0,0,0,0,1,0,1,1,1,1,1,1,1, 1,1,1,1,1,1,1,1,1,1,1,0,1,0,0,0,
    1,1,1,0,1,0,0,0,0,0,0,0,0,0,0,0, 1,1,1,1,1,1,1,1,0,0,0,0,0,0,0,0, 0,0,0,0,1,1,1,1,1,1,1,1,1,1,1,1, 1,1,1,1,1,1,1,1,1,1,1,1,0,0,0,0,
    1,0,0,0,1,1,1,0,1,1,1,1,1,1,1,1, 1,1,1,1,1,1,1,1,0,1,1,1,0,0,0,1, 0,1,1,1,0,0,1,1,0,0,0,1,0,0,0,0, 0,0,1,1,0,0,0,1,0,0,0,0,0,0,0,0,
    0,0,0,0,1,0,0,0,1,1,0,0,1,1,1,0, 1,1,1,1,1,1,1,1,0,1,1,1,0,0,1,1, 1,0,0,0,1,1,0,0,1,1,0,0,1,1,1,0, 0,0,1,1,0,0,0,1,0,0,0,1,0,0,0,0,
    1,1,1,1,0,1,1,1,0,1,1,1,0,0,1,1, 0,1,1,0,0,1,1,0,0,1,1,0,0,1,1,0, 1,1,1,1,0,0,0,0,0,0,0,0,1,1,1,1, 1,0,1,0,1,0,1,0,1,0,1,0,1,0,1,0,
    1,1,1,1,0,0,0,0,1,1,1,1,0,0,0,0, 1,0,0,1,0,0,1,1,0,1,1,0,1,1,0,0,
  ];

  // g_astc_bc7_patterns3 [11][16]
  public static ReadOnlySpan<byte> Patterns3 => [
    0,0,0,0,0,0,0,0,1,1,2,2,1,1,2,2, 1,1,1,1,1,1,1,1,0,0,0,0,2,2,2,2, 1,1,1,1,0,0,0,0,0,0,0,0,2,2,2,2, 1,1,1,1,2,2,2,2,0,0,0,0,0,0,0,0,
    1,1,2,0,1,1,2,0,1,1,2,0,1,1,2,0, 0,1,1,2,0,1,1,2,0,1,1,2,0,1,1,2, 0,2,1,1,0,2,1,1,0,2,1,1,0,2,1,1, 2,0,0,0,2,0,0,0,2,1,1,1,2,1,1,1,
    2,0,1,2,2,0,1,2,2,0,1,2,2,0,1,2, 1,1,1,1,0,0,0,0,2,2,2,2,1,1,1,1, 0,0,2,2,0,0,1,1,0,0,1,1,0,0,2,2,
  ];

  // g_bc7_3_astc2_patterns2 [19][16]
  public static ReadOnlySpan<byte> Bc73Astc2Patterns2 => [
    0,0,0,0,1,1,1,1,0,0,0,0,0,0,0,0, 0,0,1,0,0,0,1,0,0,0,1,0,0,0,1,0, 1,1,0,0,1,1,0,0,1,0,0,0,0,0,0,0, 0,0,0,0,0,0,0,1,0,0,1,1,0,0,1,1,
    1,1,1,1,1,1,1,1,0,0,0,0,1,1,1,1, 0,1,0,0,0,1,0,0,0,1,0,0,0,1,0,0, 0,0,0,1,0,0,1,1,1,1,1,1,1,1,1,1, 0,1,1,1,0,0,1,1,0,0,1,1,0,0,1,1,
    1,1,0,0,0,0,0,0,0,0,1,1,1,1,0,0, 0,1,1,1,0,1,1,1,0,0,0,0,0,0,0,0, 0,0,0,0,0,0,0,0,1,1,1,0,1,1,1,0, 1,1,0,0,0,0,0,0,0,0,0,0,1,1,0,0,
    0,1,1,1,0,0,1,1,0,0,0,0,0,0,0,0, 0,0,0,0,0,0,0,1,1,1,1,1,1,1,1,1, 1,1,1,1,1,1,1,1,1,1,1,1,0,1,1,0, 1,1,0,0,1,1,0,0,1,1,0,0,1,0,0,0,
    1,1,1,1,1,1,1,1,1,0,0,0,1,0,0,0, 0,0,1,1,0,1,1,0,1,1,0,0,1,0,0,0, 1,1,1,1,0,1,1,1,0,0,0,0,0,0,0,0,
  ];

  // g_astc_bc7_pattern2_anchors [30][3] (third entry zero-initialised upstream)
  public static ReadOnlySpan<byte> Pattern2Anchors => [
    0,2,0, 0,3,0, 1,0,0, 0,3,0, 7,0,0, 0,2,0, 3,0,0, 7,0,0,
    0,11,0, 2,0,0, 0,7,0, 11,0,0, 3,0,0, 8,0,0, 0,4,0, 12,0,0,
    1,0,0, 8,0,0, 0,1,0, 0,2,0, 0,4,0, 8,0,0, 1,0,0, 0,2,0,
    4,0,0, 0,1,0, 4,0,0, 1,0,0, 4,0,0, 1,0,0,
  ];

  // g_astc_bc7_pattern3_anchors [11][3]
  public static ReadOnlySpan<byte> Pattern3Anchors => [
    0,8,10, 8,0,12, 4,0,12, 8,0,4, 3,0,2, 0,1,3, 0,2,1, 1,9,0, 1,2,0, 4,0,8, 0,6,2,
  ];

  // g_bc7_3_astc2_patterns2_anchors [19][3]
  public static ReadOnlySpan<byte> Bc73Astc2Patterns2Anchors => [
    0,4,0, 0,2,0, 2,0,0, 0,7,0, 8,0,0, 0,1,0, 0,3,0, 0,1,0, 2,0,0, 0,1,0,
    0,8,0, 2,0,0, 0,1,0, 0,7,0, 12,0,0, 2,0,0, 9,0,0, 0,2,0, 4,0,0,
  ];

  // g_bc7_weights1..3, g_astc_weights4, g_astc_weights5, indexed by weight bit count (g_astc_weight_tables).
  public static ReadOnlySpan<byte> Weights1 => [0, 64];
  public static ReadOnlySpan<byte> Weights2 => [0, 21, 43, 64];
  public static ReadOnlySpan<byte> Weights3 => [0, 9, 18, 27, 37, 46, 55, 64];
  public static ReadOnlySpan<byte> Weights4 => [0, 4, 8, 12, 17, 21, 25, 29, 35, 39, 43, 47, 52, 56, 60, 64];
  public static ReadOnlySpan<byte> Weights5 => [0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30, 34, 36, 38, 40, 42, 44, 46, 48, 50, 52, 54, 56, 58, 60, 62, 64];

  /// <summary>The interpolation weights (0..64) for a weight of the given bit count.</summary>
  public static ReadOnlySpan<byte> WeightTable(int weightBits) => weightBits switch {
    1 => Weights1,
    2 => Weights2,
    3 => Weights3,
    4 => Weights4,
    5 => Weights5,
    _ => throw new ArgumentOutOfRangeException(nameof(weightBits)),
  };

  /// <summary><c>g_astc_unquant[range][value].m_unquant</c>: the 8-bit endpoint a BISE-coded value stands for.</summary>
  public static readonly byte[][] Unquant = _BuildUnquant(out SortedRank);

  /// <summary><c>g_astc_unquant[range][value].m_index</c>: where that endpoint ranks among the range's levels.</summary>
  public static readonly byte[][] SortedRank;

  /// <summary><c>astc_get_levels</c>: how many values a range holds.</summary>
  public static int Levels(int range)
    => (1 + 2 * BiseRanges[range * 3 + 1] + 4 * BiseRanges[range * 3 + 2]) << BiseRanges[range * 3];

  /// <summary><c>astc_is_valid_endpoint_range</c>: whether ASTC defines endpoint unquantisation for the range.</summary>
  public static bool IsValidEndpointRange(int range)
    => (BiseRanges[range * 3 + 1] == 0 && BiseRanges[range * 3 + 2] == 0) || _EndpointUnquantParams[range].C != 0;

  /// <summary><c>astc_interpolate</c>: ASTC's 8-bit endpoint interpolation, in sRGB or linear decode mode.</summary>
  public static int Interpolate(int l, int h, int w, bool srgb) {
    if (srgb) {
      l = (l << 8) | 0x80;
      h = (h << 8) | 0x80;
    } else {
      l = (l << 8) | l;
      h = (h << 8) | h;
    }

    var k = (l * (64 - w) + h * w + 32) >> 6;
    return k >> 8;
  }

  /// <summary><c>unquant_astc_endpoint</c>: ASTC's endpoint unquantisation of one BISE value (bits, trit/quint).</summary>
  public static int UnquantEndpoint(int packedBits, int packedTrits, int packedQuints, int range) {
    var bits = BiseRanges[range * 3];
    var trits = BiseRanges[range * 3 + 1];
    var quints = BiseRanges[range * 3 + 2];

    if (trits == 0 && quints == 0) {
      var val = 0;
      var bitsLeft = 8;
      while (bitsLeft > 0) {
        var v = packedBits;
        var n = Math.Min(bitsLeft, (int)bits);
        if (n < bits)
          v >>= bits - n;
        val |= v << (bitsLeft - n);
        bitsLeft -= n;
      }

      return val;
    }

    var a = (packedBits & 1) != 0 ? 511 : 0;
    var (bString, c) = _EndpointUnquantParams[range];
    var d = trits != 0 ? packedTrits : packedQuints;

    var b = 0;
    for (var i = 0; i < 9; ++i) {
      b <<= 1;
      var ch = bString[i];
      if (ch != '0')
        b |= (packedBits >> (ch - 'a')) & 1;
    }

    var result = d * c + b;
    result ^= a;
    return (a & 0x80) | (result >> 2);
  }

  /// <summary><c>unquant_astc_endpoint_val</c>: unquantises a BISE value given as bits | (trit-or-quint &lt;&lt; bits).</summary>
  public static int UnquantEndpointValue(int packedValue, int range) {
    var bits = BiseRanges[range * 3];
    var mask = (1 << bits) - 1;
    if (BiseRanges[range * 3 + 1] == 0 && BiseRanges[range * 3 + 2] == 0)
      return UnquantEndpoint(packedValue, 0, 0, range);

    return BiseRanges[range * 3 + 1] != 0
      ? UnquantEndpoint(packedValue & mask, packedValue >> bits, 0, range)
      : UnquantEndpoint(packedValue & mask, 0, packedValue >> bits, range);
  }

  // uastc_init: g_astc_unquant is filled once from the unquantisation above, with each value's rank.
  private static byte[][] _BuildUnquant(out byte[][] rank) {
    var unquant = new byte[TotalAstcRanges][];
    rank = new byte[TotalAstcRanges][];
    for (var range = 0; range < TotalAstcRanges; ++range) {
      unquant[range] = new byte[256];
      rank[range] = new byte[256];
      if (!IsValidEndpointRange(range))
        continue;

      var levels = Levels(range);
      var values = new int[levels];
      for (var i = 0; i < levels; ++i)
        values[i] = (UnquantEndpointValue(i, range) << 8) | i;

      Array.Sort(values);
      for (var i = 0; i < levels; ++i) {
        var order = values[i] & 0xFF;
        unquant[range][order] = (byte)(values[i] >> 8);
        rank[range][order] = (byte)i;
      }
    }

    return unquant;
  }
}
