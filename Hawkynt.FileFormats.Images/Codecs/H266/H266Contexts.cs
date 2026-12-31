using System;

namespace FileFormat.Codecs.H266;

/// <summary>Initial values and adaptation rates of the context variables (clause 9.3.2.2, Tables 52 to 126).</summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/vvc/cabac.c</c> (LGPL-2.1-or-later); see
/// <c>THIRD-PARTY-NOTICE.FFmpeg.txt</c>. The value 35 stands for contexts an I slice never uses.
/// </remarks>
internal static class H266Contexts {

  internal const int AlfCtbFlag = 0;
  internal const int AlfUseApsFlag = 9;
  internal const int AlfCtbCcCbIdc = 10;
  internal const int AlfCtbCcCrIdc = 13;
  internal const int AlfCtbFilterAltIdx = 16;
  internal const int SaoMergeFlag = 18;
  internal const int SaoTypeIdx = 19;
  internal const int SplitCuFlag = 20;
  internal const int SplitQtFlag = 29;
  internal const int MttSplitCuVerticalFlag = 35;
  internal const int MttSplitCuBinaryFlag = 40;
  internal const int NonInterFlag = 44;
  internal const int CuSkipFlag = 46;
  internal const int PredModeIbcFlag = 49;
  internal const int PredModeFlag = 52;
  internal const int PredModePltFlag = 54;
  internal const int CuActEnabledFlag = 55;
  internal const int IntraBdpcmLumaFlag = 56;
  internal const int IntraBdpcmLumaDirFlag = 57;
  internal const int IntraMipFlag = 58;
  internal const int IntraLumaRefIdx = 62;
  internal const int IntraSubpartitionsModeFlag = 64;
  internal const int IntraSubpartitionsSplitFlag = 65;
  internal const int IntraLumaMpmFlag = 66;
  internal const int IntraLumaNotPlanarFlag = 67;
  internal const int IntraBdpcmChromaFlag = 69;
  internal const int IntraBdpcmChromaDirFlag = 70;
  internal const int CclmModeFlag = 71;
  internal const int CclmModeIdx = 72;
  internal const int IntraChromaPredMode = 73;
  internal const int GeneralMergeFlag = 74;
  internal const int InterPredIdc = 75;
  internal const int InterAffineFlag = 81;
  internal const int CuAffineTypeFlag = 84;
  internal const int SymMvdFlag = 85;
  internal const int RefIdxLx = 86;
  internal const int MvpLxFlag = 88;
  internal const int AmvrFlag = 89;
  internal const int AmvrPrecisionIdx = 91;
  internal const int BcwIdx = 94;
  internal const int CuCodedFlag = 95;
  internal const int CuSbtFlag = 96;
  internal const int CuSbtQuadFlag = 98;
  internal const int CuSbtHorizontalFlag = 99;
  internal const int CuSbtPosFlag = 102;
  internal const int LfnstIdx = 103;
  internal const int MtsIdx = 106;
  internal const int CopyAbovePaletteIndicesFlag = 110;
  internal const int PaletteTransposeFlag = 111;
  internal const int RunCopyFlag = 112;
  internal const int RegularMergeFlag = 120;
  internal const int MmvdMergeFlag = 122;
  internal const int MmvdCandFlag = 123;
  internal const int MmvdDistanceIdx = 124;
  internal const int CiipFlag = 125;
  internal const int MergeSubblockFlag = 126;
  internal const int MergeSubblockIdx = 129;
  internal const int MergeIdx = 130;
  internal const int AbsMvdGreater0Flag = 131;
  internal const int AbsMvdGreater1Flag = 132;
  internal const int TuYCodedFlag = 133;
  internal const int TuCbCodedFlag = 137;
  internal const int TuCrCodedFlag = 139;
  internal const int CuQpDeltaAbs = 142;
  internal const int CuChromaQpOffsetFlag = 144;
  internal const int CuChromaQpOffsetIdx = 145;
  internal const int TransformSkipFlag = 146;
  internal const int TuJointCbcrResidualFlag = 148;
  internal const int LastSigCoeffXPrefix = 151;
  internal const int LastSigCoeffYPrefix = 174;
  internal const int SbCodedFlag = 197;
  internal const int SigCoeffFlag = 204;
  internal const int ParLevelFlag = 267;
  internal const int AbsLevelGtxFlag = 300;
  internal const int CoeffSignFlag = 372;
  internal const int Count = 378;

  /// <summary>Initial values, I slices.</summary>
  internal static ReadOnlySpan<byte> InitI => [
    62, 39, 39, 54, 39, 39, 31, 39, 39, 46, 18, 30, 31, 18, 30, 31, 11, 11, 60, 13, 19, 28, 38, 27, 29, 38, 20, 30, 31, 27, 6,
    15, 25, 19, 37, 43, 42, 29, 27, 44, 36, 45, 36, 45, 35, 35, 0, 26, 28, 17, 42, 36, 35, 35, 25, 52, 19, 35, 33, 49, 50, 25,
    25, 60, 33, 43, 45, 13, 28, 1, 27, 59, 27, 34, 26, 35, 35, 35, 35, 35, 35, 35, 35, 35, 35, 35, 35, 35, 42, 35, 35, 35, 34,
    35, 35, 6, 35, 35, 35, 35, 35, 35, 35, 28, 52, 42, 29, 0, 28, 0, 42, 42, 50, 37, 45, 30, 46, 45, 38, 46, 35, 35, 35, 35, 35,
    35, 35, 35, 35, 35, 34, 14, 45, 15, 12, 5, 7, 12, 21, 33, 28, 36, 35, 35, 35, 35, 25, 9, 12, 21, 35, 13, 5, 4, 21, 14, 4, 6,
    14, 21, 11, 14, 7, 14, 5, 11, 21, 30, 22, 13, 42, 12, 4, 3, 13, 5, 4, 6, 13, 11, 14, 6, 5, 3, 14, 22, 6, 4, 3, 6, 22, 29,
    20, 34, 12, 4, 3, 18, 31, 25, 15, 18, 20, 38, 25, 19, 28, 14, 25, 20, 29, 30, 19, 37, 30, 38, 11, 38, 46, 54, 27, 39, 39,
    39, 44, 39, 39, 39, 18, 39, 39, 39, 27, 39, 39, 39, 0, 39, 39, 39, 25, 27, 28, 37, 34, 53, 53, 46, 19, 46, 38, 39, 52, 39,
    39, 39, 11, 39, 39, 39, 19, 39, 39, 39, 25, 28, 38, 33, 25, 18, 26, 34, 27, 25, 26, 19, 42, 35, 33, 19, 27, 35, 35, 34, 42,
    20, 43, 20, 33, 25, 26, 42, 19, 27, 26, 50, 35, 20, 43, 11, 25, 25, 11, 27, 20, 21, 33, 12, 28, 21, 22, 34, 28, 29, 29, 30,
    36, 29, 45, 30, 23, 40, 33, 27, 28, 21, 37, 36, 37, 45, 38, 46, 25, 1, 40, 25, 33, 11, 17, 25, 25, 18, 4, 17, 33, 26, 19,
    13, 33, 19, 20, 28, 22, 40, 9, 25, 18, 26, 35, 25, 26, 35, 28, 37, 11, 5, 5, 14, 10, 3, 3, 3, 12, 17, 46, 28, 25, 46,
  ];

  /// <summary>Initial values, P slices.</summary>
  internal static ReadOnlySpan<byte> InitP => [
    13, 23, 46, 4, 61, 54, 19, 46, 54, 46, 18, 21, 38, 18, 21, 38, 20, 12, 60, 5, 11, 35, 53, 12, 6, 30, 13, 15, 31, 20, 14, 23,
    18, 19, 6, 43, 35, 37, 34, 52, 43, 37, 21, 22, 25, 12, 57, 59, 45, 0, 57, 44, 40, 35, 0, 46, 40, 36, 41, 57, 58, 26, 25, 58,
    33, 36, 36, 12, 20, 0, 13, 34, 27, 25, 21, 7, 6, 5, 12, 4, 40, 12, 13, 14, 35, 28, 20, 35, 34, 59, 58, 60, 48, 60, 4, 5, 56,
    57, 42, 20, 43, 12, 28, 37, 45, 27, 45, 40, 27, 0, 59, 42, 51, 30, 30, 38, 23, 38, 53, 46, 38, 7, 26, 43, 60, 57, 48, 57,
    44, 5, 20, 44, 43, 23, 5, 20, 7, 25, 28, 25, 29, 45, 35, 35, 35, 35, 25, 9, 27, 36, 45, 6, 13, 12, 6, 6, 12, 14, 14, 13, 12,
    29, 7, 6, 13, 36, 28, 14, 13, 5, 26, 12, 4, 18, 5, 5, 12, 6, 6, 4, 6, 14, 5, 12, 14, 7, 13, 5, 13, 21, 14, 20, 12, 34, 11,
    4, 18, 25, 30, 25, 45, 18, 12, 29, 17, 41, 42, 29, 25, 49, 43, 37, 33, 58, 51, 30, 19, 38, 38, 46, 34, 54, 54, 39, 6, 39,
    39, 39, 19, 39, 54, 39, 19, 39, 39, 39, 56, 39, 39, 39, 17, 34, 35, 21, 41, 59, 60, 38, 35, 45, 53, 54, 44, 39, 39, 39, 34,
    38, 62, 39, 26, 39, 39, 39, 40, 35, 44, 18, 17, 33, 18, 26, 42, 25, 33, 26, 42, 27, 25, 34, 42, 42, 35, 26, 27, 42, 20, 20,
    25, 25, 26, 11, 19, 27, 33, 42, 35, 35, 43, 3, 0, 17, 26, 19, 35, 21, 25, 34, 20, 28, 29, 33, 27, 28, 29, 22, 34, 28, 44,
    37, 38, 0, 25, 19, 20, 13, 14, 57, 44, 30, 30, 23, 17, 0, 1, 17, 25, 18, 0, 9, 25, 33, 34, 9, 25, 18, 26, 20, 25, 18, 19,
    27, 29, 17, 9, 25, 10, 18, 4, 17, 33, 19, 20, 29, 18, 11, 4, 28, 2, 10, 3, 3, 5, 10, 53, 43, 25, 46,
  ];

  /// <summary>Initial values, B slices.</summary>
  internal static ReadOnlySpan<byte> InitB => [
    33, 52, 46, 25, 61, 54, 25, 61, 54, 46, 25, 35, 38, 25, 28, 38, 11, 26, 2, 2, 18, 27, 15, 18, 28, 45, 26, 7, 23, 26, 36, 38,
    18, 34, 21, 43, 42, 37, 42, 44, 28, 29, 28, 29, 25, 20, 57, 60, 46, 0, 43, 45, 40, 35, 17, 46, 19, 21, 56, 57, 50, 26, 25,
    59, 33, 43, 44, 13, 6, 0, 28, 26, 27, 25, 6, 14, 13, 5, 4, 3, 40, 19, 13, 6, 35, 28, 5, 35, 34, 59, 50, 38, 26, 60, 5, 12,
    41, 57, 42, 35, 51, 27, 28, 52, 37, 27, 45, 25, 27, 0, 50, 35, 58, 45, 45, 30, 38, 45, 38, 46, 46, 15, 25, 43, 59, 57, 25,
    58, 45, 4, 18, 51, 36, 15, 6, 5, 14, 25, 37, 9, 36, 45, 35, 35, 35, 35, 25, 17, 42, 43, 52, 6, 6, 12, 14, 6, 4, 14, 7, 6, 4,
    29, 7, 6, 6, 12, 28, 7, 13, 13, 35, 19, 5, 4, 5, 5, 20, 13, 13, 19, 21, 6, 12, 12, 14, 14, 5, 4, 12, 13, 7, 13, 12, 41, 11,
    5, 27, 25, 45, 25, 14, 18, 35, 45, 17, 41, 49, 36, 1, 49, 50, 37, 48, 51, 58, 45, 26, 45, 53, 46, 49, 54, 61, 39, 35, 39,
    39, 39, 19, 54, 39, 39, 50, 39, 39, 39, 0, 39, 39, 39, 9, 49, 50, 36, 48, 59, 59, 38, 34, 45, 38, 31, 58, 39, 39, 39, 34,
    38, 54, 39, 41, 39, 39, 39, 25, 50, 37, 33, 40, 25, 41, 26, 42, 25, 33, 26, 34, 27, 25, 41, 42, 42, 35, 33, 27, 35, 42, 43,
    33, 25, 26, 34, 19, 27, 33, 42, 43, 35, 43, 11, 0, 0, 33, 34, 35, 21, 25, 34, 35, 28, 29, 40, 42, 43, 29, 30, 49, 36, 37,
    45, 38, 0, 40, 34, 43, 36, 37, 57, 52, 45, 38, 46, 25, 0, 0, 17, 25, 26, 0, 9, 25, 33, 19, 0, 25, 33, 26, 20, 25, 33, 27,
    35, 22, 25, 1, 25, 33, 26, 12, 25, 33, 27, 28, 37, 19, 11, 4, 6, 3, 4, 4, 5, 35, 25, 46, 28, 33, 38,
  ];

  /// <summary>Adaptation rates (<c>shiftIdx</c>).</summary>
  internal static ReadOnlySpan<byte> Shift => [
    0, 0, 0, 4, 0, 0, 1, 0, 0, 0, 4, 1, 4, 4, 1, 4, 0, 0, 0, 4, 12, 13, 8, 8, 13, 12, 5, 9, 9, 0, 8, 8, 12, 12, 8, 9, 8, 9, 8,
    5, 12, 13, 12, 13, 1, 0, 5, 4, 8, 1, 5, 8, 5, 1, 1, 1, 1, 4, 9, 10, 9, 6, 5, 8, 9, 2, 6, 1, 5, 1, 0, 4, 9, 5, 4, 0, 0, 1, 4,
    4, 0, 4, 0, 0, 4, 5, 0, 4, 12, 0, 0, 4, 5, 0, 1, 4, 1, 5, 10, 8, 4, 1, 13, 9, 9, 10, 8, 0, 9, 0, 9, 5, 9, 6, 9, 10, 5, 0, 9,
    5, 5, 5, 4, 10, 0, 1, 4, 4, 4, 0, 4, 9, 5, 5, 1, 8, 9, 5, 0, 2, 1, 0, 8, 8, 8, 8, 1, 1, 1, 1, 0, 8, 5, 4, 5, 4, 4, 5, 4, 1,
    0, 4, 1, 0, 0, 0, 0, 1, 0, 0, 0, 5, 4, 4, 8, 5, 8, 5, 5, 4, 5, 5, 4, 0, 5, 4, 1, 0, 0, 1, 4, 0, 0, 0, 6, 5, 5, 8, 5, 5, 8,
    5, 8, 8, 12, 9, 9, 10, 9, 9, 9, 10, 8, 8, 8, 10, 9, 13, 8, 8, 8, 8, 8, 5, 8, 0, 0, 0, 8, 8, 8, 8, 8, 0, 4, 4, 0, 0, 0, 0,
    12, 12, 9, 13, 4, 5, 8, 9, 8, 12, 12, 8, 4, 0, 0, 0, 8, 8, 8, 8, 4, 0, 0, 0, 13, 13, 8, 8, 9, 12, 13, 13, 13, 10, 13, 13,
    13, 13, 13, 13, 13, 13, 13, 10, 13, 13, 13, 13, 8, 12, 12, 12, 13, 13, 13, 13, 13, 13, 13, 6, 9, 5, 10, 13, 13, 10, 9, 10,
    13, 13, 13, 9, 10, 10, 10, 13, 8, 9, 10, 10, 13, 8, 8, 9, 12, 12, 10, 5, 9, 9, 9, 13, 1, 5, 9, 9, 9, 6, 5, 9, 10, 10, 9, 9,
    9, 9, 9, 9, 6, 8, 9, 9, 10, 1, 5, 8, 8, 9, 6, 6, 9, 8, 8, 9, 4, 2, 1, 6, 1, 1, 1, 1, 1, 4, 4, 5, 8, 8,
  ];
}
