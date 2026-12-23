using System;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>Constant tables converted from FFmpeg <c>libavcodec/rv34data.h</c> (LGPL-2.1-or-later).</summary>
/// <remarks>
/// Copied value for value by a generator script and flattened row-major; the dimensions of each
/// table are stated on it. See THIRD-PARTY-NOTICE.FFmpeg-RV34.txt beside this file.
/// </remarks>
internal static class Rv34Tables {

  /// <summary><c>rv34_count_ones</c>, dimensions [16], flattened row-major.</summary>
  internal static ReadOnlySpan<byte> CountOnes => [
    0, 0, 0, 1, 0, 1, 1, 2, 0, 1, 1, 2, 1, 2, 2, 3,
  ];

  /// <summary><c>rv34_cbp_code</c>, dimensions [16], flattened row-major.</summary>
  internal static ReadOnlySpan<byte> CbpCode => [
    0, 32, 16, 48, 2, 34, 18, 50, 1, 33, 17, 49, 3, 35, 19, 51,
  ];

  /// <summary><c>modulo_three_table</c>, dimensions [108], flattened row-major.</summary>
  internal static ReadOnlySpan<byte> ModuloThreeTable => [
    0, 1, 2, 4, 5, 6, 8, 9, 10, 16, 17, 18, 20, 21, 22, 24, 25, 26, 32, 33, 34, 36, 37, 38,
    40, 41, 42, 64, 65, 66, 68, 69, 70, 72, 73, 74, 80, 81, 82, 84, 85, 86, 88, 89, 90, 96, 97, 98,
    100, 101, 102, 104, 105, 106, 128, 129, 130, 132, 133, 134, 136, 137, 138, 144, 145, 146, 148, 149, 150, 152, 153, 154,
    160, 161, 162, 164, 165, 166, 168, 169, 170, 192, 193, 194, 196, 197, 198, 200, 201, 202, 208, 209, 210, 212, 213, 214,
    216, 217, 218, 224, 225, 226, 228, 229, 230, 232, 233, 234,
  ];

  /// <summary><c>rv34_chroma_quant</c>, dimensions [2][32], flattened row-major.</summary>
  internal static ReadOnlySpan<byte> ChromaQuant => [
    0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 17, 18, 19, 20, 20, 21,
    22, 22, 23, 23, 24, 24, 25, 25, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13,
    14, 15, 15, 16, 17, 18, 18, 19, 20, 20, 21, 21, 22, 22, 23, 23,
  ];

  /// <summary><c>rv34_qscale_tab</c>, dimensions [32], flattened row-major.</summary>
  internal static readonly ushort[] QscaleTab = [
    60, 67, 76, 85, 96, 108, 121, 136, 152, 171, 192, 216, 242, 272, 305, 341,
    383, 432, 481, 544, 606, 683, 767, 854, 963, 1074, 1212, 1392, 1566, 1708, 1978, 2211,
  ];

  /// <summary><c>rv34_quant_to_vlc_set</c>, dimensions [2][32], flattened row-major.</summary>
  internal static ReadOnlySpan<byte> QuantToVlcSet => [
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3,
    3, 4, 4, 4, 4, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3,
    3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 6,
  ];

  /// <summary><c>rv34_mb_max_sizes</c>, dimensions [6], flattened row-major.</summary>
  internal static readonly ushort[] MbMaxSizes = [
    47, 98, 395, 1583, 6335, 9215,
  ];

  /// <summary><c>rv34_mb_bits_sizes</c>, dimensions [6], flattened row-major.</summary>
  internal static ReadOnlySpan<byte> MbBitsSizes => [
    6, 7, 9, 11, 13, 14,
  ];
}
