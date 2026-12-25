namespace FileFormat.Codecs.RealVideo;

/// <summary>The constants RealVideo 2's H.263-derived picture layer is coded and reconstructed with.</summary>
/// <remarks>
/// Every table is copied exactly from FFmpeg (<c>libavcodec/h263data.c</c>, <c>mpegvideodata.c</c>,
/// <c>mathtables.c</c> and <c>h263dsp.c</c>), LGPL-2.1-or-later; see THIRD-PARTY-NOTICE.FFmpeg-RV20.txt.
/// Variable-length codes are held as (code, length) pairs in the order FFmpeg indexes them, so that a
/// symbol here is the same number it is there.
/// </remarks>
internal static class Rv20Tables {

  /// <summary><c>ff_h263_intra_MCBPC_code/bits</c>: 0–3 INTRA, 4–7 INTRA+Q (bit 2 = DQUANT), 8 stuffing.</summary>
  internal static readonly Rv20Vlc IntraMcbpc = Rv20Vlc.FromCodes(
    "intra MCBPC",
    [1, 1, 2, 3, 1, 1, 2, 3, 1],
    [1, 3, 3, 3, 4, 6, 6, 6, 9]);

  /// <summary>
  /// <c>ff_h263_inter_MCBPC_code/bits</c>: the symbol's bit 2 marks INTRA, bit 3 DQUANT, bit 4 four
  /// vectors, the low two bits CBPC; 20 is stuffing and 21–23 are unused.
  /// </summary>
  internal static readonly Rv20Vlc InterMcbpc = Rv20Vlc.FromCodes(
    "inter MCBPC",
    [1, 3, 2, 5, 3, 4, 3, 3, 3, 7, 6, 5, 4, 4, 3, 2, 2, 5, 4, 5, 1, 0, 0, 0, 2, 12, 14, 15],
    [1, 4, 4, 6, 5, 8, 8, 7, 3, 7, 7, 9, 6, 9, 9, 9, 3, 7, 7, 8, 9, 0, 0, 0, 11, 13, 13, 13]);

  /// <summary><c>ff_h263_cbpy_tab</c>: the intra luminance pattern; inter patterns are its complement.</summary>
  internal static readonly Rv20Vlc Cbpy = Rv20Vlc.FromCodes(
    "CBPY",
    [3, 5, 4, 9, 3, 7, 2, 11, 2, 3, 5, 10, 4, 8, 6, 3],
    [4, 5, 5, 4, 5, 4, 6, 4, 5, 6, 4, 4, 4, 4, 4, 2]);

  /// <summary><c>ff_mvtab</c>: the magnitude of a motion-vector difference; a sign bit follows a non-zero one.</summary>
  internal static readonly Rv20Vlc MotionVector = Rv20Vlc.FromCodes(
    "MVD",
    [1, 1, 1, 1, 3, 5, 4, 3, 11, 10, 9, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 7, 6, 5, 4, 3, 2, 3, 2],
    [1, 2, 3, 4, 6, 7, 7, 7, 9, 9, 9, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 11, 11, 11, 11, 11, 11, 12, 12]);

  /// <summary>
  /// <c>ff_h263_mbtype_b_tab</c>: the B-picture macroblock type. Symbols 0–2 are direct, 3–5 forward,
  /// 6–8 backward, 9–11 bidirectional (each without, with CBP and with CBP and DQUANT), 12 stuffing,
  /// 13 intra and 14 intra with DQUANT.
  /// </summary>
  internal static readonly Rv20Vlc BidirectionalType = Rv20Vlc.FromCodes(
    "B MBTYPE",
    [1, 3, 1, 4, 5, 6, 2, 3, 7, 4, 5, 1, 1, 1, 1],
    [1, 3, 5, 4, 4, 6, 4, 4, 6, 6, 6, 6, 10, 7, 8]);

  /// <summary><c>ff_cbpc_b_tab</c>: the chroma pattern of a B-picture macroblock.</summary>
  internal static readonly Rv20Vlc BidirectionalCbpc = Rv20Vlc.FromCodes(
    "B CBPC",
    [0, 2, 7, 6],
    [1, 2, 3, 3]);

  /// <summary>The symbol both run-level tables give the escape code.</summary>
  internal const int CoefficientEscape = 102;

  /// <summary>The first symbol of both run-level tables that ends its block.</summary>
  internal const int CoefficientFirstLast = 58;

  /// <summary><c>ff_inter_vlc</c>, the run-level codes of every non-AIC block.</summary>
  internal static readonly Rv20Vlc InterCoefficient = Rv20Vlc.FromCodes(
    "TCOEF",
    [
      0x2, 0xf, 0x15, 0x17, 0x1f, 0x25, 0x24, 0x21, 0x20, 0x7, 0x6, 0x20, 0x6, 0x14, 0x1e, 0xf,
      0x21, 0x50, 0xe, 0x1d, 0xe, 0x51, 0xd, 0x23, 0xd, 0xc, 0x22, 0x52, 0xb, 0xc, 0x53, 0x13,
      0xb, 0x54, 0x12, 0xa, 0x11, 0x9, 0x10, 0x8, 0x16, 0x55, 0x15, 0x14, 0x1c, 0x1b, 0x21, 0x20,
      0x1f, 0x1e, 0x1d, 0x1c, 0x1b, 0x1a, 0x22, 0x23, 0x56, 0x57, 0x7, 0x19, 0x5, 0xf, 0x4, 0xe,
      0xd, 0xc, 0x13, 0x12, 0x11, 0x10, 0x1a, 0x19, 0x18, 0x17, 0x16, 0x15, 0x14, 0x13, 0x18, 0x17,
      0x16, 0x15, 0x14, 0x13, 0x12, 0x11, 0x7, 0x6, 0x5, 0x4, 0x24, 0x25, 0x26, 0x27, 0x58, 0x59,
      0x5a, 0x5b, 0x5c, 0x5d, 0x5e, 0x5f, 0x3,
    ],
    [
      2, 4, 6, 7, 8, 9, 9, 10, 10, 11, 11, 11, 3, 6, 8, 10,
      11, 12, 4, 8, 10, 12, 5, 9, 10, 5, 9, 12, 5, 10, 12, 6,
      10, 12, 6, 10, 6, 10, 6, 10, 7, 12, 7, 7, 8, 8, 9, 9,
      9, 9, 9, 9, 9, 9, 11, 11, 12, 12, 4, 9, 11, 6, 11, 6,
      6, 6, 7, 7, 7, 7, 8, 8, 8, 8, 8, 8, 8, 8, 9, 9,
      9, 9, 9, 9, 9, 9, 10, 10, 10, 10, 11, 11, 11, 11, 12, 12,
      12, 12, 12, 12, 12, 12, 7,
    ]);

  /// <summary><c>ff_inter_run</c>.</summary>
  internal static readonly byte[] InterRun = [
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1,
    1, 1, 2, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 6,
    6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 12, 13, 14, 15, 16,
    17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 0, 0, 0, 1, 1, 2,
    3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18,
    19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34,
    35, 36, 37, 38, 39, 40,
  ];

  /// <summary><c>ff_inter_level</c>.</summary>
  internal static readonly byte[] InterLevel = [
    1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 1, 2, 3, 4,
    5, 6, 1, 2, 3, 4, 1, 2, 3, 1, 2, 3, 1, 2, 3, 1,
    2, 3, 1, 2, 1, 2, 1, 2, 1, 2, 1, 1, 1, 1, 1, 1,
    1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 3, 1, 2, 1,
    1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
    1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
    1, 1, 1, 1, 1, 1,
  ];

  /// <summary><c>intra_vlc_aic</c>, the run-level codes of an Annex I advanced intra block.</summary>
  internal static readonly Rv20Vlc IntraCoefficient = Rv20Vlc.FromCodes(
    "AIC TCOEF",
    [
      0x2, 0x6, 0xe, 0xc, 0xd, 0x10, 0x11, 0x12, 0x16, 0x1b, 0x20, 0x21, 0x1a, 0x1b, 0x1c, 0x1d,
      0x1e, 0x1f, 0x23, 0x22, 0x57, 0x56, 0x55, 0x54, 0x53, 0xf, 0x14, 0x14, 0x1e, 0xf, 0x21, 0x50,
      0xb, 0x15, 0xe, 0x9, 0x15, 0x1d, 0xd, 0x51, 0x13, 0x23, 0x7, 0x17, 0x22, 0x52, 0x1c, 0xc,
      0x1f, 0xb, 0x25, 0xa, 0x24, 0x6, 0x21, 0x20, 0x8, 0x20, 0x7, 0xc, 0x10, 0x13, 0x11, 0x12,
      0x4, 0x27, 0x26, 0x5f, 0xf, 0x13, 0x5, 0x25, 0xe, 0x14, 0x24, 0xd, 0x6, 0x5e, 0x11, 0x7,
      0x13, 0x5d, 0x12, 0x5c, 0x14, 0x5b, 0x15, 0x1a, 0x19, 0x18, 0x17, 0x16, 0x19, 0x15, 0x16, 0x18,
      0x17, 0x4, 0x5, 0x58, 0x59, 0x5a, 0x3,
    ],
    [
      2, 3, 4, 5, 5, 6, 6, 6, 7, 8, 9, 9, 9, 9, 9, 9,
      9, 9, 11, 11, 12, 12, 12, 12, 12, 4, 6, 7, 8, 10, 11, 12,
      5, 7, 10, 10, 6, 8, 10, 12, 6, 9, 11, 7, 9, 12, 8, 10,
      8, 10, 9, 10, 9, 11, 10, 10, 10, 11, 4, 6, 7, 8, 9, 9,
      10, 11, 11, 12, 6, 9, 10, 11, 6, 9, 11, 6, 10, 12, 7, 10,
      7, 12, 7, 12, 8, 12, 8, 8, 8, 8, 8, 8, 9, 9, 9, 9,
      9, 11, 11, 12, 12, 12, 7,
    ]);

  /// <summary><c>intra_run_aic</c>.</summary>
  internal static readonly byte[] IntraRun = [
    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1,
    2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 5, 5, 5, 6, 6,
    7, 7, 8, 8, 9, 9, 10, 11, 12, 13, 0, 0, 0, 0, 0, 0,
    0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4,
    5, 5, 6, 6, 7, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17,
    18, 19, 20, 21, 22, 23,
  ];

  /// <summary><c>intra_level_aic</c>.</summary>
  internal static readonly byte[] IntraLevel = [
    1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16,
    17, 18, 19, 20, 21, 22, 23, 24, 25, 1, 2, 3, 4, 5, 6, 7,
    1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 1, 2, 3, 1, 2,
    1, 2, 1, 2, 1, 2, 1, 1, 1, 1, 1, 2, 3, 4, 5, 6,
    7, 8, 9, 10, 1, 2, 3, 4, 1, 2, 3, 1, 2, 3, 1, 2,
    1, 2, 1, 2, 1, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
    1, 1, 1, 1, 1, 1,
  ];

  /// <summary><c>ff_zigzag_direct</c>, the scan of every block without AC prediction.</summary>
  internal static readonly byte[] ZigZag = [
    0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
    12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
    35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
    58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
  ];

  /// <summary><c>ff_alternate_horizontal_scan</c>, used by an AIC block predicted from above.</summary>
  internal static readonly byte[] HorizontalScan = [
    0, 1, 2, 3, 8, 9, 16, 17, 10, 11, 4, 5, 6, 7, 15, 14,
    13, 12, 19, 18, 24, 25, 32, 33, 26, 27, 20, 21, 22, 23, 28, 29,
    30, 31, 34, 35, 40, 41, 48, 49, 42, 43, 36, 37, 38, 39, 44, 45,
    46, 47, 50, 51, 56, 57, 58, 59, 52, 53, 54, 55, 60, 61, 62, 63,
  ];

  /// <summary><c>ff_alternate_vertical_scan</c>, used by an AIC block predicted from the left.</summary>
  internal static readonly byte[] VerticalScan = [
    0, 8, 16, 24, 1, 9, 2, 10, 17, 25, 32, 40, 48, 56, 57, 49,
    41, 33, 26, 18, 3, 11, 4, 12, 19, 27, 34, 42, 50, 58, 35, 43,
    51, 59, 20, 28, 5, 13, 6, 14, 21, 29, 36, 44, 52, 60, 37, 45,
    53, 61, 22, 30, 7, 15, 23, 31, 38, 46, 54, 62, 39, 47, 55, 63,
  ];

  /// <summary><c>ff_aic_dc_scale_table</c>: the DC step of an AIC block, by quantiser.</summary>
  internal static readonly byte[] AdvancedIntraDcScale = [
    0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30,
    32, 34, 36, 38, 40, 42, 44, 46, 48, 50, 52, 54, 56, 58, 60, 62,
  ];

  /// <summary><c>ff_modified_quant_tab</c>: Annex T's small quantiser steps, down [0] and up [1].</summary>
  internal static readonly byte[][] ModifiedQuantiser = [
    [0, 3, 1, 2, 3, 4, 5, 6, 7, 8, 9, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28],
    [0, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 24, 25, 26, 27, 28, 29, 30, 31, 31, 31, 26],
  ];

  /// <summary><c>ff_h263_chroma_qscale_table</c>: Annex T's chroma quantiser, by luma quantiser.</summary>
  internal static readonly byte[] ChromaQuantiser = [
    0, 1, 2, 3, 4, 5, 6, 6, 7, 8, 9, 9, 10, 10, 11, 11,
    12, 12, 12, 13, 13, 13, 14, 14, 14, 14, 14, 15, 15, 15, 15, 15,
  ];

  /// <summary><c>ff_mba_max</c>: the largest macroblock count each slice-position width covers.</summary>
  internal static readonly ushort[] MacroblockAddressMax = [47, 98, 395, 1583, 6335, 9215];

  /// <summary><c>ff_mba_length</c>: the width of the slice-position field.</summary>
  internal static readonly byte[] MacroblockAddressLength = [6, 7, 9, 11, 13, 14, 14];

  /// <summary><c>ff_h263_loop_filter_strength</c>.</summary>
  internal static readonly byte[] LoopFilterStrength = [
    0, 1, 1, 2, 2, 3, 3, 4, 4, 4, 5, 5, 6, 6, 7, 7,
    7, 8, 8, 8, 9, 9, 9, 10, 10, 10, 11, 11, 11, 12, 12, 12,
  ];

  /// <summary>How many bits state the first macroblock of a slice in a picture of <paramref name="macroblocks"/>.</summary>
  internal static int MacroblockAddressBits(int macroblocks) {
    var i = 0;
    while (i < MacroblockAddressMax.Length && macroblocks - 1 > MacroblockAddressMax[i])
      ++i;
    return MacroblockAddressLength[i];
  }
}
