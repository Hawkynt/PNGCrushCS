using System;

namespace FileFormat.Codecs.Av2;

/// <summary>Where each adaptive probability table lies in the one array that holds them all, and what it starts with.</summary>
/// <remarks>A table row is the cumulative probabilities without the last one, the adaptation rate and the number of uses.</remarks>
internal static class Av2CdfLayout {
  internal const int Length = 9495;
  internal const int WarpMv = 0;
  internal const int TipPredMode = 3;
  internal const int WarpIdx = 6;
  internal const int WarpWithMvd = 15;
  internal const int IsWarp = 18;
  internal const int UseGdf = 33;
  internal const int BruMode = 36;
  internal const int CdefIndex0 = 40;
  internal const int CdefIndexMinus1With3 = 52;
  internal const int CdefIndexMinus1With4 = 55;
  internal const int CdefIndexMinus1With5 = 59;
  internal const int CdefIndexMinus1With6 = 64;
  internal const int CdefIndexMinus1With7 = 70;
  internal const int CdefIndexMinus1With8 = 77;
  internal const int WarpDeltaPrecision = 85;
  internal const int WarpDeltaParamLow = 172;
  internal const int WarpDeltaParamHigh = 190;
  internal const int WarpDeltaParamSign = 208;
  internal const int YModeSet = 211;
  internal const int YModeIndex = 216;
  internal const int YModeOffset = 243;
  internal const int CwpIdx = 264;
  internal const int FscMode = 276;
  internal const int MrlIndex = 348;
  internal const int MrlSecIndex = 363;
  internal const int UseDpcmY = 372;
  internal const int DpcmModeY = 375;
  internal const int UseDpcmUv = 378;
  internal const int DpcmModeUv = 381;
  internal const int UVModeCflNotAllowed = 384;
  internal const int IsCfl = 402;
  internal const int Intrabc = 411;
  internal const int IntrabcPrecision = 420;
  internal const int IntrabcMode = 423;
  internal const int MorphPred = 426;
  internal const int RegionType = 435;
  internal const int DipMode = 447;
  internal const int UseDip = 454;
  internal const int DoSquareSplit = 463;
  internal const int DoSplit = 511;
  internal const int RectType = 895;
  internal const int DoExtPartition = 1279;
  internal const int DoUneven4wayPartition = 1663;
  internal const int SegIdExtFlag = 2047;
  internal const int SegmentId = 2056;
  internal const int SegmentIdExt = 2083;
  internal const int SegmentIdPredicted = 2110;
  internal const int TxPartitionType = 2119;
  internal const int Tx2or3PartitionType = 2567;
  internal const int TxDoPartition = 2591;
  internal const int LosslessTxSize = 2699;
  internal const int LosslessInterTxType = 2723;
  internal const int SecTxType = 2726;
  internal const int CctxType = 2776;
  internal const int MostProbableStxSet = 2784;
  internal const int MostProbableStxSetAdst = 2792;
  internal const int InterpFilter = 2797;
  internal const int UseLocalWarp = 2861;
  internal const int UseExtendWarp = 2873;
  internal const int SingleMode = 2882;
  internal const int UseBawp = 2902;
  internal const int UseBawpChroma = 2905;
  internal const int ExplicitBawp = 2908;
  internal const int ExplicitBawpScale = 2917;
  internal const int IsJoint = 2920;
  internal const int CompoundModeNonJoint = 2926;
  internal const int CompoundModeSameRefs = 2956;
  internal const int UseOptflow = 2981;
  internal const int TipMode = 2987;
  internal const int UseRefinemv = 2996;
  internal const int DrlMode = 3068;
  internal const int SkipDrlMode = 3113;
  internal const int TipDrlMode = 3122;
  internal const int IsInter = 3131;
  internal const int CompMode = 3143;
  internal const int SkipMode = 3158;
  internal const int Skip = 3167;
  internal const int CompRef0 = 3185;
  internal const int CompRef1 = 3239;
  internal const int SingleRef = 3347;
  internal const int UseMostProbablePrecision = 3401;
  internal const int PbMvPrecision = 3410;
  internal const int MvJointAdaptive = 3434;
  internal const int AmvdIndices = 3439;
  internal const int JointShellSet = 3457;
  internal const int JointShell0Class0 = 3463;
  internal const int JointShell1Class0 = 3475;
  internal const int JointShell3Class0 = 3489;
  internal const int JointShell4Class0 = 3505;
  internal const int JointShell5Class0 = 3521;
  internal const int JointShell6Class0 = 3539;
  internal const int JointShell0Class1 = 3557;
  internal const int JointShell1Class1 = 3571;
  internal const int JointShell3Class1 = 3585;
  internal const int JointShell4Class1 = 3601;
  internal const int JointShell5Class1 = 3619;
  internal const int JointShell6Class1 = 3637;
  internal const int JointShellLastTwoClasses = 3655;
  internal const int ShellOffsetLowClass = 3661;
  internal const int ShellOffsetClass2 = 3673;
  internal const int ShellOffsetOtherClass = 3679;
  internal const int ColMvGreater = 3775;
  internal const int ColMvIndex = 3787;
  internal const int JmvdScaleMode = 3811;
  internal const int JmvdAdaptiveScaleMode = 3817;
  internal const int PaletteYMode = 3821;
  internal const int IdentityRowY = 3824;
  internal const int PaletteYSize = 3840;
  internal const int PaletteSize2YColor = 3848;
  internal const int PaletteSize3YColor = 3863;
  internal const int PaletteSize4YColor = 3883;
  internal const int PaletteSize5YColor = 3908;
  internal const int PaletteSize6YColor = 3938;
  internal const int PaletteSize7YColor = 3973;
  internal const int PaletteSize8YColor = 4013;
  internal const int DeltaQ = 4058;
  internal const int IntraTxTypeLong = 4067;
  internal const int InterTxTypeLong = 4087;
  internal const int IsLongSideDct = 4147;
  internal const int IntraTxTypeSet1 = 4153;
  internal const int IntraTxTypeSet2 = 4177;
  internal const int InterTxTypeSet1 = 4186;
  internal const int InterTxTypeSet2 = 4204;
  internal const int InterTxTypeSet3 = 4213;
  internal const int InterTxTypeSet4 = 4249;
  internal const int InterTxTypeIndexSet1 = 4309;
  internal const int InterTxTypeIndexSet2 = 4336;
  internal const int InterTxTypeOffsetSet1 = 4363;
  internal const int InterTxTypeOffsetSet2 = 4390;
  internal const int InterIntra = 4405;
  internal const int WarpInterIntra = 4417;
  internal const int CflSign = 4429;
  internal const int WedgeInterIntra = 4438;
  internal const int CompGroupIdx = 4441;
  internal const int CompoundType = 4477;
  internal const int InterIntraMode = 4480;
  internal const int WedgeQuad = 4500;
  internal const int WedgeAngle = 4505;
  internal const int WedgeDist1 = 4529;
  internal const int WedgeDist2 = 4534;
  internal const int CflAlpha = 4538;
  internal const int CflIndex = 4592;
  internal const int CflMhDir = 4595;
  internal const int CflMhccp = 4611;
  internal const int UseAmvd = 4614;
  internal const int CcsoBlk = 4695;
  internal const int UseWienerNs = 4731;
  internal const int WienerNsLength = 4734;
  internal const int WienerNsUvSym = 4740;
  internal const int WienerNsBase = 4743;
  internal const int UsePcWiener = 4748;
  internal const int FlexRestorationType = 4751;
  internal const int TxbSkip = 4778;
  internal const int EobPt16 = 5078;
  internal const int EobPt32 = 5096;
  internal const int EobPt64 = 5117;
  internal const int EobPt128 = 5141;
  internal const int EobPt256 = 5168;
  internal const int EobPt512 = 5195;
  internal const int EobPt1024 = 5222;
  internal const int EobExtra = 5249;
  internal const int DcSign = 5252;
  internal const int VTxbSkip = 5288;
  internal const int CoeffBaseEob = 5324;
  internal const int CoeffBaseLfEob = 5404;
  internal const int CoeffBase = 5524;
  internal const int CoeffBaseLf = 6524;
  internal const int CoeffBasePh = 8834;
  internal const int CoeffBr = 8859;
  internal const int CoeffBrLf = 8894;
  internal const int CoeffBrUv = 8964;
  internal const int CoeffBaseLfUv = 8984;
  internal const int CoeffBaseLfEobUv = 9068;
  internal const int CoeffBaseUv = 9092;
  internal const int CoeffBaseEobUv = 9152;
  internal const int CoeffBaseBob = 9168;
  internal const int CoeffBrIdtx = 9204;
  internal const int CoeffBaseIdtx = 9309;
  internal const int IdtxSign = 9414;

  /// <summary>Start, number of rows and row length of every table.</summary>
  internal static readonly (int Offset, int Count, int Stride)[] Groups = [
    (WarpMv, 1, 3),
    (TipPredMode, 1, 3),
    (WarpIdx, 3, 3),
    (WarpWithMvd, 1, 3),
    (IsWarp, 5, 3),
    (UseGdf, 1, 3),
    (BruMode, 1, 4),
    (CdefIndex0, 4, 3),
    (CdefIndexMinus1With3, 1, 3),
    (CdefIndexMinus1With4, 1, 4),
    (CdefIndexMinus1With5, 1, 5),
    (CdefIndexMinus1With6, 1, 6),
    (CdefIndexMinus1With7, 1, 7),
    (CdefIndexMinus1With8, 1, 8),
    (WarpDeltaPrecision, 29, 3),
    (WarpDeltaParamLow, 2, 9),
    (WarpDeltaParamHigh, 2, 9),
    (WarpDeltaParamSign, 1, 3),
    (YModeSet, 1, 5),
    (YModeIndex, 3, 9),
    (YModeOffset, 3, 7),
    (CwpIdx, 4, 3),
    (FscMode, 24, 3),
    (MrlIndex, 3, 5),
    (MrlSecIndex, 3, 3),
    (UseDpcmY, 1, 3),
    (DpcmModeY, 1, 3),
    (UseDpcmUv, 1, 3),
    (DpcmModeUv, 1, 3),
    (UVModeCflNotAllowed, 2, 9),
    (IsCfl, 3, 3),
    (Intrabc, 3, 3),
    (IntrabcPrecision, 1, 3),
    (IntrabcMode, 1, 3),
    (MorphPred, 3, 3),
    (RegionType, 4, 3),
    (DipMode, 1, 7),
    (UseDip, 3, 3),
    (DoSquareSplit, 16, 3),
    (DoSplit, 128, 3),
    (RectType, 128, 3),
    (DoExtPartition, 128, 3),
    (DoUneven4wayPartition, 128, 3),
    (SegIdExtFlag, 3, 3),
    (SegmentId, 3, 9),
    (SegmentIdExt, 3, 9),
    (SegmentIdPredicted, 3, 3),
    (TxPartitionType, 56, 8),
    (Tx2or3PartitionType, 8, 3),
    (TxDoPartition, 36, 3),
    (LosslessTxSize, 8, 3),
    (LosslessInterTxType, 1, 3),
    (SecTxType, 10, 5),
    (CctxType, 1, 8),
    (MostProbableStxSet, 1, 8),
    (MostProbableStxSetAdst, 1, 5),
    (InterpFilter, 16, 4),
    (UseLocalWarp, 4, 3),
    (UseExtendWarp, 3, 3),
    (SingleMode, 5, 4),
    (UseBawp, 1, 3),
    (UseBawpChroma, 1, 3),
    (ExplicitBawp, 3, 3),
    (ExplicitBawpScale, 1, 3),
    (IsJoint, 2, 3),
    (CompoundModeNonJoint, 5, 6),
    (CompoundModeSameRefs, 5, 5),
    (UseOptflow, 2, 3),
    (TipMode, 3, 3),
    (UseRefinemv, 24, 3),
    (DrlMode, 15, 3),
    (SkipDrlMode, 3, 3),
    (TipDrlMode, 3, 3),
    (IsInter, 4, 3),
    (CompMode, 5, 3),
    (SkipMode, 3, 3),
    (Skip, 6, 3),
    (CompRef0, 18, 3),
    (CompRef1, 36, 3),
    (SingleRef, 18, 3),
    (UseMostProbablePrecision, 3, 3),
    (PbMvPrecision, 6, 4),
    (MvJointAdaptive, 1, 5),
    (AmvdIndices, 2, 9),
    (JointShellSet, 2, 3),
    (JointShell0Class0, 2, 6),
    (JointShell1Class0, 2, 7),
    (JointShell3Class0, 2, 8),
    (JointShell4Class0, 2, 8),
    (JointShell5Class0, 2, 9),
    (JointShell6Class0, 2, 9),
    (JointShell0Class1, 2, 7),
    (JointShell1Class1, 2, 7),
    (JointShell3Class1, 2, 8),
    (JointShell4Class1, 2, 9),
    (JointShell5Class1, 2, 9),
    (JointShell6Class1, 2, 9),
    (JointShellLastTwoClasses, 2, 3),
    (ShellOffsetLowClass, 4, 3),
    (ShellOffsetClass2, 2, 3),
    (ShellOffsetOtherClass, 32, 3),
    (ColMvGreater, 4, 3),
    (ColMvIndex, 8, 3),
    (JmvdScaleMode, 1, 6),
    (JmvdAdaptiveScaleMode, 1, 4),
    (PaletteYMode, 1, 3),
    (IdentityRowY, 4, 4),
    (PaletteYSize, 1, 8),
    (PaletteSize2YColor, 5, 3),
    (PaletteSize3YColor, 5, 4),
    (PaletteSize4YColor, 5, 5),
    (PaletteSize5YColor, 5, 6),
    (PaletteSize6YColor, 5, 7),
    (PaletteSize7YColor, 5, 8),
    (PaletteSize8YColor, 5, 9),
    (DeltaQ, 1, 9),
    (IntraTxTypeLong, 4, 5),
    (InterTxTypeLong, 12, 5),
    (IsLongSideDct, 2, 3),
    (IntraTxTypeSet1, 3, 8),
    (IntraTxTypeSet2, 3, 3),
    (InterTxTypeSet1, 6, 3),
    (InterTxTypeSet2, 3, 3),
    (InterTxTypeSet3, 12, 3),
    (InterTxTypeSet4, 12, 5),
    (InterTxTypeIndexSet1, 3, 9),
    (InterTxTypeIndexSet2, 3, 9),
    (InterTxTypeOffsetSet1, 3, 9),
    (InterTxTypeOffsetSet2, 3, 5),
    (InterIntra, 4, 3),
    (WarpInterIntra, 4, 3),
    (CflSign, 1, 9),
    (WedgeInterIntra, 1, 3),
    (CompGroupIdx, 12, 3),
    (CompoundType, 1, 3),
    (InterIntraMode, 4, 5),
    (WedgeQuad, 1, 5),
    (WedgeAngle, 4, 6),
    (WedgeDist1, 1, 5),
    (WedgeDist2, 1, 4),
    (CflAlpha, 6, 9),
    (CflIndex, 1, 3),
    (CflMhDir, 4, 4),
    (CflMhccp, 1, 3),
    (UseAmvd, 27, 3),
    (CcsoBlk, 12, 3),
    (UseWienerNs, 1, 3),
    (WienerNsLength, 2, 3),
    (WienerNsUvSym, 1, 3),
    (WienerNsBase, 1, 5),
    (UsePcWiener, 1, 3),
    (FlexRestorationType, 9, 3),
    (TxbSkip, 100, 3),
    (EobPt16, 3, 6),
    (EobPt32, 3, 7),
    (EobPt64, 3, 8),
    (EobPt128, 3, 9),
    (EobPt256, 3, 9),
    (EobPt512, 3, 9),
    (EobPt1024, 3, 9),
    (EobExtra, 1, 3),
    (DcSign, 12, 3),
    (VTxbSkip, 12, 3),
    (CoeffBaseEob, 20, 4),
    (CoeffBaseLfEob, 20, 6),
    (CoeffBase, 200, 5),
    (CoeffBaseLf, 330, 7),
    (CoeffBasePh, 5, 5),
    (CoeffBr, 7, 5),
    (CoeffBrLf, 14, 5),
    (CoeffBrUv, 4, 5),
    (CoeffBaseLfUv, 12, 7),
    (CoeffBaseLfEobUv, 4, 6),
    (CoeffBaseUv, 12, 5),
    (CoeffBaseEobUv, 4, 4),
    (CoeffBaseBob, 9, 4),
    (CoeffBrIdtx, 21, 5),
    (CoeffBaseIdtx, 21, 5),
    (IdtxSign, 27, 3),
  ];

  internal static void FillOthers(ushort[] cdf, bool isReduced) {
    _WarpMv.CopyTo(cdf.AsSpan(WarpMv));
    _TipPredMode.CopyTo(cdf.AsSpan(TipPredMode));
    _WarpIdx.CopyTo(cdf.AsSpan(WarpIdx));
    _WarpWithMvd.CopyTo(cdf.AsSpan(WarpWithMvd));
    _IsWarp.CopyTo(cdf.AsSpan(IsWarp));
    _UseGdf.CopyTo(cdf.AsSpan(UseGdf));
    _BruMode.CopyTo(cdf.AsSpan(BruMode));
    _CdefIndex0.CopyTo(cdf.AsSpan(CdefIndex0));
    _CdefIndexMinus1With3.CopyTo(cdf.AsSpan(CdefIndexMinus1With3));
    _CdefIndexMinus1With4.CopyTo(cdf.AsSpan(CdefIndexMinus1With4));
    _CdefIndexMinus1With5.CopyTo(cdf.AsSpan(CdefIndexMinus1With5));
    _CdefIndexMinus1With6.CopyTo(cdf.AsSpan(CdefIndexMinus1With6));
    _CdefIndexMinus1With7.CopyTo(cdf.AsSpan(CdefIndexMinus1With7));
    _CdefIndexMinus1With8.CopyTo(cdf.AsSpan(CdefIndexMinus1With8));
    _WarpDeltaPrecision.CopyTo(cdf.AsSpan(WarpDeltaPrecision));
    _WarpDeltaParamLow.CopyTo(cdf.AsSpan(WarpDeltaParamLow));
    _WarpDeltaParamHigh.CopyTo(cdf.AsSpan(WarpDeltaParamHigh));
    _WarpDeltaParamSign.CopyTo(cdf.AsSpan(WarpDeltaParamSign));
    _YModeSet.CopyTo(cdf.AsSpan(YModeSet));
    _YModeIndex.CopyTo(cdf.AsSpan(YModeIndex));
    _YModeOffset.CopyTo(cdf.AsSpan(YModeOffset));
    _CwpIdx.CopyTo(cdf.AsSpan(CwpIdx));
    _FscMode.CopyTo(cdf.AsSpan(FscMode));
    _MrlIndex.CopyTo(cdf.AsSpan(MrlIndex));
    _MrlSecIndex.CopyTo(cdf.AsSpan(MrlSecIndex));
    _UseDpcmY.CopyTo(cdf.AsSpan(UseDpcmY));
    _DpcmModeY.CopyTo(cdf.AsSpan(DpcmModeY));
    _UseDpcmUv.CopyTo(cdf.AsSpan(UseDpcmUv));
    _DpcmModeUv.CopyTo(cdf.AsSpan(DpcmModeUv));
    _UVModeCflNotAllowed.CopyTo(cdf.AsSpan(UVModeCflNotAllowed));
    _IsCfl.CopyTo(cdf.AsSpan(IsCfl));
    _Intrabc.CopyTo(cdf.AsSpan(Intrabc));
    _IntrabcPrecision.CopyTo(cdf.AsSpan(IntrabcPrecision));
    _IntrabcMode.CopyTo(cdf.AsSpan(IntrabcMode));
    _MorphPred.CopyTo(cdf.AsSpan(MorphPred));
    _RegionType.CopyTo(cdf.AsSpan(RegionType));
    _DipMode.CopyTo(cdf.AsSpan(DipMode));
    _UseDip.CopyTo(cdf.AsSpan(UseDip));
    _DoSquareSplit.CopyTo(cdf.AsSpan(DoSquareSplit));
    _DoSplit.CopyTo(cdf.AsSpan(DoSplit));
    _RectType.CopyTo(cdf.AsSpan(RectType));
    _DoExtPartition.CopyTo(cdf.AsSpan(DoExtPartition));
    _DoUneven4wayPartition.CopyTo(cdf.AsSpan(DoUneven4wayPartition));
    _SegIdExtFlag.CopyTo(cdf.AsSpan(SegIdExtFlag));
    _SegmentId.CopyTo(cdf.AsSpan(SegmentId));
    _SegmentIdExt.CopyTo(cdf.AsSpan(SegmentIdExt));
    _SegmentIdPredicted.CopyTo(cdf.AsSpan(SegmentIdPredicted));
    (isReduced ? _TxPartitionTypeReduced : _TxPartitionType).CopyTo(cdf.AsSpan(TxPartitionType));
    _Tx2or3PartitionType.CopyTo(cdf.AsSpan(Tx2or3PartitionType));
    _TxDoPartition.CopyTo(cdf.AsSpan(TxDoPartition));
    _LosslessTxSize.CopyTo(cdf.AsSpan(LosslessTxSize));
    _LosslessInterTxType.CopyTo(cdf.AsSpan(LosslessInterTxType));
    _SecTxType.CopyTo(cdf.AsSpan(SecTxType));
    _CctxType.CopyTo(cdf.AsSpan(CctxType));
    _MostProbableStxSet.CopyTo(cdf.AsSpan(MostProbableStxSet));
    _MostProbableStxSetAdst.CopyTo(cdf.AsSpan(MostProbableStxSetAdst));
    _InterpFilter.CopyTo(cdf.AsSpan(InterpFilter));
    _UseLocalWarp.CopyTo(cdf.AsSpan(UseLocalWarp));
    _UseExtendWarp.CopyTo(cdf.AsSpan(UseExtendWarp));
    _SingleMode.CopyTo(cdf.AsSpan(SingleMode));
    _UseBawp.CopyTo(cdf.AsSpan(UseBawp));
    _UseBawpChroma.CopyTo(cdf.AsSpan(UseBawpChroma));
    _ExplicitBawp.CopyTo(cdf.AsSpan(ExplicitBawp));
    _ExplicitBawpScale.CopyTo(cdf.AsSpan(ExplicitBawpScale));
    _IsJoint.CopyTo(cdf.AsSpan(IsJoint));
    _CompoundModeNonJoint.CopyTo(cdf.AsSpan(CompoundModeNonJoint));
    _CompoundModeSameRefs.CopyTo(cdf.AsSpan(CompoundModeSameRefs));
    _UseOptflow.CopyTo(cdf.AsSpan(UseOptflow));
    _TipMode.CopyTo(cdf.AsSpan(TipMode));
    _UseRefinemv.CopyTo(cdf.AsSpan(UseRefinemv));
    _DrlMode.CopyTo(cdf.AsSpan(DrlMode));
    _SkipDrlMode.CopyTo(cdf.AsSpan(SkipDrlMode));
    _TipDrlMode.CopyTo(cdf.AsSpan(TipDrlMode));
    _IsInter.CopyTo(cdf.AsSpan(IsInter));
    _CompMode.CopyTo(cdf.AsSpan(CompMode));
    _SkipMode.CopyTo(cdf.AsSpan(SkipMode));
    _Skip.CopyTo(cdf.AsSpan(Skip));
    _CompRef0.CopyTo(cdf.AsSpan(CompRef0));
    _CompRef1.CopyTo(cdf.AsSpan(CompRef1));
    _SingleRef.CopyTo(cdf.AsSpan(SingleRef));
    _UseMostProbablePrecision.CopyTo(cdf.AsSpan(UseMostProbablePrecision));
    _PbMvPrecision.CopyTo(cdf.AsSpan(PbMvPrecision));
    _MvJointAdaptive.CopyTo(cdf.AsSpan(MvJointAdaptive));
    _AmvdIndices.CopyTo(cdf.AsSpan(AmvdIndices));
    _JointShellSet.CopyTo(cdf.AsSpan(JointShellSet));
    _JointShellSet.CopyTo(cdf.AsSpan(JointShellSet + 3));
    _JointShell0Class0.CopyTo(cdf.AsSpan(JointShell0Class0));
    _JointShell0Class0.CopyTo(cdf.AsSpan(JointShell0Class0 + 6));
    _JointShell1Class0.CopyTo(cdf.AsSpan(JointShell1Class0));
    _JointShell1Class0.CopyTo(cdf.AsSpan(JointShell1Class0 + 7));
    _JointShell3Class0.CopyTo(cdf.AsSpan(JointShell3Class0));
    _JointShell3Class0.CopyTo(cdf.AsSpan(JointShell3Class0 + 8));
    _JointShell4Class0.CopyTo(cdf.AsSpan(JointShell4Class0));
    _JointShell4Class0.CopyTo(cdf.AsSpan(JointShell4Class0 + 8));
    _JointShell5Class0.CopyTo(cdf.AsSpan(JointShell5Class0));
    _JointShell5Class0.CopyTo(cdf.AsSpan(JointShell5Class0 + 9));
    _JointShell6Class0.CopyTo(cdf.AsSpan(JointShell6Class0));
    _JointShell6Class0.CopyTo(cdf.AsSpan(JointShell6Class0 + 9));
    _JointShell0Class1.CopyTo(cdf.AsSpan(JointShell0Class1));
    _JointShell0Class1.CopyTo(cdf.AsSpan(JointShell0Class1 + 7));
    _JointShell1Class1.CopyTo(cdf.AsSpan(JointShell1Class1));
    _JointShell1Class1.CopyTo(cdf.AsSpan(JointShell1Class1 + 7));
    _JointShell3Class1.CopyTo(cdf.AsSpan(JointShell3Class1));
    _JointShell3Class1.CopyTo(cdf.AsSpan(JointShell3Class1 + 8));
    _JointShell4Class1.CopyTo(cdf.AsSpan(JointShell4Class1));
    _JointShell4Class1.CopyTo(cdf.AsSpan(JointShell4Class1 + 9));
    _JointShell5Class1.CopyTo(cdf.AsSpan(JointShell5Class1));
    _JointShell5Class1.CopyTo(cdf.AsSpan(JointShell5Class1 + 9));
    _JointShell6Class1.CopyTo(cdf.AsSpan(JointShell6Class1));
    _JointShell6Class1.CopyTo(cdf.AsSpan(JointShell6Class1 + 9));
    _JointShellLastTwoClasses.CopyTo(cdf.AsSpan(JointShellLastTwoClasses));
    _JointShellLastTwoClasses.CopyTo(cdf.AsSpan(JointShellLastTwoClasses + 3));
    _ShellOffsetLowClass.CopyTo(cdf.AsSpan(ShellOffsetLowClass));
    _ShellOffsetLowClass.CopyTo(cdf.AsSpan(ShellOffsetLowClass + 6));
    _ShellOffsetClass2.CopyTo(cdf.AsSpan(ShellOffsetClass2));
    _ShellOffsetClass2.CopyTo(cdf.AsSpan(ShellOffsetClass2 + 3));
    _ShellOffsetOtherClass.CopyTo(cdf.AsSpan(ShellOffsetOtherClass));
    _ShellOffsetOtherClass.CopyTo(cdf.AsSpan(ShellOffsetOtherClass + 48));
    _ColMvGreater.CopyTo(cdf.AsSpan(ColMvGreater));
    _ColMvGreater.CopyTo(cdf.AsSpan(ColMvGreater + 6));
    _ColMvIndex.CopyTo(cdf.AsSpan(ColMvIndex));
    _ColMvIndex.CopyTo(cdf.AsSpan(ColMvIndex + 12));
    _JmvdScaleMode.CopyTo(cdf.AsSpan(JmvdScaleMode));
    _JmvdAdaptiveScaleMode.CopyTo(cdf.AsSpan(JmvdAdaptiveScaleMode));
    _PaletteYMode.CopyTo(cdf.AsSpan(PaletteYMode));
    _IdentityRowY.CopyTo(cdf.AsSpan(IdentityRowY));
    _PaletteYSize.CopyTo(cdf.AsSpan(PaletteYSize));
    _PaletteSize2YColor.CopyTo(cdf.AsSpan(PaletteSize2YColor));
    _PaletteSize3YColor.CopyTo(cdf.AsSpan(PaletteSize3YColor));
    _PaletteSize4YColor.CopyTo(cdf.AsSpan(PaletteSize4YColor));
    _PaletteSize5YColor.CopyTo(cdf.AsSpan(PaletteSize5YColor));
    _PaletteSize6YColor.CopyTo(cdf.AsSpan(PaletteSize6YColor));
    _PaletteSize7YColor.CopyTo(cdf.AsSpan(PaletteSize7YColor));
    _PaletteSize8YColor.CopyTo(cdf.AsSpan(PaletteSize8YColor));
    _DeltaQ.CopyTo(cdf.AsSpan(DeltaQ));
    _IntraTxTypeLong.CopyTo(cdf.AsSpan(IntraTxTypeLong));
    _InterTxTypeLong.CopyTo(cdf.AsSpan(InterTxTypeLong));
    _IsLongSideDct.CopyTo(cdf.AsSpan(IsLongSideDct));
    _IntraTxTypeSet1.CopyTo(cdf.AsSpan(IntraTxTypeSet1));
    _IntraTxTypeSet2.CopyTo(cdf.AsSpan(IntraTxTypeSet2));
    _InterTxTypeSet1.CopyTo(cdf.AsSpan(InterTxTypeSet1));
    _InterTxTypeSet2.CopyTo(cdf.AsSpan(InterTxTypeSet2));
    _InterTxTypeSet3.CopyTo(cdf.AsSpan(InterTxTypeSet3));
    _InterTxTypeSet4.CopyTo(cdf.AsSpan(InterTxTypeSet4));
    _InterTxTypeIndexSet1.CopyTo(cdf.AsSpan(InterTxTypeIndexSet1));
    _InterTxTypeIndexSet2.CopyTo(cdf.AsSpan(InterTxTypeIndexSet2));
    _InterTxTypeOffsetSet1.CopyTo(cdf.AsSpan(InterTxTypeOffsetSet1));
    _InterTxTypeOffsetSet2.CopyTo(cdf.AsSpan(InterTxTypeOffsetSet2));
    _InterIntra.CopyTo(cdf.AsSpan(InterIntra));
    _WarpInterIntra.CopyTo(cdf.AsSpan(WarpInterIntra));
    _CflSign.CopyTo(cdf.AsSpan(CflSign));
    _WedgeInterIntra.CopyTo(cdf.AsSpan(WedgeInterIntra));
    _CompGroupIdx.CopyTo(cdf.AsSpan(CompGroupIdx));
    _CompoundType.CopyTo(cdf.AsSpan(CompoundType));
    _InterIntraMode.CopyTo(cdf.AsSpan(InterIntraMode));
    _WedgeQuad.CopyTo(cdf.AsSpan(WedgeQuad));
    _WedgeAngle.CopyTo(cdf.AsSpan(WedgeAngle));
    _WedgeDist1.CopyTo(cdf.AsSpan(WedgeDist1));
    _WedgeDist2.CopyTo(cdf.AsSpan(WedgeDist2));
    _CflAlpha.CopyTo(cdf.AsSpan(CflAlpha));
    _CflIndex.CopyTo(cdf.AsSpan(CflIndex));
    _CflMhDir.CopyTo(cdf.AsSpan(CflMhDir));
    _CflMhccp.CopyTo(cdf.AsSpan(CflMhccp));
    _UseAmvd.CopyTo(cdf.AsSpan(UseAmvd));
    _CcsoBlk.CopyTo(cdf.AsSpan(CcsoBlk));
    _UseWienerNs.CopyTo(cdf.AsSpan(UseWienerNs));
    _WienerNsLength.CopyTo(cdf.AsSpan(WienerNsLength));
    _WienerNsUvSym.CopyTo(cdf.AsSpan(WienerNsUvSym));
    _WienerNsBase.CopyTo(cdf.AsSpan(WienerNsBase));
    _UsePcWiener.CopyTo(cdf.AsSpan(UsePcWiener));
    _FlexRestorationType.CopyTo(cdf.AsSpan(FlexRestorationType));
  }

  internal static void FillCoefficients(ushort[] cdf, int quantizer) {
    _Fill(cdf, TxbSkip, _TxbSkip, quantizer);
    _Fill(cdf, EobPt16, _EobPt16, quantizer);
    _Fill(cdf, EobPt32, _EobPt32, quantizer);
    _Fill(cdf, EobPt64, _EobPt64, quantizer);
    _Fill(cdf, EobPt128, _EobPt128, quantizer);
    _Fill(cdf, EobPt256, _EobPt256, quantizer);
    _Fill(cdf, EobPt512, _EobPt512, quantizer);
    _Fill(cdf, EobPt1024, _EobPt1024, quantizer);
    _Fill(cdf, EobExtra, _EobExtra, quantizer);
    _Fill(cdf, DcSign, _DcSign, quantizer);
    _Fill(cdf, VTxbSkip, _VTxbSkip, quantizer);
    _Fill(cdf, CoeffBaseEob, _CoeffBaseEob, quantizer);
    _Fill(cdf, CoeffBaseLfEob, _CoeffBaseLfEob, quantizer);
    _Fill(cdf, CoeffBase, _CoeffBase, quantizer);
    _Fill(cdf, CoeffBaseLf, _CoeffBaseLf, quantizer);
    _Fill(cdf, CoeffBasePh, _CoeffBasePh, quantizer);
    _Fill(cdf, CoeffBr, _CoeffBr, quantizer);
    _Fill(cdf, CoeffBrLf, _CoeffBrLf, quantizer);
    _Fill(cdf, CoeffBrUv, _CoeffBrUv, quantizer);
    _Fill(cdf, CoeffBaseLfUv, _CoeffBaseLfUv, quantizer);
    _Fill(cdf, CoeffBaseLfEobUv, _CoeffBaseLfEobUv, quantizer);
    _Fill(cdf, CoeffBaseUv, _CoeffBaseUv, quantizer);
    _Fill(cdf, CoeffBaseEobUv, _CoeffBaseEobUv, quantizer);
    _Fill(cdf, CoeffBaseBob, _CoeffBaseBob, quantizer);
    _Fill(cdf, CoeffBrIdtx, _CoeffBrIdtx, quantizer);
    _Fill(cdf, CoeffBaseIdtx, _CoeffBaseIdtx, quantizer);
    _Fill(cdf, IdtxSign, _IdtxSign, quantizer);
  }

  private static void _Fill(ushort[] cdf, int offset, ReadOnlySpan<ushort> values, int quantizer) {
    var size = values.Length / 4;
    values.Slice(quantizer * size, size).CopyTo(cdf.AsSpan(offset));
  }

  private static ReadOnlySpan<ushort> _WarpMv => [
      15095, 1, 0,
  ];

  private static ReadOnlySpan<ushort> _TipPredMode => [
      22129, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _WarpIdx => [
      18903, 0, 0, 24500, 90, 0, 25360, 75, 0,
  ];

  private static ReadOnlySpan<ushort> _WarpWithMvd => [
      18452, 1, 0,
  ];

  private static ReadOnlySpan<ushort> _IsWarp => [
      25999, 1, 0, 14478, 7, 0, 10868, 6, 0, 5256, 31, 0, 2722, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _UseGdf => [
      14593, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _BruMode => [
      4124, 16615, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _CdefIndex0 => [
      29034, 32, 0, 16472, 32, 0, 5751, 32, 0, 3115, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _CdefIndexMinus1With3 => [
      17708, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _CdefIndexMinus1With4 => [
      13413, 24899, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _CdefIndexMinus1With5 => [
      10588, 19866, 26664, 37, 0,
  ];

  private static ReadOnlySpan<ushort> _CdefIndexMinus1With6 => [
      10131, 17874, 23876, 28766, 37, 0,
  ];

  private static ReadOnlySpan<ushort> _CdefIndexMinus1With7 => [
      8363, 15451, 20811, 25453, 29393, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _CdefIndexMinus1With8 => [
      7372, 13867, 18969, 23278, 26977, 30156, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _WarpDeltaPrecision => [
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 31107, 56, 0, 27357, 31, 0, 26435, 26, 0, 22585, 26, 0, 20146, 27, 0, 18671, 32, 0, 18210, 32, 0, 17968, 25,
      0, 17451, 40, 0, 16736, 25, 0, 16040, 25, 0, 15633, 25, 0, 13952, 25, 0, 14893, 25, 0, 13323, 25, 0, 11830, 50, 0, 16384, 0, 0, 16384, 0, 0, 21783,
      28, 0, 20345, 15, 0, 19398, 25, 0, 17823, 35, 0, 16384, 0, 0, 16384, 0, 0, 20066, 25, 0, 18893, 5, 0,
  ];

  private static ReadOnlySpan<ushort> _WarpDeltaParamLow => [
      8995, 22970, 25406, 29673, 30295, 31670, 31863, 0, 0, 13333, 24012, 26545, 30183, 30839, 31958, 32139, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _WarpDeltaParamHigh => [
      8959, 14388, 19825, 21810, 25035, 28077, 29469, 15, 0, 9199, 14146, 19484, 21591, 24614, 28015, 29538, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _WarpDeltaParamSign => [
      14285, 93, 0,
  ];

  private static ReadOnlySpan<ushort> _YModeSet => [
      28863, 31022, 31724, 93, 0,
  ];

  private static ReadOnlySpan<ushort> _YModeIndex => [
      15175, 20075, 21728, 24098, 26405, 27655, 28860, 5, 0, 10114, 14957, 16815, 19127, 20147, 25583, 27169, 0, 0, 5636, 9004, 10456, 12122, 12744,
      20325, 25607, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _YModeOffset => [
      12743, 18172, 20194, 23648, 26419, 6, 0, 8976, 16084, 20827, 24595, 28496, 75, 0, 8784, 14556, 19710, 24903, 28724, 75, 0,
  ];

  private static ReadOnlySpan<ushort> _CwpIdx => [
      21704, 56, 0, 15990, 31, 0, 12544, 57, 0, 25638, 62, 0,
  ];

  private static ReadOnlySpan<ushort> _FscMode => [
      30503, 3, 0, 31244, 3, 0, 32254, 78, 0, 32324, 93, 0, 32582, 93, 0, 32691, 93, 0, 27437, 0, 0, 27242, 90, 0, 28040, 76, 0, 27589, 76, 0, 27234, 7,
      0, 23583, 62, 0, 26068, 75, 0, 22635, 75, 0, 22069, 6, 0, 19218, 32, 0, 13701, 31, 0, 4636, 38, 0, 16384, 0, 0, 16384, 0, 0, 32016, 15, 0, 32403,
      93, 0, 32583, 15, 0, 32683, 76, 0,
  ];

  private static ReadOnlySpan<ushort> _MrlIndex => [
      29573, 31193, 32023, 78, 0, 21812, 27066, 30279, 75, 0, 16076, 23806, 28762, 1, 0,
  ];

  private static ReadOnlySpan<ushort> _MrlSecIndex => [
      19678, 6, 0, 12287, 6, 0, 9574, 6, 0,
  ];

  private static ReadOnlySpan<ushort> _UseDpcmY => [
      16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _DpcmModeY => [
      16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _UseDpcmUv => [
      16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _DpcmModeUv => [
      16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _UVModeCflNotAllowed => [
      9363, 20957, 22865, 24753, 26411, 27983, 30428, 31, 0, 21282, 23610, 28208, 29311, 30348, 31158, 31491, 30, 0,
  ];

  private static ReadOnlySpan<ushort> _IsCfl => [
      20441, 30, 0, 11610, 6, 0, 4643, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _Intrabc => [
      32085, 5, 0, 15172, 30, 0, 4503, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _IntrabcPrecision => [
      19778, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _IntrabcMode => [
      29993, 6, 0,
  ];

  private static ReadOnlySpan<ushort> _MorphPred => [
      31715, 55, 0, 19667, 1, 0, 10555, 91, 0,
  ];

  private static ReadOnlySpan<ushort> _RegionType => [
      2635, 25, 0, 883, 25, 0, 503, 50, 0, 279, 55, 0,
  ];

  private static ReadOnlySpan<ushort> _DipMode => [
      5753, 15408, 19070, 22631, 27578, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _UseDip => [
      11914, 31, 0, 5128, 31, 0, 3555, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _DoSquareSplit => [
      18000, 7, 0, 10521, 37, 0, 11395, 62, 0, 4419, 32, 0, 12996, 85, 0, 8185, 55, 0, 10979, 36, 0, 5010, 32, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _DoSplit => [
      28084, 3, 0, 23755, 93, 0, 23634, 93, 0, 19368, 3, 0, 24961, 0, 0, 14941, 1, 0, 16154, 1, 0, 5905, 0, 0, 21934, 0, 0, 10440, 26, 0, 11984, 31, 0,
      3474, 0, 0, 20492, 16, 0, 6963, 6, 0, 8099, 26, 0, 1529, 0, 0, 24117, 92, 0, 7871, 10, 0, 23604, 2, 0, 8429, 30, 0, 27356, 2, 0, 22441, 7, 0, 8897,
      31, 0, 6811, 61, 0, 17592, 16, 0, 5648, 32, 0, 5339, 26, 0, 1082, 26, 0, 26143, 77, 0, 11379, 85, 0, 20142, 93, 0, 7401, 8, 0, 26235, 82, 0, 23674,
      78, 0, 12441, 77, 0, 10482, 75, 0, 20663, 0, 0, 4192, 27, 0, 5274, 33, 0, 713, 1, 0, 28255, 75, 0, 27370, 75, 0, 23527, 0, 0, 20990, 1, 0, 26727,
      0, 0, 21187, 0, 0, 25324, 0, 0, 17838, 0, 0, 26136, 0, 0, 16591, 6, 0, 19838, 1, 0, 10605, 31, 0, 22914, 1, 0, 12609, 31, 0, 11341, 0, 0, 4556, 0,
      0, 24218, 1, 0, 13059, 7, 0, 15378, 32, 0, 5858, 32, 0, 21644, 32, 0, 7767, 31, 0, 8309, 6, 0, 1687, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 25554, 0, 0, 18892, 0, 0, 18530, 0, 0, 10806, 6, 0, 22504, 1, 0, 12140, 31, 0, 11966, 31, 0, 4984, 30, 0, 24460, 31, 0, 8698, 31, 0,
      9655, 31, 0, 2563, 30, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 26227, 0, 0, 16384, 0, 0, 17669, 1, 0, 16384, 0, 0, 26179, 1, 0, 17889, 1, 0, 16384, 0, 0, 16384, 0, 0, 23500, 1, 0, 13115, 31, 0,
      15253, 31, 0, 6458, 55, 0, 22566, 31, 0, 11497, 32, 0, 10045, 31, 0, 3750, 26, 0,
  ];

  private static ReadOnlySpan<ushort> _RectType => [
      14644, 0, 0, 10173, 75, 0, 18529, 0, 0, 16071, 90, 0, 20263, 1, 0, 12813, 1, 0, 26612, 0, 0, 23277, 1, 0, 10594, 76, 0, 7000, 75, 0, 20002, 1, 0,
      12889, 2, 0, 13854, 76, 0, 10750, 1, 0, 18380, 1, 0, 17505, 6, 0, 14430, 7, 0, 11554, 2, 0, 20078, 1, 0, 19097, 76, 0, 15278, 2, 0, 10137, 1, 0,
      21921, 7, 0, 14621, 6, 0, 19330, 2, 0, 15921, 1, 0, 26218, 1, 0, 24318, 1, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16066, 78, 0, 9225, 2, 0, 22849, 31, 0, 14817, 11, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 18543, 75, 0, 13210, 10, 0, 24367, 32, 0, 18417, 25, 0, 24701, 6, 0, 18911, 7, 0, 29590, 1, 0,
      27778, 7, 0, 3400, 1, 0, 935, 90, 0, 10365, 32, 0, 1723, 1, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 15654, 76, 0, 13500, 75, 0,
      19177, 91, 0, 14739, 90, 0, 18769, 75, 0, 13500, 1, 0, 23583, 75, 0, 20927, 75, 0, 15045, 1, 0, 10528, 0, 0, 22474, 6, 0, 14250, 0, 0, 16561, 75,
      0, 11427, 76, 0, 21874, 6, 0, 16344, 90, 0, 21566, 31, 0, 13357, 2, 0, 27355, 1, 0, 24117, 6, 0, 10901, 77, 0, 5780, 0, 0, 19056, 37, 0, 9141, 1,
      0, 20436, 7, 0, 15693, 32, 0, 26536, 6, 0, 23667, 31, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 19241, 7, 0, 13038, 32, 0, 28903, 32, 0, 24802, 32, 0, 9097, 32, 0,
      2749, 6, 0, 15201, 27, 0, 4449, 6, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _DoExtPartition => [
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 31091, 3, 0, 29638, 0, 0, 28924, 0, 0, 28653, 0, 0, 30349, 93, 0, 28265, 75, 0, 27287, 0, 0,
      27721, 0, 0, 29960, 93, 0, 28345, 90, 0, 27302, 90, 0, 27252, 75, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 30342, 1, 0, 27563, 6, 0, 26168, 6, 0, 23089, 32, 0, 30643, 0, 0, 28683, 1, 0, 28009, 0, 0,
      26186, 0, 0, 29222, 1, 0, 25740, 0, 0, 24079, 6, 0, 19806, 76, 0, 29409, 90, 0, 26825, 93, 0, 25919, 93, 0, 24417, 93, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 26866, 30, 0, 24499, 25, 0, 24732, 31, 0, 23387, 25, 0, 27477, 30, 0,
      25837, 31, 0, 24621, 31, 0, 23604, 5, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 24384, 26, 0,
      22113, 32, 0, 21798, 2, 0, 20067, 6, 0, 26220, 31, 0, 22997, 30, 0, 22249, 31, 0, 20091, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _DoUneven4wayPartition => [
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 25789, 31, 0, 25290, 32, 0, 24270, 31, 0,
      22994, 31, 0, 25801, 1, 0, 25260, 7, 0, 24041, 1, 0, 24281, 1, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 23038, 6, 0, 19972, 40, 0, 19723, 8, 0, 17939, 0, 0, 15574, 6, 0, 13761, 76, 0, 12917, 91, 0,
      11328, 75, 0, 17295, 32, 0, 14463, 38, 0, 14724, 6, 0, 11653, 1, 0, 13202, 32, 0, 10929, 7, 0, 10348, 7, 0, 8276, 1, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 24728, 31, 0,
      22673, 31, 0, 21033, 6, 0, 20321, 1, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 24631, 67, 0,
      21363, 15, 0, 20201, 15, 0, 17529, 82, 0, 21042, 3, 0, 18640, 80, 0, 18183, 91, 0, 15590, 76, 0,
  ];

  private static ReadOnlySpan<ushort> _SegIdExtFlag => [
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _SegmentId => [
      5622, 7893, 16093, 18233, 27809, 28373, 32533, 0, 0, 14274, 18230, 22557, 24935, 29980, 30851, 32344, 0, 0, 27527, 28487, 28723, 28890, 32397,
      32647, 32679, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _SegmentIdExt => [
      4096, 8192, 12288, 16384, 20480, 24576, 28672, 0, 0, 4096, 8192, 12288, 16384, 20480, 24576, 28672, 0, 0, 4096, 8192, 12288, 16384, 20480, 24576,
      28672, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _SegmentIdPredicted => [
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _TxPartitionType => [
      32744, 32748, 32752, 32756, 32760, 32764, 60, 0, 3006, 22888, 27132, 29972, 29976, 32724, 31, 0, 3673, 8849, 27652, 27656, 29944, 29948, 31, 0,
      5219, 19419, 28052, 28836, 29528, 31296, 31, 0, 3055, 19649, 22157, 27038, 27466, 31646, 31, 0, 6044, 11255, 26170, 26493, 28585, 29584, 31, 0,
      5896, 20361, 25685, 27552, 28695, 31097, 31, 0, 2355, 17601, 21703, 26050, 27881, 31397, 32, 0, 4701, 13502, 24958, 26413, 28166, 30129, 32, 0,
      3319, 16449, 21641, 27154, 29260, 31512, 32, 0, 2526, 17088, 19643, 29378, 29382, 32724, 31, 0, 2298, 4406, 23886, 23890, 30148, 30152, 31, 0,
      1553, 16160, 18679, 27983, 29592, 32139, 32, 0, 2316, 4714, 22731, 23797, 29514, 30077, 37, 0, 10790, 22602, 32736, 32740, 32744, 32748, 32, 0,
      14384, 19116, 26545, 28687, 28691, 32724, 31, 0, 13910, 21690, 26343, 26347, 28432, 28436, 31, 0, 15891, 21712, 28890, 29571, 30307, 31363, 32, 0,
      15946, 19447, 20270, 23423, 23858, 31148, 32, 0, 16053, 16957, 20312, 20924, 24770, 25959, 32, 0, 18479, 23053, 26582, 26966, 27567, 29836, 62, 0,
      9312, 11882, 14354, 17792, 19827, 29477, 62, 0, 8490, 10668, 13295, 15353, 19952, 22575, 62, 0, 6404, 12066, 16173, 20041, 24512, 28421, 62, 0,
      10019, 14455, 17658, 27012, 27016, 32724, 37, 0, 9479, 14904, 19374, 19378, 28027, 28031, 37, 0, 3717, 7198, 8103, 20546, 23558, 31447, 62, 0,
      4058, 5429, 8987, 13978, 25126, 26655, 62, 0, 32434, 32490, 32545, 32601, 32657, 32712, 50, 0, 1491, 14241, 29930, 32517, 32524, 32724, 57, 0,
      1719, 16525, 31000, 31004, 32575, 32579, 30, 0, 1645, 16749, 29324, 30425, 32016, 32485, 62, 0, 2908, 15802, 24689, 28470, 32122, 32542, 25, 0,
      3470, 17931, 25841, 29589, 31907, 32465, 43, 0, 5638, 19594, 28693, 29977, 30703, 32154, 50, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681,
      9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 2734, 12129, 30342, 31805, 31844, 32724, 50, 0, 3849, 21783,
      31043, 31056, 32181, 32193, 65, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043,
      18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725,
      23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406,
      28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0,
      0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681,
      9362, 14043, 18725, 23406, 28087, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _TxPartitionTypeReduced => [
      4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681,
      9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362,
      14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043,
      18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725,
      23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406,
      28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0,
      0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681,
      9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362,
      14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043,
      18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725,
      23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406,
      28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0,
      0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681,
      9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362,
      14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043,
      18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725,
      23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406,
      28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0, 4681, 9362, 14043, 18725, 23406, 28087, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _Tx2or3PartitionType => [
      25131, 30, 0, 24514, 30, 0, 19534, 6, 0, 18637, 0, 0, 30226, 50, 0, 30703, 33, 0, 16384, 0, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _TxDoPartition => [
      26330, 30, 0, 29620, 0, 0, 20420, 30, 0, 21694, 31, 0, 13317, 31, 0, 15391, 31, 0, 15952, 31, 0, 14736, 31, 0, 13810, 5, 0, 31646, 55, 0, 32393,
      25, 0, 30802, 26, 0, 30485, 31, 0, 20759, 32, 0, 22159, 1, 0, 26832, 31, 0, 27351, 1, 0, 24696, 1, 0, 29308, 0, 0, 32550, 93, 0, 27963, 1, 0,
      27618, 31, 0, 22367, 7, 0, 23478, 35, 0, 16384, 0, 0, 16384, 0, 0, 27990, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _LosslessTxSize => [
      16384, 1, 0, 16384, 1, 0, 16384, 75, 0, 16384, 75, 0, 16384, 75, 0, 16384, 75, 0, 16384, 75, 0, 16384, 75, 0,
  ];

  private static ReadOnlySpan<ushort> _LosslessInterTxType => [
      16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _SecTxType => [
      4486, 15589, 26440, 75, 0, 2357, 9504, 16641, 5, 0, 1364, 8034, 14431, 0, 0, 2472, 8725, 13853, 76, 0, 7523, 11681, 14783, 1, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 10490, 15394, 22206, 31, 0, 13967, 16953, 23109, 31, 0, 20191, 21727, 25818, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _CctxType => [
      14350, 14836, 16054, 17075, 19408, 28530, 62, 0,
  ];

  private static ReadOnlySpan<ushort> _MostProbableStxSet => [
      20712, 26263, 30623, 32732, 32736, 32740, 55, 0,
  ];

  private static ReadOnlySpan<ushort> _MostProbableStxSetAdst => [
      15897, 26144, 30010, 5, 0,
  ];

  private static ReadOnlySpan<ushort> _InterpFilter => [
      29975, 32748, 25, 0, 2076, 32703, 75, 0, 19, 1768, 15, 0, 17314, 27415, 31, 0, 31286, 31994, 0, 0, 9581, 32608, 31, 0, 535, 1036, 0, 0, 24819,
      27722, 31, 0, 10923, 21845, 0, 0, 10923, 21845, 0, 0, 10923, 21845, 0, 0, 10923, 21845, 0, 0, 10923, 21845, 0, 0, 10923, 21845, 0, 0, 10923, 21845,
      0, 0, 10923, 21845, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _UseLocalWarp => [
      14877, 1, 0, 12801, 0, 0, 6885, 6, 0, 2987, 30, 0,
  ];

  private static ReadOnlySpan<ushort> _UseExtendWarp => [
      20359, 0, 0, 20310, 75, 0, 21759, 75, 0,
  ];

  private static ReadOnlySpan<ushort> _SingleMode => [
      10043, 11100, 6, 0, 21561, 21758, 1, 0, 25411, 25714, 0, 0, 14117, 14341, 0, 0, 18288, 18577, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _UseBawp => [
      26456, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _UseBawpChroma => [
      5121, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _ExplicitBawp => [
      26966, 31, 0, 15275, 6, 0, 14613, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _ExplicitBawpScale => [
      21998, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _IsJoint => [
      24720, 0, 0, 32764, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _CompoundModeNonJoint => [
      12177, 20001, 23193, 24448, 26, 0, 21192, 25117, 27806, 27948, 31, 0, 26779, 28724, 30192, 30249, 25, 0, 12506, 17871, 21295, 21389, 31, 0, 16948,
      20335, 22582, 22617, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _CompoundModeSameRefs => [
      6386, 23344, 23348, 31, 0, 10945, 24709, 24714, 31, 0, 11517, 25230, 25258, 31, 0, 7563, 22176, 22180, 31, 0, 6629, 20955, 20966, 6, 0,
  ];

  private static ReadOnlySpan<ushort> _UseOptflow => [
      11582, 31, 0, 24076, 26, 0,
  ];

  private static ReadOnlySpan<ushort> _TipMode => [
      30898, 93, 0, 19665, 0, 0, 9477, 15, 0,
  ];

  private static ReadOnlySpan<ushort> _UseRefinemv => [
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 20204, 25, 0, 17614, 43, 0, 24443, 32, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _DrlMode => [
      15721, 90, 0, 21115, 0, 0, 19567, 1, 0, 17602, 93, 0, 13319, 93, 0, 18692, 93, 0, 19343, 90, 0, 18207, 90, 0, 17908, 93, 0, 18304, 93, 0, 22157,
      90, 0, 23233, 90, 0, 22782, 90, 0, 22353, 93, 0, 22457, 93, 0,
  ];

  private static ReadOnlySpan<ushort> _SkipDrlMode => [
      21634, 0, 0, 17376, 0, 0, 18432, 75, 0,
  ];

  private static ReadOnlySpan<ushort> _TipDrlMode => [
      30662, 0, 0, 23823, 6, 0, 21676, 6, 0,
  ];

  private static ReadOnlySpan<ushort> _IsInter => [
      1522, 1, 0, 14381, 0, 0, 10455, 25, 0, 27796, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _CompMode => [
      26924, 15, 0, 25000, 1, 0, 17949, 1, 0, 13581, 6, 0, 7034, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _SkipMode => [
      30964, 93, 0, 21769, 0, 0, 12484, 15, 0,
  ];

  private static ReadOnlySpan<ushort> _Skip => [
      25865, 25, 0, 14316, 0, 0, 4598, 0, 0, 25612, 6, 0, 12366, 1, 0, 3320, 90, 0,
  ];

  private static ReadOnlySpan<ushort> _CompRef0 => [
      9272, 32, 0, 17175, 62, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 1385, 0, 0, 4439, 31, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 521, 0, 0, 1854, 25, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _CompRef1 => [
      30729, 75, 0, 29403, 5, 0, 29037, 6, 0, 29355, 31, 0, 28573, 5, 0, 27396, 7, 0, 16384, 0, 0, 19315, 31, 0, 27821, 6, 0, 27892, 31, 0, 28695, 30, 0,
      29637, 51, 0, 30432, 0, 0, 20290, 31, 0, 19855, 37, 0, 18567, 62, 0, 18331, 37, 0, 14241, 62, 0, 16384, 0, 0, 5725, 31, 0, 13420, 31, 0, 12780, 32,
      0, 10781, 62, 0, 6424, 62, 0, 11634, 31, 0, 10093, 31, 0, 6065, 31, 0, 5408, 31, 0, 6411, 31, 0, 4075, 30, 0, 16384, 0, 0, 898, 15, 0, 3127, 1, 0,
      1775, 5, 0, 1217, 6, 0, 591, 5, 0,
  ];

  private static ReadOnlySpan<ushort> _SingleRef => [
      26469, 0, 0, 28870, 30, 0, 29662, 1, 0, 29867, 6, 0, 29772, 6, 0, 29776, 26, 0, 13631, 6, 0, 18185, 37, 0, 19992, 32, 0, 18462, 62, 0, 17451, 37,
      0, 11578, 62, 0, 2599, 0, 0, 5203, 31, 0, 5185, 31, 0, 3671, 31, 0, 3954, 6, 0, 1633, 5, 0,
  ];

  private static ReadOnlySpan<ushort> _UseMostProbablePrecision => [
      20650, 31, 0, 15758, 31, 0, 4571, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _PbMvPrecision => [
      10923, 21845, 0, 0, 31340, 32505, 78, 0, 26039, 32175, 0, 0, 10923, 21845, 0, 0, 32197, 32676, 75, 0, 28679, 32626, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _MvJointAdaptive => [
      4, 17705, 32748, 1, 0,
  ];

  private static ReadOnlySpan<ushort> _AmvdIndices => [
      10549, 15298, 16241, 22533, 27449, 30520, 32080, 26, 0, 9414, 14965, 15966, 22465, 27468, 30628, 32144, 26, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShellSet => [
      31579, 25, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShell0Class0 => [
      4460, 12999, 22505, 30840, 38, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShell1Class0 => [
      7519, 18907, 25563, 29875, 31983, 27, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShell3Class0 => [
      8680, 13723, 18208, 22686, 26722, 30020, 5, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShell4Class0 => [
      4324, 15300, 23690, 28697, 31282, 32359, 1, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShell5Class0 => [
      7497, 17301, 23848, 27438, 29395, 30879, 32003, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShell6Class0 => [
      10667, 20239, 25883, 29670, 31400, 32153, 32579, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShell0Class1 => [
      21329, 30564, 32589, 32649, 32708, 50, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShell1Class1 => [
      24250, 31806, 32676, 32722, 32732, 50, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShell3Class1 => [
      19978, 30160, 32564, 32732, 32736, 32740, 1, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShell4Class1 => [
      19707, 28414, 31240, 31648, 32692, 32717, 32721, 25, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShell5Class1 => [
      18469, 27427, 31562, 32652, 32724, 32728, 32732, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShell6Class1 => [
      17810, 25196, 29372, 31953, 32564, 32720, 32724, 55, 0,
  ];

  private static ReadOnlySpan<ushort> _JointShellLastTwoClasses => [
      16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _ShellOffsetLowClass => [
      14587, 36, 0, 20966, 75, 0,
  ];

  private static ReadOnlySpan<ushort> _ShellOffsetClass2 => [
      13189, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _ShellOffsetOtherClass => [
      17943, 93, 0, 18934, 93, 0, 18928, 93, 0, 18696, 93, 0, 19044, 93, 0, 20362, 93, 0, 20426, 93, 0, 22563, 93, 0, 22190, 93, 0, 23458, 90, 0, 26227,
      2, 0, 30765, 50, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _ColMvGreater => [
      5663, 25, 0, 4856, 90, 0,
  ];

  private static ReadOnlySpan<ushort> _ColMvIndex => [
      13445, 1, 0, 13541, 1, 0, 14045, 1, 0, 12888, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _JmvdScaleMode => [
      23180, 24894, 26548, 29872, 1, 0,
  ];

  private static ReadOnlySpan<ushort> _JmvdAdaptiveScaleMode => [
      23178, 26812, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _PaletteYMode => [
      30045, 62, 0,
  ];

  private static ReadOnlySpan<ushort> _IdentityRowY => [
      22515, 25751, 25, 0, 4014, 5233, 31, 0, 3548, 4163, 33, 0, 12999, 32756, 56, 0,
  ];

  private static ReadOnlySpan<ushort> _PaletteYSize => [
      8779, 15095, 20777, 24903, 27923, 30403, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _PaletteSize2YColor => [
      28140, 90, 0, 16384, 0, 0, 8582, 6, 0, 27413, 32, 0, 30429, 93, 0,
  ];

  private static ReadOnlySpan<ushort> _PaletteSize3YColor => [
      25350, 29026, 90, 0, 11363, 25273, 7, 0, 6841, 28579, 1, 0, 21350, 26012, 6, 0, 30573, 31646, 93, 0,
  ];

  private static ReadOnlySpan<ushort> _PaletteSize4YColor => [
      23706, 26962, 29060, 0, 0, 9976, 22516, 27382, 1, 0, 6691, 25460, 29234, 6, 0, 18909, 23925, 28403, 31, 0, 30308, 31076, 31818, 93, 0,
  ];

  private static ReadOnlySpan<ushort> _PaletteSize5YColor => [
      24116, 26957, 28486, 29941, 0, 0, 9568, 20472, 24294, 28942, 81, 0, 5706, 25243, 28040, 30406, 76, 0, 20105, 22982, 27024, 28911, 31, 0, 30897,
      31342, 31766, 32199, 93, 0,
  ];

  private static ReadOnlySpan<ushort> _PaletteSize6YColor => [
      20824, 24227, 25926, 27459, 29266, 75, 0, 8141, 18989, 21599, 26182, 28576, 75, 0, 5252, 24340, 26450, 28438, 30625, 75, 0, 19519, 22695, 25587,
      26972, 28423, 6, 0, 30383, 30890, 31247, 31653, 32150, 78, 0,
  ];

  private static ReadOnlySpan<ushort> _PaletteSize7YColor => [
      21628, 24512, 25873, 27054, 28131, 29539, 80, 0, 8028, 18264, 20613, 25424, 27112, 28906, 90, 0, 6489, 22242, 24461, 26394, 28350, 30510, 75, 0,
      22048, 24429, 26990, 27944, 28417, 29574, 76, 0, 30801, 31205, 31472, 31728, 32005, 32305, 93, 0,
  ];

  private static ReadOnlySpan<ushort> _PaletteSize8YColor => [
      22471, 25083, 25984, 26893, 27654, 28750, 29903, 93, 0, 7542, 17057, 19151, 23550, 25459, 27066, 28804, 90, 0, 7582, 20437, 22728, 24622, 26515,
      28579, 30632, 90, 0, 22102, 24144, 26916, 28151, 28846, 29212, 30153, 0, 0, 30524, 30887, 31156, 31393, 31626, 31911, 32281, 93, 0,
  ];

  private static ReadOnlySpan<ushort> _DeltaQ => [
      16594, 23325, 26424, 28225, 29358, 30099, 30613, 56, 0,
  ];

  private static ReadOnlySpan<ushort> _IntraTxTypeLong => [
      10692, 26586, 29231, 31, 0, 26700, 32160, 32748, 6, 0, 26915, 32411, 32748, 6, 0, 8192, 16384, 24576, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _InterTxTypeLong => [
      8347, 20254, 24536, 31, 0, 15994, 26294, 32748, 1, 0, 21212, 27810, 32748, 1, 0, 8192, 16384, 24576, 0, 0, 21815, 25084, 26230, 62, 0, 29354,
      31747, 32748, 37, 0, 31614, 32529, 32748, 36, 0, 8192, 16384, 24576, 0, 0, 10501, 20590, 24181, 31, 0, 17596, 26388, 32748, 37, 0, 15407, 26475,
      32732, 60, 0, 8192, 16384, 24576, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _IsLongSideDct => [
      36, 0, 0, 128, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _IntraTxTypeSet1 => [
      5026, 16816, 19974, 23404, 26845, 30499, 8, 0, 14910, 25257, 26964, 29323, 30237, 31535, 0, 0, 13759, 26108, 27688, 29793, 30265, 31576, 35, 0,
  ];

  private static ReadOnlySpan<ushort> _IntraTxTypeSet2 => [
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _InterTxTypeSet1 => [
      14122, 25, 0, 8962, 31, 0, 16423, 26, 0, 23446, 0, 0, 23352, 25, 0, 17069, 56, 0,
  ];

  private static ReadOnlySpan<ushort> _InterTxTypeSet2 => [
      20835, 0, 0, 30720, 3, 0, 28857, 17, 0,
  ];

  private static ReadOnlySpan<ushort> _InterTxTypeSet3 => [
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _InterTxTypeSet4 => [
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _InterTxTypeIndexSet1 => [
      8914, 10732, 12270, 14822, 17128, 19586, 21964, 25, 0, 1160, 1555, 1972, 3414, 3962, 5151, 5908, 31, 0, 22819, 24338, 25592, 27001, 28395, 29648,
      30990, 25, 0,
  ];

  private static ReadOnlySpan<ushort> _InterTxTypeIndexSet2 => [
      1140, 1725, 2324, 14653, 19072, 23618, 28109, 31, 0, 58, 261, 587, 32317, 32556, 32626, 32708, 2, 0, 17404, 17669, 18403, 24052, 26393, 28506,
      30676, 57, 0,
  ];

  private static ReadOnlySpan<ushort> _InterTxTypeOffsetSet1 => [
      3121, 6470, 9191, 12280, 17811, 22588, 27697, 93, 0, 338, 377, 571, 743, 7932, 11860, 17524, 1, 0, 3314, 7625, 10639, 14206, 19363, 23456, 28033,
      93, 0,
  ];

  private static ReadOnlySpan<ushort> _InterTxTypeOffsetSet2 => [
      8669, 16533, 24855, 93, 0, 9441, 16413, 25276, 90, 0, 8767, 17611, 24876, 10, 0,
  ];

  private static ReadOnlySpan<ushort> _InterIntra => [
      20569, 1, 0, 17106, 1, 0, 20948, 1, 0, 25796, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _WarpInterIntra => [
      16384, 0, 0, 27980, 56, 0, 29163, 56, 0, 30658, 62, 0,
  ];

  private static ReadOnlySpan<ushort> _CflSign => [
      2421, 4332, 11256, 12766, 21386, 28725, 32087, 62, 0,
  ];

  private static ReadOnlySpan<ushort> _WedgeInterIntra => [
      16758, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _CompGroupIdx => [
      17510, 26, 0, 10382, 0, 0, 8336, 31, 0, 6054, 1, 0, 5764, 5, 0, 7154, 10, 0, 15013, 26, 0, 8426, 0, 0, 8278, 1, 0, 4856, 1, 0, 3464, 0, 0, 5295, 0,
      0,
  ];

  private static ReadOnlySpan<ushort> _CompoundType => [
      16894, 31, 0,
  ];

  private static ReadOnlySpan<ushort> _InterIntraMode => [
      1819, 16131, 26802, 32, 0, 1442, 15840, 28441, 1, 0, 1995, 15814, 28221, 7, 0, 3564, 15440, 28048, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _WedgeQuad => [
      6511, 18144, 27374, 1, 0,
  ];

  private static ReadOnlySpan<ushort> _WedgeAngle => [
      10258, 15276, 19997, 26561, 6, 0, 14039, 19183, 26143, 30047, 6, 0, 19564, 22099, 25104, 29960, 1, 0, 13808, 17950, 25715, 29008, 7, 0,
  ];

  private static ReadOnlySpan<ushort> _WedgeDist1 => [
      8203, 16994, 21032, 75, 0,
  ];

  private static ReadOnlySpan<ushort> _WedgeDist2 => [
      14463, 19115, 75, 0,
  ];

  private static ReadOnlySpan<ushort> _CflAlpha => [
      21679, 25305, 30646, 31512, 32537, 32646, 32696, 62, 0, 8262, 16302, 24082, 29422, 31398, 32286, 32525, 62, 0, 17235, 26166, 30378, 31305, 32373,
      32549, 32668, 62, 0, 17618, 25732, 27865, 30338, 31125, 31522, 32238, 62, 0, 17542, 23066, 27907, 28728, 30702, 31165, 31435, 62, 0, 17675, 24802,
      30468, 30783, 31841, 32264, 32422, 62, 0,
  ];

  private static ReadOnlySpan<ushort> _CflIndex => [
      12507, 30, 0,
  ];

  private static ReadOnlySpan<ushort> _CflMhDir => [
      10923, 21845, 0, 0, 8795, 15105, 6, 0, 10433, 15974, 32, 0, 17085, 21689, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _CflMhccp => [
      15499, 30, 0,
  ];

  private static ReadOnlySpan<ushort> _UseAmvd => [
      5980, 15, 0, 6091, 15, 0, 6237, 93, 0, 861, 30, 0, 847, 50, 0, 1198, 66, 0, 456, 53, 0, 431, 68, 0, 849, 68, 0, 409, 68, 0, 385, 68, 0, 581, 68, 0,
      16246, 0, 0, 9696, 0, 0, 8791, 0, 0, 13199, 0, 0, 10624, 0, 0, 8586, 1, 0, 5112, 1, 0, 3920, 3, 0, 3668, 3, 0, 12017, 76, 0, 10177, 75, 0, 9184,
      75, 0, 12111, 6, 0, 8056, 5, 0, 6641, 27, 0,
  ];

  private static ReadOnlySpan<ushort> _CcsoBlk => [
      18469, 62, 0, 16384, 0, 0, 4949, 37, 0, 16384, 0, 0, 23470, 37, 0, 16384, 0, 0, 6666, 37, 0, 16384, 0, 0, 22914, 37, 0, 16384, 0, 0, 6993, 37, 0,
      16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _UseWienerNs => [
      9051, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _WienerNsLength => [
      4898, 56, 0, 6088, 26, 0,
  ];

  private static ReadOnlySpan<ushort> _WienerNsUvSym => [
      29286, 65, 0,
  ];

  private static ReadOnlySpan<ushort> _WienerNsBase => [
      16557, 24352, 29677, 6, 0,
  ];

  private static ReadOnlySpan<ushort> _UsePcWiener => [
      12799, 25, 0,
  ];

  private static ReadOnlySpan<ushort> _FlexRestorationType => [
      25542, 62, 0, 16384, 0, 0, 16384, 0, 0, 25550, 37, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _TxbSkip => [
      25759, 31, 0, 1099, 93, 0, 2762, 5, 0, 7944, 26, 0, 16230, 6, 0, 29076, 31, 0, 8898, 1, 0, 13655, 1, 0, 22348, 0, 0, 16384, 0, 0, 24799, 56, 0,
      3162, 75, 0, 4813, 0, 0, 13562, 1, 0, 17989, 76, 0, 31799, 0, 0, 5170, 75, 0, 12844, 1, 0, 22336, 6, 0, 16384, 0, 0, 18946, 62, 0, 5651, 6, 0,
      6193, 7, 0, 15587, 7, 0, 18312, 91, 0, 31798, 80, 0, 2961, 0, 0, 11605, 26, 0, 24657, 31, 0, 16384, 0, 0, 7809, 62, 0, 3864, 33, 0, 14130, 40, 0,
      16018, 32, 0, 15599, 10, 0, 28161, 32, 0, 1300, 36, 0, 11703, 57, 0, 24729, 33, 0, 16384, 0, 0, 2800, 62, 0, 159, 32, 0, 1725, 50, 0, 11138, 50, 0,
      16384, 0, 0, 32319, 0, 0, 456, 63, 0, 6416, 50, 0, 16384, 0, 0, 16384, 0, 0, 32764, 0, 0, 10751, 16, 0, 17579, 16, 0, 24060, 90, 0, 28085, 5, 0,
      30928, 93, 0, 5437, 37, 0, 17819, 26, 0, 28074, 8, 0, 30432, 80, 0, 32452, 62, 0, 14328, 93, 0, 18927, 93, 0, 22405, 93, 0, 25460, 93, 0, 30634,
      75, 0, 5152, 31, 0, 15362, 31, 0, 24814, 6, 0, 31865, 0, 0, 31891, 62, 0, 17014, 93, 0, 19836, 93, 0, 20450, 6, 0, 25131, 1, 0, 31538, 3, 0, 5465,
      25, 0, 17440, 31, 0, 28788, 1, 0, 29135, 37, 0, 31092, 62, 0, 11952, 28, 0, 1928, 0, 0, 19906, 12, 0, 32150, 50, 0, 31347, 52, 0, 9362, 10, 0,
      29127, 50, 0, 32373, 50, 0, 27387, 60, 0, 26822, 63, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 30296, 5, 0, 2871, 75, 0, 5650, 76, 0, 13405, 26, 0, 19531, 1, 0, 30186, 5, 0, 8778, 31, 0, 17506, 0, 0, 26467, 0, 0,
      16384, 0, 0, 31530, 30, 0, 2361, 78, 0, 4301, 75, 0, 14660, 31, 0, 19138, 6, 0, 31475, 5, 0, 5031, 0, 0, 16054, 31, 0, 27047, 5, 0, 16384, 0, 0,
      31362, 25, 0, 2991, 75, 0, 6803, 1, 0, 19942, 32, 0, 22017, 6, 0, 32325, 5, 0, 5502, 0, 0, 17059, 31, 0, 27657, 31, 0, 16384, 0, 0, 27230, 62, 0,
      604, 80, 0, 4108, 0, 0, 15740, 62, 0, 18869, 27, 0, 32126, 32, 0, 4208, 31, 0, 18962, 32, 0, 28315, 31, 0, 16384, 0, 0, 23062, 62, 0, 740, 33, 0,
      9511, 42, 0, 22294, 62, 0, 21507, 93, 0, 31946, 57, 0, 2406, 62, 0, 18145, 31, 0, 24883, 33, 0, 16384, 0, 0, 32764, 0, 0, 10589, 91, 0, 17200, 7,
      0, 20721, 1, 0, 23311, 6, 0, 28906, 5, 0, 4037, 26, 0, 14946, 26, 0, 24129, 0, 0, 32128, 78, 0, 32577, 31, 0, 13622, 93, 0, 16203, 90, 0, 19412,
      90, 0, 23766, 75, 0, 29589, 3, 0, 2774, 26, 0, 14855, 26, 0, 24976, 0, 0, 31738, 75, 0, 32415, 62, 0, 15422, 93, 0, 18741, 91, 0, 20940, 75, 0,
      25667, 76, 0, 31116, 0, 0, 3281, 31, 0, 17757, 31, 0, 27707, 1, 0, 29599, 7, 0, 32182, 62, 0, 13890, 90, 0, 17539, 18, 0, 21145, 15, 0, 26833, 93,
      0, 31582, 1, 0, 4193, 27, 0, 21696, 32, 0, 29128, 6, 0, 26841, 62, 0, 31681, 62, 0, 9846, 32, 0, 21469, 32, 0, 24254, 7, 0, 29068, 92, 0, 31736,
      32, 0, 8875, 62, 0, 25927, 60, 0, 29086, 60, 0, 16384, 0, 0, 28021, 3, 0, 4675, 75, 0, 6407, 75, 0, 12870, 0, 0, 18069, 1, 0, 26728, 30, 0, 4204,
      6, 0, 11853, 75, 0, 19479, 0, 0, 16384, 0, 0, 30300, 0, 0, 4727, 3, 0, 5333, 75, 0, 13460, 6, 0, 17424, 6, 0, 28814, 30, 0, 4777, 0, 0, 12522, 0,
      0, 20439, 0, 0, 16384, 0, 0, 31298, 25, 0, 6336, 0, 0, 7488, 76, 0, 19193, 31, 0, 21405, 31, 0, 31491, 5, 0, 5723, 0, 0, 15055, 1, 0, 23518, 1, 0,
      16384, 0, 0, 31807, 56, 0, 1393, 75, 0, 3549, 2, 0, 18574, 32, 0, 19795, 32, 0, 31792, 36, 0, 5941, 31, 0, 16460, 32, 0, 25194, 31, 0, 16384, 0, 0,
      32278, 61, 0, 2582, 31, 0, 13992, 31, 0, 25993, 32, 0, 26283, 77, 0, 32056, 0, 0, 6989, 32, 0, 17824, 32, 0, 24231, 32, 0, 16384, 0, 0, 32764, 0,
      0, 9384, 91, 0, 12245, 7, 0, 14958, 75, 0, 18080, 30, 0, 23099, 30, 0, 2191, 90, 0, 9674, 1, 0, 17537, 1, 0, 32587, 90, 0, 32729, 18, 0, 12523, 93,
      0, 13844, 93, 0, 16079, 93, 0, 21004, 90, 0, 25973, 0, 0, 1860, 15, 0, 9626, 1, 0, 18115, 1, 0, 31918, 25, 0, 32727, 43, 0, 14244, 93, 0, 15808,
      91, 0, 18087, 75, 0, 23066, 90, 0, 27617, 0, 0, 1932, 0, 0, 12274, 1, 0, 23957, 6, 0, 30007, 7, 0, 32605, 56, 0, 14434, 92, 0, 21625, 78, 0, 21326,
      2, 0, 25757, 5, 0, 30059, 8, 0, 2485, 26, 0, 15041, 6, 0, 26473, 5, 0, 25895, 63, 0, 32562, 56, 0, 15140, 7, 0, 23809, 7, 0, 26086, 31, 0, 29383,
      2, 0, 31155, 16, 0, 4393, 51, 0, 17678, 33, 0, 25607, 56, 0, 16384, 0, 0, 21443, 16, 0, 4688, 0, 0, 4478, 90, 0, 7588, 0, 0, 9776, 1, 0, 14682, 1,
      0, 421, 90, 0, 2639, 76, 0, 5035, 40, 0, 16384, 0, 0, 27522, 0, 0, 5380, 78, 0, 5185, 90, 0, 10193, 0, 0, 13111, 1, 0, 22246, 31, 0, 1317, 0, 0,
      5966, 90, 0, 10326, 75, 0, 16384, 0, 0, 30197, 6, 0, 8536, 0, 0, 7061, 75, 0, 15977, 6, 0, 17416, 6, 0, 28033, 6, 0, 2336, 0, 0, 8267, 76, 0,
      13804, 76, 0, 16384, 0, 0, 32558, 56, 0, 3796, 0, 0, 4485, 76, 0, 16972, 32, 0, 17777, 37, 0, 29879, 35, 0, 3523, 1, 0, 10339, 2, 0, 17710, 7, 0,
      16384, 0, 0, 32683, 93, 0, 6378, 32, 0, 13628, 2, 0, 24546, 76, 0, 26525, 90, 0, 31671, 75, 0, 5036, 31, 0, 11209, 32, 0, 17036, 7, 0, 16384, 0, 0,
      32754, 50, 0, 12951, 93, 0, 15900, 93, 0, 14312, 16, 0, 17581, 15, 0, 19079, 18, 0, 507, 93, 0, 3382, 28, 0, 7041, 18, 0, 32482, 81, 0, 32755, 68,
      0, 11625, 93, 0, 10365, 93, 0, 11240, 93, 0, 13860, 75, 0, 18669, 0, 0, 620, 93, 0, 4574, 76, 0, 11493, 83, 0, 31754, 75, 0, 32749, 93, 0, 13494,
      93, 0, 13995, 90, 0, 14723, 90, 0, 19850, 0, 0, 24076, 1, 0, 816, 75, 0, 8011, 6, 0, 18757, 11, 0, 32020, 3, 0, 32697, 37, 0, 12925, 90, 0, 14605,
      80, 0, 15058, 77, 0, 23741, 18, 0, 25610, 6, 0, 1293, 5, 0, 11938, 1, 0, 22991, 32, 0, 26438, 65, 0, 32644, 37, 0, 16042, 82, 0, 24056, 7, 0,
      24203, 7, 0, 27963, 5, 0, 29458, 5, 0, 2804, 57, 0, 19130, 43, 0, 26311, 60, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _EobPt16 => [
      1946, 3059, 6834, 15123, 6, 0, 558, 835, 2739, 6534, 25, 0, 8000, 10366, 14466, 19569, 31, 0, 1839, 2995, 6796, 15126, 30, 0, 1354, 1787, 4813,
      9327, 30, 0, 8298, 11869, 17297, 24569, 30, 0, 3946, 6406, 13325, 26004, 30, 0, 2616, 3402, 7857, 13406, 30, 0, 13678, 17362, 23556, 28557, 30, 0,
      5029, 12046, 26017, 32453, 31, 0, 3860, 5738, 8894, 18233, 31, 0, 29060, 30345, 32212, 32705, 27, 0,
  ];

  private static ReadOnlySpan<ushort> _EobPt32 => [
      1203, 1920, 4502, 10281, 17078, 6, 0, 1078, 1340, 2464, 5152, 11416, 5, 0, 11670, 14271, 19287, 23919, 27084, 31, 0, 1143, 1778, 3854, 8166, 13337,
      31, 0, 1109, 1433, 2804, 5652, 11224, 31, 0, 8685, 11412, 16486, 22345, 27930, 31, 0, 3277, 4780, 9255, 16544, 21853, 31, 0, 1655, 2364, 4679,
      10029, 18955, 26, 0, 15549, 19007, 24651, 29173, 31742, 6, 0, 7189, 11732, 21773, 29775, 32060, 31, 0, 3833, 7634, 15540, 24684, 30675, 31, 0,
      26250, 28453, 31497, 32596, 32732, 32, 0,
  ];

  private static ReadOnlySpan<ushort> _EobPt64 => [
      1848, 2357, 4392, 7629, 13328, 21530, 32, 0, 1476, 1703, 2435, 4245, 7520, 14818, 6, 0, 13125, 16136, 21482, 26341, 29681, 31034, 31, 0, 939, 1381,
      3142, 6536, 13617, 21799, 31, 0, 1338, 1662, 2777, 5268, 9184, 15736, 31, 0, 9398, 11810, 17045, 22537, 27448, 30795, 31, 0, 2024, 3239, 6969,
      13073, 21617, 27643, 31, 0, 1514, 1937, 3810, 7727, 13471, 23183, 31, 0, 14959, 18244, 24321, 29177, 31773, 32497, 1, 0, 3765, 6333, 13340, 20831,
      28830, 32289, 31, 0, 5045, 7407, 13926, 20909, 27015, 31664, 31, 0, 24202, 26714, 30623, 32371, 32728, 32732, 6, 0,
  ];

  private static ReadOnlySpan<ushort> _EobPt128 => [
      336, 988, 2984, 5382, 9800, 16995, 24488, 32, 0, 1506, 2078, 2996, 4361, 7027, 12117, 21037, 6, 0, 10069, 12663, 18436, 24325, 28451, 30559, 31560,
      31, 0, 654, 1068, 2257, 5580, 12362, 21455, 26067, 32, 0, 1852, 2243, 3554, 5549, 9085, 14604, 21559, 32, 0, 9713, 12146, 17484, 22818, 27372,
      30388, 31811, 31, 0, 1672, 2600, 5666, 11986, 21596, 28733, 30851, 31, 0, 2101, 2605, 4469, 8056, 13125, 19491, 26379, 31, 0, 15041, 18279, 24430,
      28935, 31545, 32439, 32672, 6, 0, 4122, 6840, 13278, 20906, 28131, 31450, 32305, 31, 0, 4575, 6063, 10938, 17191, 23126, 27885, 31584, 31, 0,
      23490, 25861, 30005, 32096, 32701, 32720, 32724, 1, 0,
  ];

  private static ReadOnlySpan<ushort> _EobPt256 => [
      321, 2376, 5427, 7836, 12726, 18552, 21084, 32, 0, 1954, 2587, 3867, 5133, 7560, 10574, 14742, 37, 0, 7984, 10878, 15991, 20185, 25357, 29358,
      31262, 32, 0, 790, 1184, 2218, 5022, 11432, 20289, 23689, 57, 0, 2998, 3363, 4528, 6371, 9250, 13525, 18730, 32, 0, 9611, 12008, 17284, 22532,
      26744, 29711, 31730, 31, 0, 1556, 2520, 5142, 10585, 19507, 28407, 30571, 32, 0, 3608, 4081, 5802, 8998, 13007, 18326, 23738, 32, 0, 14007, 17061,
      22822, 27233, 30196, 31899, 32583, 6, 0, 3574, 5683, 11604, 19611, 27344, 30852, 31552, 31, 0, 7197, 7949, 12414, 18002, 23115, 27424, 30391, 32,
      0, 23383, 25747, 29846, 31947, 32613, 32720, 32724, 6, 0,
  ];

  private static ReadOnlySpan<ushort> _EobPt512 => [
      139, 5954, 13032, 16244, 20068, 24954, 25897, 32, 0, 3412, 3896, 5734, 7524, 10117, 13773, 16441, 62, 0, 12810, 16127, 22415, 25016, 27768, 29850,
      31372, 32, 0, 1311, 2019, 3578, 6876, 13781, 23541, 24922, 62, 0, 5415, 5926, 7647, 10113, 13081, 17084, 20509, 57, 0, 9906, 12482, 17574, 22657,
      27655, 30234, 31821, 32, 0, 1654, 2720, 5317, 10565, 19306, 29790, 30875, 32, 0, 7237, 7980, 10164, 13730, 18015, 23652, 27137, 32, 0, 14503,
      17149, 22592, 27035, 30013, 31699, 32526, 7, 0, 3753, 5634, 10147, 17539, 26473, 32201, 32398, 6, 0, 11196, 12269, 16359, 22348, 27230, 30729,
      31805, 32, 0, 22240, 24551, 29042, 31545, 32498, 32720, 32724, 7, 0,
  ];

  private static ReadOnlySpan<ushort> _EobPt1024 => [
      576, 1953, 8086, 14995, 20006, 24682, 25870, 62, 0, 2747, 3019, 3935, 4876, 6051, 8588, 10135, 57, 0, 11873, 15379, 25835, 27918, 29093, 30164,
      30782, 32, 0, 634, 1777, 3873, 6293, 12653, 23825, 24712, 57, 0, 4894, 5819, 8219, 11022, 14406, 18919, 21479, 57, 0, 9216, 12549, 17630, 21723,
      25862, 28760, 30440, 37, 0, 2101, 3304, 6486, 12539, 21781, 30341, 30738, 32, 0, 11349, 12231, 14967, 18532, 22406, 26663, 28302, 57, 0, 15081,
      17873, 23055, 27251, 30053, 31491, 32305, 32, 0, 5838, 8921, 14454, 21162, 27888, 32275, 32424, 31, 0, 15377, 16920, 20643, 25175, 28586, 31294,
      32008, 32, 0, 23067, 25626, 29608, 31655, 32465, 32687, 32716, 7, 0,
  ];

  private static ReadOnlySpan<ushort> _EobExtra => [
      16391, 0, 0, 18326, 0, 0, 19673, 78, 0, 20364, 3, 0,
  ];

  private static ReadOnlySpan<ushort> _DcSign => [
      15831, 93, 0, 13632, 75, 0, 19041, 75, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16540, 93, 0, 14804, 93, 0, 18312, 93, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 17575, 75, 0, 14224, 78, 0, 19801, 93, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 20108, 1, 0, 14675, 0, 0, 20547, 93, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 16384, 0, 0, 16384, 0, 0, 16384, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _VTxbSkip => [
      1439, 78, 0, 6191, 0, 0, 14610, 1, 0, 180, 50, 0, 16384, 0, 0, 16384, 0, 0, 7648, 90, 0, 16148, 90, 0, 24565, 90, 0, 16384, 0, 0, 16384, 0, 0,
      16384, 0, 0, 1341, 93, 0, 7768, 75, 0, 16044, 1, 0, 104, 60, 0, 16384, 0, 0, 16384, 0, 0, 8426, 0, 0, 16919, 0, 0, 25248, 0, 0, 8448, 50, 0, 27163,
      50, 0, 27594, 50, 0, 777, 93, 0, 6871, 75, 0, 15620, 0, 0, 1146, 35, 0, 14000, 25, 0, 24576, 50, 0, 4536, 90, 0, 13035, 75, 0, 21755, 75, 0, 5906,
      35, 0, 18536, 25, 0, 26466, 50, 0, 606, 90, 0, 6309, 0, 0, 13697, 1, 0, 801, 10, 0, 10893, 25, 0, 19895, 50, 0, 6221, 76, 0, 13720, 75, 0, 20139,
      75, 0, 7333, 60, 0, 20045, 25, 0, 24485, 50, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBaseEob => [
      10923, 21845, 0, 0, 10923, 21845, 0, 0, 10923, 21845, 0, 0, 25475, 29789, 75, 0, 10923, 21845, 0, 0, 32132, 32609, 50, 0, 32294, 32701, 75, 0,
      31618, 32500, 93, 0, 10923, 21845, 0, 0, 32658, 32751, 78, 0, 32701, 32753, 93, 0, 32675, 32745, 93, 0, 10923, 21845, 0, 0, 32658, 32719, 65, 0,
      32658, 32744, 67, 0, 32647, 32756, 33, 0, 10923, 21845, 0, 0, 32538, 32711, 0, 0, 32138, 32453, 0, 0, 32356, 32562, 50, 0, 10923, 21845, 0, 0,
      10923, 21845, 0, 0, 10923, 21845, 0, 0, 26028, 30728, 3, 0, 10923, 21845, 0, 0, 31077, 32105, 85, 0, 31889, 32651, 93, 0, 31276, 32538, 93, 0,
      10923, 21845, 0, 0, 32624, 32752, 93, 0, 32688, 32756, 93, 0, 32695, 32756, 93, 0, 10923, 21845, 0, 0, 32677, 32743, 68, 0, 32051, 32739, 7, 0,
      32291, 32748, 32, 0, 10923, 21845, 0, 0, 32710, 32756, 78, 0, 32700, 32756, 13, 0, 24989, 32282, 62, 0, 10923, 21845, 0, 0, 10923, 21845, 0, 0,
      10923, 21845, 0, 0, 28958, 32194, 93, 0, 10923, 21845, 0, 0, 32132, 32735, 25, 0, 32555, 32745, 93, 0, 32458, 32729, 93, 0, 10923, 21845, 0, 0,
      32617, 32754, 93, 0, 32699, 32756, 93, 0, 32695, 32756, 93, 0, 10923, 21845, 0, 0, 32684, 32756, 93, 0, 32552, 32756, 10, 0, 32589, 32756, 75, 0,
      10923, 21845, 0, 0, 32687, 32756, 93, 0, 32716, 32756, 91, 0, 31504, 32715, 56, 0, 10923, 21845, 0, 0, 10923, 21845, 0, 0, 10923, 21845, 0, 0,
      31358, 32747, 18, 0, 10923, 21845, 0, 0, 32389, 32626, 75, 0, 32642, 32756, 93, 0, 32629, 32756, 18, 0, 10923, 21845, 0, 0, 32686, 32756, 93, 0,
      32726, 32756, 93, 0, 32724, 32756, 15, 0, 10923, 21845, 0, 0, 32700, 32756, 93, 0, 32577, 32756, 40, 0, 32626, 32753, 88, 0, 10923, 21845, 0, 0,
      32708, 32756, 93, 0, 32603, 32749, 91, 0, 32644, 32756, 42, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBaseLfEob => [
      27486, 31140, 31779, 32064, 7, 0, 28263, 31142, 31813, 32057, 6, 0, 27578, 30405, 31202, 31448, 6, 0, 29800, 32145, 32589, 32665, 93, 0, 27197,
      31209, 31698, 31944, 32, 0, 30415, 31987, 32302, 32387, 0, 0, 30766, 32160, 32461, 32564, 75, 0, 31446, 32510, 32712, 32740, 90, 0, 9881, 28329,
      30354, 31217, 62, 0, 30815, 32135, 32360, 32446, 5, 0, 31896, 32058, 32423, 32525, 37, 0, 27097, 28987, 31508, 32138, 50, 0, 76, 3661, 13759,
      21509, 62, 0, 31910, 32583, 32688, 32740, 93, 0, 6554, 13107, 19661, 26214, 0, 0, 6554, 13107, 19661, 26214, 0, 0, 298, 596, 894, 1192, 50, 0,
      29008, 30611, 32490, 32683, 3, 0, 6554, 13107, 19661, 26214, 0, 0, 6554, 13107, 19661, 26214, 0, 0, 28595, 31926, 32420, 32582, 91, 0, 28506,
      31820, 32509, 32686, 0, 0, 28680, 31966, 32503, 32626, 0, 0, 27591, 32110, 32578, 32712, 75, 0, 28550, 32010, 32465, 32593, 1, 0, 31254, 32502,
      32660, 32713, 75, 0, 31600, 32549, 32688, 32735, 75, 0, 31747, 32600, 32712, 32740, 78, 0, 27239, 31085, 31883, 32247, 7, 0, 31836, 32524, 32640,
      32686, 0, 0, 32293, 32547, 32627, 32711, 43, 0, 24966, 28087, 29127, 31988, 50, 0, 22871, 30729, 31682, 32000, 37, 0, 32054, 32674, 32735, 32740,
      90, 0, 6554, 13107, 19661, 26214, 0, 0, 6554, 13107, 19661, 26214, 0, 0, 7975, 22586, 27023, 29960, 62, 0, 31368, 32346, 32628, 32738, 6, 0, 6554,
      13107, 19661, 26214, 0, 0, 6554, 13107, 19661, 26214, 0, 0, 29573, 32066, 32477, 32625, 76, 0, 28827, 32168, 32643, 32735, 90, 0, 29362, 32299,
      32653, 32722, 75, 0, 29765, 32457, 32711, 32740, 90, 0, 29324, 32291, 32617, 32714, 0, 0, 31938, 32652, 32728, 32740, 75, 0, 31949, 32673, 32738,
      32742, 75, 0, 31802, 32666, 32744, 32748, 78, 0, 28567, 31870, 32438, 32629, 6, 0, 32100, 32663, 32732, 32740, 75, 0, 32648, 32724, 32744, 32748,
      83, 0, 25565, 32000, 32473, 32709, 60, 0, 26412, 30605, 31764, 32230, 37, 0, 32167, 32698, 32744, 32748, 90, 0, 6554, 13107, 19661, 26214, 0, 0,
      6554, 13107, 19661, 26214, 0, 0, 24457, 29221, 30907, 31726, 62, 0, 32052, 32690, 32737, 32741, 90, 0, 6554, 13107, 19661, 26214, 0, 0, 6554,
      13107, 19661, 26214, 0, 0, 30609, 32413, 32637, 32716, 5, 0, 30333, 32610, 32744, 32748, 1, 0, 31067, 32497, 32676, 32711, 1, 0, 32062, 32748,
      32752, 32756, 36, 0, 31289, 32570, 32714, 32740, 1, 0, 32248, 32709, 32744, 32748, 75, 0, 32234, 32719, 32744, 32748, 75, 0, 32449, 32740, 32744,
      32748, 3, 0, 31348, 32506, 32654, 32724, 6, 0, 32301, 32703, 32744, 32748, 90, 0, 32692, 32739, 32744, 32748, 7, 0, 20480, 26624, 28672, 30720, 50,
      0, 30132, 32214, 32554, 32667, 7, 0, 32297, 32711, 32744, 32748, 90, 0, 6554, 13107, 19661, 26214, 0, 0, 6554, 13107, 19661, 26214, 0, 0, 28223,
      31648, 32311, 32527, 37, 0, 32184, 32695, 32744, 32748, 90, 0, 6554, 13107, 19661, 26214, 0, 0, 6554, 13107, 19661, 26214, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBase => [
      12360, 26392, 29943, 26, 0, 8590, 25353, 30895, 6, 0, 7246, 19496, 26530, 75, 0, 3468, 16232, 25621, 90, 0, 4008, 12605, 18928, 93, 0, 1999, 9165,
      16685, 93, 0, 3148, 9393, 14900, 93, 0, 1110, 7696, 14122, 78, 0, 2543, 7526, 12021, 93, 0, 2561, 5445, 10546, 93, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 28014, 31534, 32060, 5, 0, 8192, 16384, 24576, 0, 0, 13135, 23487, 28599, 0, 0,
      8192, 16384, 24576, 0, 0, 7049, 15368, 20768, 93, 0, 8192, 16384, 24576, 0, 0, 3109, 8054, 12383, 75, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 25298, 32426, 32713, 93, 0, 14651, 31551, 32591, 93, 0, 18466, 30483, 32267, 75, 0, 306, 26643, 31787, 90,
      0, 12399, 26150, 30691, 90, 0, 1131, 21210, 29129, 75, 0, 7487, 20115, 26881, 93, 0, 656, 14639, 24430, 75, 0, 3588, 11042, 17169, 78, 0, 756,
      7796, 14913, 78, 0, 26570, 32443, 32691, 78, 0, 17559, 31708, 32628, 78, 0, 18312, 30354, 32288, 90, 0, 581, 26605, 31701, 90, 0, 11812, 25791,
      30572, 75, 0, 1073, 20736, 28973, 75, 0, 7165, 19304, 26609, 93, 0, 971, 14401, 24415, 93, 0, 3978, 12366, 19160, 93, 0, 935, 8823, 16611, 78, 0,
      25670, 32230, 32678, 75, 0, 19556, 31721, 32677, 0, 0, 17121, 29735, 32054, 75, 0, 1460, 26595, 31623, 90, 0, 11589, 25561, 30426, 90, 0, 1652,
      20606, 28939, 78, 0, 7343, 20631, 27574, 90, 0, 922, 15328, 25115, 75, 0, 4778, 14146, 21151, 90, 0, 902, 9679, 18420, 78, 0, 30964, 32538, 32693,
      5, 0, 8192, 16384, 24576, 0, 0, 18212, 29081, 31586, 93, 0, 8192, 16384, 24576, 0, 0, 10647, 22153, 27538, 0, 0, 8192, 16384, 24576, 0, 0, 6396,
      16045, 22849, 0, 0, 8192, 16384, 24576, 0, 0, 3574, 10559, 16078, 0, 0, 8192, 16384, 24576, 0, 0, 28697, 32692, 32748, 90, 0, 13717, 32316, 32740,
      90, 0, 24783, 32374, 32712, 90, 0, 1229, 30871, 32600, 75, 0, 19000, 30799, 32442, 75, 0, 2583, 27380, 31887, 15, 0, 10656, 24633, 30053, 75, 0,
      882, 19759, 28348, 75, 0, 4024, 11749, 17822, 75, 0, 311, 8254, 15425, 75, 0, 29761, 32708, 32748, 75, 0, 18251, 32567, 32748, 0, 0, 24756, 32428,
      32722, 75, 0, 1802, 30951, 32542, 93, 0, 18650, 30593, 32394, 75, 0, 2883, 27721, 31874, 78, 0, 10280, 24576, 29914, 75, 0, 288, 19075, 28254, 1,
      0, 3976, 12847, 19261, 75, 0, 754, 8850, 16554, 3, 0, 30346, 32725, 32748, 75, 0, 24555, 32672, 32748, 5, 0, 24866, 32414, 32726, 75, 0, 857,
      31274, 32665, 90, 0, 18664, 30690, 32404, 93, 0, 2459, 27485, 31962, 93, 0, 10302, 24628, 30393, 93, 0, 923, 19581, 28849, 78, 0, 5108, 14969,
      22262, 78, 0, 637, 11172, 20006, 78, 0, 32114, 32706, 32748, 0, 0, 8192, 16384, 24576, 0, 0, 22647, 31591, 32522, 0, 0, 8192, 16384, 24576, 0, 0,
      14439, 26903, 30661, 6, 0, 8192, 16384, 24576, 0, 0, 7410, 19635, 26647, 1, 0, 8192, 16384, 24576, 0, 0, 3267, 10417, 16526, 92, 0, 8192, 16384,
      24576, 0, 0, 29459, 32676, 32741, 26, 0, 12621, 32434, 32748, 83, 0, 23667, 32112, 32701, 75, 0, 5563, 30354, 32581, 75, 0, 19383, 30660, 32564,
      75, 0, 3845, 27375, 31697, 90, 0, 10075, 24894, 29897, 90, 0, 2073, 19727, 27880, 78, 0, 3368, 9398, 13892, 81, 0, 571, 6307, 12048, 81, 0, 30541,
      32712, 32748, 18, 0, 17105, 32518, 32748, 90, 0, 26380, 32437, 32736, 78, 0, 1892, 31537, 32682, 91, 0, 20557, 31281, 32473, 90, 0, 3148, 28251,
      32121, 0, 0, 10605, 25976, 30389, 76, 0, 3627, 20150, 28517, 76, 0, 3792, 11134, 15907, 81, 0, 517, 7539, 13580, 81, 0, 30408, 32748, 32752, 75, 0,
      32291, 32705, 32748, 75, 0, 25730, 32585, 32739, 90, 0, 5942, 31616, 32616, 93, 0, 20185, 31076, 32464, 78, 0, 1004, 28344, 32094, 78, 0, 11707,
      26199, 30689, 93, 0, 1262, 21328, 29569, 93, 0, 5035, 14930, 21229, 90, 0, 746, 10699, 18756, 90, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576,
      0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192,
      16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 28383, 32609, 32688, 10, 0, 15428, 32067, 32704, 35, 0, 15754, 30788,
      32588, 90, 0, 4880, 29631, 31606, 0, 0, 10550, 24328, 32147, 75, 0, 8738, 22209, 29673, 75, 0, 9695, 22879, 26951, 25, 0, 1798, 15785, 27773, 75,
      0, 3427, 10282, 14127, 93, 0, 1687, 7815, 14031, 78, 0, 31560, 32315, 32617, 65, 0, 12105, 31933, 32351, 75, 0, 20436, 29949, 32063, 0, 0, 6712,
      28623, 32571, 25, 0, 9717, 28135, 31186, 15, 0, 8249, 24519, 30362, 40, 0, 7123, 25288, 28494, 10, 0, 11556, 14880, 27228, 10, 0, 4041, 10893,
      15462, 5, 0, 794, 10029, 17278, 18, 0, 28664, 32744, 32748, 0, 0, 31632, 32700, 32740, 15, 0, 26708, 32579, 32742, 78, 0, 6672, 31742, 32705, 93,
      0, 20833, 31645, 32639, 93, 0, 1146, 29311, 32329, 93, 0, 13676, 28227, 31721, 93, 0, 1479, 24229, 30975, 78, 0, 5792, 15556, 21640, 91, 0, 1677,
      10836, 19468, 91, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0,
      0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 12507, 26077,
      30060, 30, 0, 7550, 25098, 30550, 30, 0, 8009, 20715, 27321, 3, 0, 3223, 17464, 26650, 3, 0, 4305, 13150, 20144, 93, 0, 1952, 10128, 18324, 3, 0,
      3098, 9586, 15580, 93, 0, 1089, 7195, 13810, 93, 0, 1728, 6104, 10373, 93, 0, 1235, 4736, 9683, 93, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 27562, 31970, 32298, 75, 0, 8192, 16384, 24576, 0, 0, 11965, 23262, 28482, 75, 0, 8192, 16384,
      24576, 0, 0, 6254, 14791, 20469, 78, 0, 8192, 16384, 24576, 0, 0, 1646, 6619, 10696, 93, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 25334, 31967, 32621, 90, 0, 15582, 31040, 32462, 78, 0, 18907, 30472, 32314, 90, 0, 953, 26945, 31805, 75, 0, 13516,
      26908, 30904, 75, 0, 1549, 21936, 29542, 0, 0, 8297, 20991, 27437, 78, 0, 557, 15598, 25261, 0, 0, 3980, 11626, 17598, 3, 0, 918, 8073, 15400, 3,
      0, 26391, 32035, 32595, 75, 0, 17672, 31342, 32493, 0, 0, 19580, 30651, 32319, 75, 0, 589, 27593, 31900, 75, 0, 13734, 27193, 31043, 0, 0, 1624,
      22701, 29917, 0, 0, 8311, 21239, 27850, 3, 0, 510, 15971, 25802, 0, 0, 4217, 12744, 19511, 3, 0, 717, 9081, 16951, 3, 0, 25094, 32069, 32616, 5, 0,
      17839, 31778, 32640, 5, 0, 19672, 30814, 32312, 75, 0, 2025, 28482, 32043, 75, 0, 14800, 28188, 31442, 0, 0, 1221, 24055, 30573, 0, 0, 8995, 22820,
      28992, 3, 0, 1167, 17916, 27275, 3, 0, 4844, 14798, 22123, 78, 0, 839, 10591, 19419, 3, 0, 30845, 32589, 32713, 0, 0, 8192, 16384, 24576, 0, 0,
      19409, 29802, 31864, 75, 0, 8192, 16384, 24576, 0, 0, 11114, 22871, 27848, 0, 0, 8192, 16384, 24576, 0, 0, 6092, 16202, 22429, 5, 0, 8192, 16384,
      24576, 0, 0, 3247, 9679, 15027, 90, 0, 8192, 16384, 24576, 0, 0, 27264, 32622, 32748, 75, 0, 13182, 32042, 32728, 75, 0, 22849, 32019, 32682, 75,
      0, 491, 29944, 32540, 75, 0, 17618, 30067, 32261, 75, 0, 1861, 25960, 31490, 75, 0, 10036, 24382, 29998, 75, 0, 1347, 18931, 28166, 78, 0, 5051,
      14703, 21347, 75, 0, 259, 10600, 19087, 0, 0, 29595, 32710, 32748, 75, 0, 19929, 32553, 32748, 0, 0, 24721, 32388, 32722, 75, 0, 1482, 30913,
      32625, 75, 0, 18729, 30720, 32485, 0, 0, 1645, 27442, 31977, 0, 0, 10807, 25638, 30749, 75, 0, 1150, 20387, 29227, 3, 0, 5546, 16487, 23567, 0, 0,
      403, 12249, 21372, 0, 0, 30695, 32738, 32748, 80, 0, 25061, 32689, 32748, 0, 0, 26547, 32580, 32747, 75, 0, 1334, 31785, 32708, 75, 0, 20996,
      31697, 32662, 0, 0, 3682, 29397, 32392, 78, 0, 13209, 28091, 31805, 3, 0, 840, 23372, 30922, 3, 0, 7389, 20059, 27005, 0, 0, 332, 15296, 25093, 0,
      0, 32282, 32726, 32748, 15, 0, 8192, 16384, 24576, 0, 0, 23211, 31638, 32504, 90, 0, 8192, 16384, 24576, 0, 0, 13980, 26668, 30388, 1, 0, 8192,
      16384, 24576, 0, 0, 7795, 19288, 25941, 6, 0, 8192, 16384, 24576, 0, 0, 3877, 11700, 17890, 1, 0, 8192, 16384, 24576, 0, 0, 28880, 32680, 32748, 0,
      0, 12427, 32347, 32748, 90, 0, 24025, 32081, 32704, 75, 0, 2065, 30727, 32657, 76, 0, 19872, 30769, 32395, 0, 0, 1210, 27547, 31961, 76, 0, 10410,
      24769, 29817, 1, 0, 2247, 19228, 27805, 1, 0, 3997, 11545, 16952, 75, 0, 146, 7698, 14688, 1, 0, 30905, 32733, 32748, 75, 0, 18768, 32634, 32748,
      76, 0, 26894, 32528, 32731, 76, 0, 1978, 31675, 32684, 76, 0, 20750, 31222, 32412, 1, 0, 3259, 28753, 32073, 1, 0, 10948, 25238, 30225, 0, 0, 733,
      20129, 28689, 1, 0, 3995, 12602, 18654, 0, 0, 997, 9216, 16560, 75, 0, 31712, 32750, 32754, 75, 0, 31152, 32718, 32748, 75, 0, 28091, 32642, 32748,
      75, 0, 5217, 32006, 32702, 78, 0, 22886, 31816, 32647, 0, 0, 2358, 29840, 32394, 75, 0, 13616, 27730, 31451, 0, 0, 1022, 23059, 30343, 0, 0, 6026,
      17154, 23829, 75, 0, 837, 12628, 21443, 90, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0,
      0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 27869, 32588, 32732, 1, 0, 11934, 31678, 32720, 78, 0, 20773, 31428, 32627, 75, 0, 813, 29336, 32408, 0, 0, 16679, 28979, 31835, 6, 0,
      2825, 24549, 30651, 1, 0, 8393, 21384, 27275, 1, 0, 95, 15687, 24751, 6, 0, 3024, 8983, 13215, 75, 0, 476, 5931, 11675, 90, 0, 29793, 32715, 32748,
      31, 0, 15137, 32136, 32735, 0, 0, 23697, 31828, 32635, 1, 0, 1247, 29941, 32474, 31, 0, 15925, 28680, 31655, 6, 0, 2639, 25018, 30693, 6, 0, 8039,
      21380, 27690, 80, 0, 2054, 16597, 25993, 0, 0, 3566, 10567, 15908, 90, 0, 229, 7289, 14138, 1, 0, 31282, 32752, 32756, 75, 0, 32072, 32728, 32748,
      90, 0, 26939, 32527, 32733, 75, 0, 6585, 31625, 32669, 78, 0, 19878, 30839, 32397, 78, 0, 1559, 27814, 31953, 78, 0, 11443, 25746, 30681, 78, 0,
      474, 20515, 28997, 78, 0, 5430, 15504, 22268, 93, 0, 484, 11281, 19715, 93, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 16644, 29920, 32210, 0, 0, 8472, 27835, 32053, 8, 0, 12684, 27992, 31958, 15, 0, 1352, 23985,
      31355, 0, 0, 6935, 20786, 28614, 90, 0, 1491, 14175, 25464, 18, 0, 4284, 13084, 20147, 93, 0, 506, 8831, 17788, 90, 0, 2473, 16075, 19166, 90, 0,
      2070, 4484, 8278, 42, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 31137, 32587, 32685, 75, 0,
      8192, 16384, 24576, 0, 0, 13651, 25517, 30395, 0, 0, 8192, 16384, 24576, 0, 0, 7870, 18277, 25280, 78, 0, 8192, 16384, 24576, 0, 0, 3433, 9986,
      16852, 17, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 25281, 32546, 32739, 90, 0, 13926, 31641, 32699, 75, 0,
      19473, 31423, 32614, 90, 0, 98, 28106, 32308, 90, 0, 14245, 28210, 31761, 78, 0, 186, 23144, 30686, 75, 0, 8755, 22554, 29121, 78, 0, 312, 17032,
      27163, 78, 0, 5207, 15042, 22350, 78, 0, 383, 10485, 19689, 78, 0, 27697, 32637, 32746, 90, 0, 19828, 32280, 32729, 0, 0, 20895, 31709, 32601, 93,
      0, 706, 29097, 32430, 75, 0, 14671, 28816, 32008, 3, 0, 547, 23747, 31087, 75, 0, 8923, 23097, 29710, 93, 0, 217, 17350, 27724, 75, 0, 5346, 16046,
      24143, 78, 0, 362, 12099, 22064, 78, 0, 26664, 32524, 32729, 0, 0, 19929, 32241, 32732, 5, 0, 20429, 31546, 32587, 78, 0, 871, 29224, 32427, 75, 0,
      15091, 29302, 32181, 93, 0, 420, 24224, 31315, 75, 0, 9650, 24609, 30553, 93, 0, 716, 18899, 28798, 78, 0, 6228, 18247, 26011, 93, 0, 488, 12960,
      23566, 93, 0, 31458, 32658, 32742, 0, 0, 8192, 16384, 24576, 0, 0, 20693, 30846, 32296, 90, 0, 8192, 16384, 24576, 0, 0, 12771, 25313, 29851, 0, 0,
      8192, 16384, 24576, 0, 0, 7602, 19024, 25601, 0, 0, 8192, 16384, 24576, 0, 0, 4692, 14076, 20351, 15, 0, 8192, 16384, 24576, 0, 0, 26646, 32618,
      32748, 75, 0, 12985, 32023, 32728, 75, 0, 21678, 31945, 32675, 93, 0, 46, 29649, 32565, 0, 0, 16813, 29938, 32304, 75, 0, 734, 25488, 31518, 0, 0,
      10047, 24573, 30320, 78, 0, 680, 18741, 28408, 78, 0, 5428, 16010, 23347, 75, 0, 282, 11635, 21016, 78, 0, 29492, 32711, 32748, 90, 0, 22856,
      32581, 32748, 90, 0, 23814, 32473, 32732, 75, 0, 505, 30842, 32654, 75, 0, 17970, 30664, 32542, 0, 0, 591, 26988, 31983, 0, 0, 10731, 25646, 30915,
      75, 0, 716, 19981, 29261, 78, 0, 5897, 17573, 25080, 75, 0, 178, 12954, 22725, 90, 0, 30940, 32740, 32748, 0, 0, 27493, 32693, 32748, 5, 0, 25557,
      32571, 32738, 90, 0, 1156, 31536, 32692, 90, 0, 19676, 31438, 32631, 75, 0, 1853, 28395, 32266, 78, 0, 12168, 27322, 31648, 93, 0, 374, 21862,
      30426, 78, 0, 6908, 19494, 27071, 78, 0, 113, 14821, 25176, 90, 0, 32313, 32737, 32748, 25, 0, 8192, 16384, 24576, 0, 0, 23711, 32006, 32620, 75,
      0, 8192, 16384, 24576, 0, 0, 16041, 28992, 31635, 0, 0, 8192, 16384, 24576, 0, 0, 9990, 23637, 29213, 5, 0, 8192, 16384, 24576, 0, 0, 5762, 16053,
      22500, 5, 0, 8192, 16384, 24576, 0, 0, 27184, 32672, 32748, 1, 0, 10613, 32252, 32738, 75, 0, 22470, 32091, 32716, 75, 0, 949, 30238, 32643, 80, 0,
      17935, 30422, 32413, 0, 0, 674, 26736, 32008, 80, 0, 11011, 25612, 30643, 90, 0, 997, 19957, 28943, 90, 0, 4754, 13518, 19616, 75, 0, 30, 10027,
      18226, 76, 0, 29734, 32729, 32748, 0, 0, 17868, 32552, 32748, 0, 0, 25168, 32565, 32739, 76, 0, 525, 31274, 32689, 76, 0, 19155, 30941, 32493, 75,
      0, 1986, 27740, 32084, 75, 0, 10959, 25516, 30465, 75, 0, 233, 20155, 29122, 81, 0, 4681, 14503, 21334, 0, 0, 483, 10679, 18885, 75, 0, 31907,
      32752, 32756, 0, 0, 31874, 32719, 32748, 75, 0, 26499, 32598, 32736, 90, 0, 4327, 31612, 32678, 93, 0, 20964, 31523, 32599, 75, 0, 1451, 28828,
      32263, 90, 0, 12822, 27283, 31369, 78, 0, 336, 21868, 30060, 75, 0, 6252, 17633, 24699, 93, 0, 465, 12979, 22414, 93, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 27513, 32649, 32748, 6, 0, 12533, 32080, 32727, 0, 0,
      22267, 31858, 32685, 80, 0, 475, 29885, 32524, 15, 0, 17673, 30194, 32223, 1, 0, 1643, 25673, 31224, 1, 0, 10022, 24035, 29658, 75, 0, 276, 18877,
      27751, 6, 0, 4529, 13192, 18915, 76, 0, 285, 9212, 16975, 76, 0, 29967, 32707, 32748, 6, 0, 15326, 32376, 32746, 15, 0, 24351, 32244, 32717, 1, 0,
      1649, 31057, 32684, 0, 0, 17832, 30408, 32381, 6, 0, 1876, 26558, 31696, 31, 0, 10499, 24843, 30081, 75, 0, 1028, 19460, 28542, 1, 0, 5050, 14590,
      21227, 75, 0, 92, 10933, 19446, 6, 0, 31604, 32752, 32756, 75, 0, 32163, 32722, 32748, 90, 0, 26537, 32585, 32739, 75, 0, 5518, 31656, 32695, 90,
      0, 20484, 31396, 32601, 75, 0, 1028, 28479, 32227, 78, 0, 12807, 27291, 31420, 93, 0, 469, 22186, 30263, 75, 0, 6722, 18261, 25292, 90, 0, 57,
      13631, 22880, 75, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0,
      0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 18405, 30002,
      32555, 40, 0, 14824, 31208, 31988, 50, 0, 15397, 31584, 32373, 75, 0, 1347, 29476, 32319, 65, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0,
      0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 31972, 32470, 32748, 28, 0, 8192, 16384, 24576, 0, 0, 22231, 32012, 32721, 40, 0, 8192, 16384,
      24576, 0, 0, 4681, 16384, 30427, 50, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 26034, 32672, 32748, 93, 0, 12576, 32175, 32745, 90, 0, 22551, 32372, 32748, 93, 0, 20, 30978, 32718, 15, 0, 17805,
      31280, 32648, 93, 0, 1557, 28114, 32425, 3, 0, 13292, 28676, 32147, 93, 0, 555, 23489, 31233, 0, 0, 10339, 22768, 29435, 35, 0, 758, 15761, 26377,
      35, 0, 29142, 32726, 32748, 15, 0, 17698, 32623, 32748, 25, 0, 24984, 32622, 32748, 93, 0, 600, 31789, 32745, 15, 0, 18241, 32005, 32740, 78, 0,
      3053, 28834, 32573, 93, 0, 11582, 29556, 32181, 18, 0, 5757, 25240, 31661, 33, 0, 3072, 21504, 29184, 65, 0, 643, 12208, 26343, 35, 0, 29915,
      32732, 32748, 78, 0, 24589, 32741, 32748, 0, 0, 25072, 32653, 32747, 15, 0, 2766, 32408, 32743, 78, 0, 19064, 32047, 32688, 90, 0, 6208, 29694,
      32582, 75, 0, 16118, 29137, 32325, 90, 0, 3624, 26555, 32028, 6, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 32165, 32689, 32748, 75, 0,
      8192, 16384, 24576, 0, 0, 20616, 31528, 32613, 78, 0, 8192, 16384, 24576, 0, 0, 17095, 29686, 32489, 18, 0, 8192, 16384, 24576, 0, 0, 13280, 23529,
      32046, 75, 0, 8192, 16384, 24576, 0, 0, 1725, 3449, 31043, 0, 0, 8192, 16384, 24576, 0, 0, 27252, 32687, 32748, 0, 0, 12250, 32394, 32747, 0, 0,
      22953, 32345, 32732, 93, 0, 100, 31081, 32711, 75, 0, 18289, 31130, 32616, 90, 0, 1043, 27525, 32293, 15, 0, 12030, 27356, 31773, 75, 0, 1328,
      21750, 30500, 18, 0, 8454, 22057, 29080, 90, 0, 312, 16537, 27228, 76, 0, 29639, 32739, 32748, 0, 0, 24459, 32557, 32748, 78, 0, 24256, 32629,
      32748, 75, 0, 586, 31663, 32726, 5, 0, 18917, 31583, 32708, 0, 0, 1616, 28584, 32470, 75, 0, 13655, 29545, 32407, 75, 0, 1396, 23860, 31469, 90, 0,
      9270, 24668, 30796, 91, 0, 1688, 18438, 28979, 91, 0, 31096, 32751, 32755, 0, 0, 28942, 32716, 32748, 5, 0, 25750, 32644, 32748, 75, 0, 465, 32242,
      32741, 90, 0, 20669, 32346, 32741, 90, 0, 2885, 29990, 32664, 75, 0, 15748, 30594, 32632, 90, 0, 372, 26420, 32273, 90, 0, 10002, 25783, 31458, 81,
      0, 869, 20294, 30019, 92, 0, 32513, 32752, 32756, 0, 0, 8192, 16384, 24576, 0, 0, 24556, 32348, 32716, 90, 0, 8192, 16384, 24576, 0, 0, 19561,
      30597, 32461, 1, 0, 8192, 16384, 24576, 0, 0, 11689, 27786, 31427, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0,
      0, 26428, 32701, 32748, 5, 0, 8484, 32368, 32747, 0, 0, 22687, 32407, 32740, 75, 0, 390, 30961, 32716, 5, 0, 18394, 31398, 32670, 75, 0, 853,
      27383, 32300, 75, 0, 12738, 28040, 31842, 75, 0, 1044, 21941, 30518, 75, 0, 6990, 19000, 26174, 78, 0, 118, 14015, 24791, 75, 0, 28826, 32741,
      32748, 31, 0, 19295, 32513, 32748, 5, 0, 24880, 32674, 32744, 76, 0, 2546, 31692, 32741, 80, 0, 19559, 31494, 32644, 76, 0, 1553, 28807, 32451, 81,
      0, 12667, 27705, 31740, 5, 0, 706, 22624, 30721, 0, 0, 7658, 20890, 27914, 75, 0, 423, 16424, 25634, 91, 0, 31332, 32752, 32756, 0, 0, 32634,
      32730, 32748, 75, 0, 26024, 32656, 32746, 75, 0, 6440, 32017, 32721, 78, 0, 21950, 32128, 32733, 90, 0, 2501, 29939, 32539, 75, 0, 15537, 30098,
      32412, 75, 0, 951, 25283, 31648, 3, 0, 8361, 23816, 30093, 76, 0, 1474, 18475, 28692, 91, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 27339, 32708, 32748, 81, 0, 11572, 32394, 32748, 8, 0, 23878, 32548, 32744, 5, 0,
      461, 31124, 32705, 0, 0, 19326, 31492, 32668, 75, 0, 664, 28301, 32374, 75, 0, 13120, 27541, 31646, 76, 0, 550, 22504, 30562, 76, 0, 6365, 17893,
      24908, 15, 0, 608, 12570, 22302, 90, 0, 29384, 32732, 32748, 6, 0, 13817, 32574, 32748, 0, 0, 24520, 32525, 32747, 76, 0, 1775, 31839, 32739, 6, 0,
      19335, 31747, 32688, 6, 0, 3566, 28880, 32362, 6, 0, 12397, 27427, 31587, 1, 0, 509, 22594, 30553, 0, 0, 7148, 19219, 26315, 75, 0, 677, 13710,
      23764, 76, 0, 31236, 32752, 32756, 80, 0, 32618, 32731, 32748, 90, 0, 27068, 32675, 32748, 75, 0, 5945, 32111, 32744, 90, 0, 22852, 32207, 32731,
      75, 0, 2177, 30282, 32570, 75, 0, 14481, 29134, 32134, 0, 0, 2589, 24920, 31424, 0, 0, 8171, 21620, 28271, 75, 0, 169, 16674, 26696, 75, 0, 8192,
      16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0,
      0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBaseLf => [
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1828, 16851, 24012, 28649, 30422, 43, 0, 4, 8171, 22012, 28211,
      30477, 78, 0, 6923, 16016, 21706, 27149, 29436, 3, 0, 4, 7404, 16572, 22804, 28278, 83, 0, 5490, 8820, 15814, 20244, 24021, 92, 0, 4, 5052, 13398,
      18782, 23391, 2, 0, 3032, 8030, 13087, 17462, 21741, 0, 0, 4, 4819, 10626, 13564, 18007, 16, 0, 2261, 6418, 9159, 11973, 15591, 78, 0, 5, 3913,
      9731, 12580, 13840, 92, 0, 2300, 5287, 8547, 12143, 15837, 90, 0, 5, 2607, 6044, 8929, 11979, 90, 0, 1698, 5197, 8275, 11449, 12212, 18, 0, 49,
      2125, 4169, 7345, 10592, 0, 0, 588, 2906, 4192, 5998, 7090, 93, 0, 1289, 1297, 3318, 4626, 5829, 93, 0, 12754, 29010, 31539, 32136, 32523, 75, 0,
      5740, 26647, 31969, 32459, 32732, 10, 0, 7974, 23312, 28743, 31187, 32129, 78, 0, 4, 19122, 28115, 31351, 32328, 90, 0, 6004, 17753, 25489, 28906,
      30692, 78, 0, 4, 11476, 20286, 25973, 29118, 0, 0, 5318, 12906, 20831, 25848, 28911, 93, 0, 4, 8395, 15889, 22378, 27016, 90, 0, 3337, 10161,
      16413, 20903, 24729, 93, 0, 4, 6231, 13179, 19032, 23124, 78, 0, 2632, 8256, 13389, 18349, 22057, 93, 0, 4, 5539, 10753, 15541, 19671, 90, 0, 1647,
      4981, 8018, 10713, 12930, 78, 0, 133, 2595, 5758, 9172, 12046, 78, 0, 17458, 29871, 32000, 32546, 32702, 93, 0, 6925, 27088, 31750, 32368, 32706,
      93, 0, 10512, 24503, 29646, 31529, 32218, 93, 0, 862, 17944, 27174, 30714, 32074, 90, 0, 6509, 17436, 24062, 28298, 30439, 93, 0, 730, 11602,
      20450, 26039, 29031, 90, 0, 4334, 12843, 19639, 24807, 27809, 90, 0, 1182, 8304, 16062, 22058, 26408, 93, 0, 2763, 7942, 12551, 16873, 20575, 93,
      0, 588, 5113, 10255, 14725, 18439, 93, 0, 25261, 30274, 31401, 31859, 32108, 5, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 11341, 22787, 27330,
      29329, 30402, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 7870, 16597, 22314, 26036, 27646, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 9102,
      15212, 19596, 22630, 24714, 5, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 2627, 7584, 12537, 16148, 19228, 78, 0, 5461, 10923, 16384, 21845, 27307,
      0, 0, 1773, 5159, 8384, 11582, 14326, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1281, 3306, 5564, 7730, 10025, 93, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 28275, 32087, 32554, 32679, 32732, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 13124, 24281, 29249, 31039, 31932, 90, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 7252, 15503, 21990, 26021, 28329, 93, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 6766, 13251, 18520, 22234,
      24944, 93, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 2022, 6282, 10559, 13831, 16913, 93, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 8794, 30831,
      31512, 32035, 32245, 60, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 4155, 20109, 27969, 30536, 32143, 0, 0, 4, 10300, 22300, 28132, 30839, 75, 0,
      13302, 23761, 27348, 29952, 31476, 1, 0, 4, 14590, 24086, 28071, 29718, 1, 0, 6132, 14425, 20760, 25122, 27553, 76, 0, 4, 7592, 16048, 21694,
      25655, 81, 0, 3376, 10282, 14415, 19084, 23156, 1, 0, 4, 5986, 12540, 17467, 21046, 75, 0, 2339, 7935, 12252, 15518, 18022, 75, 0, 4, 4807, 8560,
      13742, 17846, 93, 0, 1008, 5061, 9267, 11938, 15655, 91, 0, 2687, 2712, 6941, 10360, 13721, 90, 0, 1067, 5070, 8639, 11287, 13789, 75, 0, 4, 3968,
      5983, 9072, 11954, 93, 0, 513, 3188, 4940, 6642, 8326, 93, 0, 1598, 1604, 3335, 5390, 7186, 93, 0, 18364, 30931, 32563, 32686, 32732, 78, 0, 20105,
      28028, 32148, 32696, 32722, 76, 0, 14335, 27700, 31502, 32326, 32673, 18, 0, 4, 23820, 30576, 32277, 32675, 75, 0, 13107, 25752, 29932, 31638,
      32381, 75, 0, 4, 19582, 27260, 30379, 31695, 90, 0, 6458, 17966, 24490, 28327, 30455, 93, 0, 4, 12996, 21614, 26979, 29871, 78, 0, 4362, 12372,
      18835, 23784, 27252, 93, 0, 4, 8398, 15799, 21724, 25631, 90, 0, 3430, 10462, 16282, 20919, 24340, 75, 0, 30, 6110, 12299, 17850, 22504, 75, 0,
      1926, 5825, 9243, 12462, 15052, 78, 0, 72, 3367, 7142, 10595, 13743, 78, 0, 24383, 32129, 32637, 32713, 32732, 93, 0, 9137, 30561, 32521, 32699,
      32732, 90, 0, 17270, 29740, 32008, 32483, 32655, 93, 0, 8, 25977, 31428, 32465, 32657, 75, 0, 12268, 25877, 30422, 31961, 32485, 90, 0, 12, 20569,
      28767, 31457, 32359, 90, 0, 7294, 18995, 26081, 29672, 31452, 93, 0, 181, 14139, 23494, 28458, 30918, 93, 0, 3440, 9808, 15386, 19904, 23390, 93,
      0, 139, 6455, 12703, 17797, 21832, 90, 0, 28752, 31869, 32320, 32478, 32572, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 15670, 27564, 30368,
      31493, 31993, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 9799, 20178, 25558, 28413, 30046, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 9356,
      16500, 21207, 24352, 26419, 6, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 2981, 9131, 14182, 18343, 21454, 75, 0, 5461, 10923, 16384, 21845, 27307,
      0, 0, 2154, 6775, 11531, 15084, 18264, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1257, 3940, 6890, 9699, 12030, 93, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 30668, 32581, 32693, 32736, 32740, 5, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 18504, 29402, 31702, 32283, 32519, 78, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 10766, 22532, 27978, 30115, 31262, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 8719, 18462, 24428,
      27561, 29580, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 3879, 10481, 15972, 19633, 22761, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      18644, 30427, 32255, 32544, 32664, 37, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 4549, 25234, 29518, 31595, 31998, 1, 0, 4, 12584, 25285, 29517,
      31566, 76, 0, 12259, 24561, 28578, 30638, 31755, 80, 0, 4, 18211, 26628, 30288, 31028, 25, 0, 5548, 13583, 19991, 25062, 27790, 15, 0, 4, 8981,
      17065, 22847, 26409, 75, 0, 2511, 8771, 13709, 18515, 21631, 90, 0, 4, 6091, 12402, 16401, 21384, 75, 0, 1456, 6940, 12018, 15507, 18576, 15, 0,
      3828, 4004, 7860, 12305, 16184, 91, 0, 1456, 5488, 8386, 12251, 14583, 90, 0, 5, 3667, 7540, 10600, 13938, 75, 0, 2172, 4278, 6935, 10386, 13380,
      93, 0, 6, 2661, 6993, 9316, 12044, 90, 0, 854, 2756, 4422, 6402, 8143, 75, 0, 4, 1978, 3940, 6072, 7460, 93, 0, 27597, 32474, 32665, 32730, 32734,
      16, 0, 24628, 29500, 31920, 32665, 32732, 2, 0, 16858, 28844, 31500, 32377, 32690, 90, 0, 4, 27050, 31611, 32598, 32708, 1, 0, 17412, 28372, 31092,
      32127, 32538, 75, 0, 4, 23035, 29401, 31561, 32362, 1, 0, 6754, 18144, 24912, 28603, 30596, 75, 0, 4, 15859, 24392, 28503, 30570, 0, 0, 4015,
      12511, 19603, 24562, 27900, 80, 0, 4, 9194, 17016, 22337, 26137, 75, 0, 3458, 10380, 16144, 21113, 24683, 90, 0, 5, 6767, 13223, 18657, 22519, 15,
      0, 1682, 5432, 8769, 12173, 14844, 93, 0, 7, 3903, 7423, 10655, 13533, 93, 0, 28336, 32620, 32715, 32736, 32740, 80, 0, 9058, 31414, 32677, 32736,
      32740, 0, 0, 23033, 31648, 32521, 32700, 32732, 75, 0, 75, 29218, 32255, 32646, 32732, 0, 0, 17992, 29745, 32048, 32579, 32724, 75, 0, 95, 26324,
      31408, 32426, 32663, 90, 0, 9671, 22972, 28881, 31303, 32233, 93, 0, 132, 18991, 27475, 30900, 32140, 75, 0, 3245, 10146, 15682, 20055, 23306, 90,
      0, 715, 6956, 13155, 18158, 21881, 78, 0, 30282, 32463, 32643, 32689, 32720, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 18363, 29970, 31740,
      32329, 32529, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 11103, 21929, 26883, 29338, 30615, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      10010, 15981, 20125, 22717, 24545, 26, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 2197, 6613, 12544, 16341, 19413, 32, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 977, 5129, 8874, 12334, 16079, 15, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1326, 3745, 5773, 7906, 10325, 35, 0, 5461,
      10923, 16384, 21845, 27307, 0, 0, 31687, 32702, 32738, 32742, 32746, 5, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 23101, 31425, 32294, 32485,
      32560, 76, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 14043, 26486, 29937, 30917, 31636, 6, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 11590,
      21553, 26089, 28623, 29781, 32, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 3345, 9687, 15060, 19237, 21946, 33, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 17981, 30263, 31343, 31835, 32228, 52, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 541, 19909, 25694, 31571, 32707, 56, 0, 5, 3008,
      18509, 26661, 30500, 6, 0, 6280, 16644, 22197, 27386, 30311, 31, 0, 3289, 9702, 18719, 20867, 24166, 42, 0, 2433, 8354, 15330, 20115, 23238, 2, 0,
      21, 9300, 13157, 16064, 22107, 7, 0, 3059, 5529, 10689, 14670, 16660, 87, 0, 36, 4415, 9690, 12203, 15756, 10, 0, 2528, 7188, 10559, 12046, 15715,
      90, 0, 228, 1917, 4701, 8762, 12870, 17, 0, 1318, 4984, 6874, 11801, 12832, 85, 0, 772, 1543, 4630, 8014, 10032, 90, 0, 1741, 4692, 6205, 8476,
      10822, 85, 0, 287, 1649, 4446, 6812, 8891, 10, 0, 819, 2068, 3940, 5617, 6164, 93, 0, 20, 1444, 2749, 3441, 5300, 92, 0, 22627, 30107, 31954,
      32695, 32732, 6, 0, 9634, 23470, 31648, 32544, 32656, 40, 0, 14808, 27300, 31048, 32355, 32547, 31, 0, 4, 26706, 31394, 32590, 32717, 16, 0, 14111,
      25840, 29676, 31196, 32100, 2, 0, 2240, 18421, 26730, 29569, 30965, 5, 0, 3320, 16652, 23243, 27800, 29610, 6, 0, 3241, 11944, 18304, 22700, 26752,
      3, 0, 2775, 10402, 16795, 21420, 24155, 82, 0, 42, 7547, 13763, 18308, 22325, 83, 0, 1526, 9483, 15296, 20232, 22733, 7, 0, 3770, 6135, 11174,
      17138, 20531, 93, 0, 1566, 4208, 7493, 9981, 11307, 75, 0, 10, 2707, 5347, 8016, 11209, 91, 0, 29051, 32611, 32732, 32736, 32740, 81, 0, 11740,
      31606, 32673, 32736, 32740, 15, 0, 23082, 31405, 32517, 32736, 32740, 15, 0, 1955, 29285, 32394, 32685, 32732, 15, 0, 16727, 28474, 31461, 32407,
      32710, 75, 0, 1043, 24584, 30321, 31899, 32456, 75, 0, 7685, 20689, 27553, 30514, 31627, 90, 0, 312, 15641, 24900, 29282, 31344, 78, 0, 2935, 8636,
      13745, 17661, 20515, 76, 0, 22, 6005, 11121, 15180, 18215, 81, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 607, 3034, 7889, 15777, 23666, 75, 0, 546, 1092, 5461, 8738, 19661,
      75, 0, 482, 9638, 11083, 11565, 13493, 75, 0, 840, 2101, 3781, 12603, 16384, 50, 0, 273, 7646, 7919, 10377, 13653, 50, 0, 390, 975, 1560, 11703,
      15409, 50, 0, 819, 1365, 2185, 5734, 6554, 50, 0, 356, 534, 890, 1603, 7480, 50, 0, 426, 2128, 4256, 5532, 6383, 50, 0, 226, 452, 1130, 3390, 4520,
      50, 0, 936, 2185, 3433, 4057, 5305, 0, 0, 213, 426, 851, 1702, 1915, 50, 0, 1130, 6780, 11299, 13559, 15819, 0, 0, 840, 1260, 1680, 2521, 3361, 50,
      0, 840, 2521, 2941, 3781, 6722, 75, 0, 607, 910, 1820, 2427, 2731, 25, 0, 2760, 9884, 19144, 26446, 28761, 75, 0, 6378, 8797, 14295, 25731, 30349,
      50, 0, 1022, 5182, 10071, 14523, 20142, 10, 0, 1625, 5578, 14671, 19283, 23851, 40, 0, 1493, 14043, 16621, 19742, 20896, 40, 0, 79, 5792, 10632,
      14519, 17217, 75, 0, 1896, 5958, 11645, 14353, 16249, 0, 0, 973, 3244, 6164, 8111, 11031, 0, 0, 2777, 4999, 8331, 10552, 13329, 75, 0, 799, 2398,
      5195, 7593, 11189, 25, 0, 1771, 5314, 8856, 12399, 15056, 75, 0, 2048, 6144, 14336, 16384, 18432, 50, 0, 509, 3735, 7980, 10017, 11715, 75, 0, 537,
      2149, 5551, 6088, 8416, 75, 0, 24857, 32089, 32690, 32716, 32732, 0, 0, 10411, 28445, 32559, 32722, 32732, 18, 0, 15845, 30289, 32552, 32660,
      32732, 40, 0, 7773, 29346, 31862, 32519, 32732, 40, 0, 9766, 24287, 28720, 30969, 32382, 82, 0, 585, 20320, 29044, 32023, 32449, 28, 0, 7627,
      18644, 24717, 29519, 31779, 0, 0, 2718, 15100, 26426, 29748, 31560, 0, 0, 2451, 8257, 11869, 16556, 19523, 12, 0, 256, 4651, 10581, 13824, 16341,
      92, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461,
      10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307,
      0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461,
      10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307,
      0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 2114, 21141, 25369, 30654, 32239, 15, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 549, 13587, 23108, 28767, 30410, 10, 0, 4, 5842, 19871, 26925, 30302, 1, 0, 4153, 12881, 20886, 25152, 28465, 5, 0, 4, 9887,
      17074, 23240, 26922, 1, 0, 3509, 9661, 15222, 20437, 24828, 3, 0, 4, 5559, 13171, 19109, 22949, 1, 0, 2887, 7713, 11843, 15697, 19332, 18, 0, 4,
      5122, 9599, 14742, 18968, 76, 0, 2828, 6215, 10303, 13224, 16380, 18, 0, 4, 2931, 7161, 10506, 14230, 18, 0, 1614, 5662, 8479, 11366, 13422, 18, 0,
      4, 1770, 4011, 7227, 9349, 17, 0, 1307, 3944, 6304, 9227, 11645, 83, 0, 4, 2665, 4779, 7323, 9602, 93, 0, 1058, 2942, 4397, 5803, 6862, 78, 0, 8,
      1344, 2527, 4536, 6155, 78, 0, 13961, 27727, 31548, 32432, 32640, 30, 0, 2708, 23637, 31303, 32335, 32585, 1, 0, 8468, 21640, 27998, 30901, 32015,
      90, 0, 4, 16662, 26837, 30837, 32112, 90, 0, 6388, 17049, 24419, 28383, 30593, 90, 0, 4, 12537, 21264, 26680, 30075, 5, 0, 4692, 13240, 20421,
      25309, 28482, 78, 0, 4, 9230, 16499, 22332, 26503, 0, 0, 3442, 10509, 16259, 21231, 24617, 0, 0, 4, 6258, 12848, 18162, 22620, 90, 0, 2789, 8106,
      13273, 17690, 21420, 78, 0, 4, 5418, 10448, 15448, 19662, 83, 0, 1801, 4801, 7786, 10991, 13154, 93, 0, 25, 3162, 6409, 9255, 12072, 3, 0, 18092,
      29844, 32040, 32571, 32719, 75, 0, 9164, 26106, 31175, 32321, 32602, 78, 0, 11343, 24700, 29814, 31603, 32215, 93, 0, 22, 18800, 27925, 31139,
      32203, 90, 0, 6970, 17708, 24782, 28661, 30778, 93, 0, 38, 12260, 21656, 27173, 30241, 75, 0, 4769, 13169, 19793, 24809, 28254, 78, 0, 145, 8816,
      16919, 22877, 26986, 78, 0, 2805, 8155, 12943, 17359, 21110, 78, 0, 566, 5051, 10431, 15290, 19445, 78, 0, 21153, 29831, 31499, 32049, 32276, 75,
      0, 5461, 10923, 16384, 21845, 27307, 0, 0, 11827, 24672, 29069, 30619, 31334, 93, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 6970, 16794, 23049,
      26961, 28915, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 6107, 13557, 19154, 23110, 25619, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 2702,
      7985, 12910, 17340, 20552, 78, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1993, 5600, 9439, 13043, 16257, 90, 0, 5461, 10923, 16384, 21845, 27307,
      0, 0, 1269, 3987, 6708, 9519, 11780, 93, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 26630, 32076, 32532, 32672, 32731, 75, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 13939, 25333, 29988, 31536, 32142, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 6772, 15540, 22058, 26174, 28801, 75, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5996, 13722, 19150, 22923, 25872, 78, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 2372, 6802, 11003, 14855,
      18017, 78, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 17303, 31326, 31526, 32376, 32710, 11, 0, 260, 16384, 22105, 27307, 28867, 68, 0, 1845,
      17089, 26116, 30050, 31620, 75, 0, 4, 7809, 21186, 27970, 30787, 75, 0, 9621, 20802, 26452, 29388, 31088, 0, 0, 4, 15476, 24099, 28279, 30173, 1,
      0, 5542, 13743, 19899, 24736, 27946, 75, 0, 4, 8467, 16948, 22772, 26471, 0, 0, 3700, 10363, 15560, 20281, 23726, 75, 0, 4, 6038, 11885, 17198,
      21363, 15, 0, 2418, 7197, 12060, 15605, 19277, 93, 0, 4, 4658, 9217, 13468, 17379, 78, 0, 1804, 6314, 9128, 12718, 15539, 91, 0, 1372, 1648, 6025,
      9656, 13223, 78, 0, 1735, 4846, 7989, 10786, 13487, 78, 0, 4, 3323, 6453, 9627, 12335, 93, 0, 1072, 3013, 4878, 6783, 8518, 93, 0, 10, 1926, 3795,
      5732, 7600, 93, 0, 18024, 30489, 32251, 32626, 32732, 90, 0, 19896, 24724, 31657, 32534, 32732, 5, 0, 11660, 26630, 30824, 32187, 32598, 75, 0, 4,
      21429, 29602, 31983, 32544, 0, 0, 12486, 24964, 29580, 31503, 32248, 15, 0, 4, 19295, 27630, 30822, 31918, 1, 0, 6927, 17619, 24441, 28334, 30439,
      78, 0, 4, 12994, 22001, 27172, 29927, 75, 0, 4541, 12600, 19151, 24114, 27363, 93, 0, 4, 8631, 16251, 21921, 25807, 0, 0, 3464, 9852, 15685, 20588,
      24106, 78, 0, 4, 6580, 12812, 18079, 22278, 0, 0, 2085, 5889, 9302, 12624, 15262, 93, 0, 69, 3305, 6891, 10477, 13651, 78, 0, 23748, 31870, 32594,
      32721, 32732, 90, 0, 10783, 29998, 32378, 32682, 32732, 78, 0, 17733, 30083, 32212, 32605, 32725, 75, 0, 187, 25993, 31535, 32484, 32683, 75, 0,
      12827, 26254, 30707, 32112, 32556, 75, 0, 92, 21424, 29165, 31621, 32404, 75, 0, 7651, 19635, 26664, 30009, 31616, 78, 0, 27, 14981, 24532, 29277,
      31387, 75, 0, 3603, 10277, 15911, 20395, 23870, 78, 0, 350, 6796, 13207, 18418, 22380, 3, 0, 28587, 32126, 32526, 32643, 32695, 75, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 16637, 28727, 31322, 32097, 32381, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 9765, 21318, 26832, 29587, 30810, 75,
      0, 5461, 10923, 16384, 21845, 27307, 0, 0, 6949, 15290, 21217, 24889, 27171, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 3604, 10158, 15795,
      20231, 23348, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 2312, 7277, 11902, 16059, 19358, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1616,
      4713, 7922, 10951, 13675, 93, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 30272, 32591, 32703, 32736, 32740, 0, 0, 5461, 10923, 16384, 21845, 27307,
      0, 0, 19778, 30226, 32065, 32498, 32646, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 11082, 23345, 28543, 30633, 31593, 75, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 7718, 18010, 24057, 27609, 29598, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 3560, 10218, 15775, 20026, 23024, 75,
      0, 5461, 10923, 16384, 21845, 27307, 0, 0, 22472, 31406, 32415, 32617, 32686, 37, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 4579, 20789, 27200,
      30357, 31565, 0, 0, 4, 12804, 24534, 29241, 31305, 7, 0, 10553, 22962, 27982, 30214, 31394, 1, 0, 4, 17230, 25117, 28842, 30403, 0, 0, 5244, 13272,
      19764, 24354, 27332, 15, 0, 4, 8510, 16126, 21941, 25809, 0, 0, 3263, 9944, 15196, 19855, 22889, 78, 0, 4, 6173, 11683, 16946, 21240, 75, 0, 1953,
      7145, 11524, 15201, 18227, 5, 0, 290, 4454, 9436, 13541, 17364, 75, 0, 1722, 5876, 9313, 13099, 15693, 75, 0, 4, 3730, 7620, 11131, 14444, 75, 0,
      1665, 4813, 7575, 10457, 12877, 0, 0, 4, 3095, 6224, 9491, 12462, 90, 0, 1050, 3459, 5369, 7424, 9155, 93, 0, 125, 1583, 3405, 5421, 7274, 15, 0,
      25676, 31984, 32605, 32712, 32732, 75, 0, 22804, 26009, 31701, 32573, 32732, 0, 0, 13894, 27451, 31145, 32228, 32639, 15, 0, 4, 23912, 30395,
      32138, 32610, 75, 0, 14722, 26873, 30554, 31901, 32382, 81, 0, 4, 19859, 27062, 30489, 31792, 6, 0, 6399, 16967, 23871, 27811, 30028, 78, 0, 4,
      13114, 21748, 26707, 29694, 0, 0, 4205, 12741, 19447, 23962, 26806, 76, 0, 4, 8506, 15656, 21414, 25696, 78, 0, 3566, 10323, 16256, 20824, 24096,
      75, 0, 4, 6984, 13002, 18282, 22495, 90, 0, 1775, 5940, 9908, 13605, 16182, 0, 0, 33, 4084, 7837, 11117, 14306, 80, 0, 26506, 32458, 32715, 32736,
      32740, 90, 0, 8374, 30740, 32600, 32729, 32733, 93, 0, 20516, 31118, 32508, 32699, 32732, 75, 0, 9, 27963, 32073, 32637, 32732, 75, 0, 15612,
      28327, 31610, 32454, 32687, 80, 0, 26, 24066, 30443, 32138, 32600, 80, 0, 8459, 21222, 27807, 30732, 31943, 78, 0, 26, 16663, 26041, 30121, 31822,
      75, 0, 4168, 12043, 18257, 22879, 26034, 75, 0, 44, 8409, 15622, 20993, 24796, 0, 0, 30650, 32519, 32673, 32723, 32732, 75, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 17529, 29628, 31828, 32359, 32545, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 10542, 21115, 26318, 29161, 30805, 7, 0, 5461,
      10923, 16384, 21845, 27307, 0, 0, 10247, 15768, 19711, 22296, 24028, 31, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 2397, 7449, 12493, 16590,
      19724, 56, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1869, 5577, 9489, 12835, 15631, 56, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1228, 3968,
      6037, 8766, 10801, 55, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 31955, 32716, 32740, 32744, 32748, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      22693, 31709, 32467, 32593, 32659, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 14735, 26877, 30393, 31770, 32325, 1, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 9390, 20635, 25906, 28733, 30212, 6, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 4403, 11798, 18101, 22593, 25468, 5, 0, 5461,
      10923, 16384, 21845, 27307, 0, 0, 17498, 29424, 31225, 31893, 32132, 62, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 4465, 19403, 25248, 29392,
      31099, 7, 0, 4, 11650, 23783, 29177, 30996, 7, 0, 9152, 21002, 26411, 29197, 30838, 6, 0, 387, 15169, 23639, 27517, 29225, 7, 0, 4263, 12796,
      18125, 23216, 25968, 76, 0, 4, 8811, 16017, 21391, 24903, 1, 0, 2963, 7692, 13120, 17437, 20742, 75, 0, 4, 5759, 11337, 16128, 19807, 78, 0, 2381,
      7283, 11060, 13175, 15657, 78, 0, 30, 3641, 7204, 11473, 15621, 76, 0, 1314, 5852, 7870, 11057, 13558, 75, 0, 1846, 2126, 5191, 9398, 12426, 75, 0,
      1838, 5614, 8157, 11023, 13394, 93, 0, 711, 875, 4561, 6006, 8631, 31, 0, 1166, 3234, 5698, 8017, 9616, 93, 0, 25, 1054, 2149, 3082, 4062, 0, 0,
      26289, 31974, 32589, 32707, 32732, 6, 0, 15601, 27297, 32026, 32579, 32732, 30, 0, 14722, 28032, 31407, 32465, 32660, 92, 0, 4, 25486, 30863,
      32285, 32652, 81, 0, 14143, 25751, 29446, 31254, 32093, 75, 0, 54, 19128, 26757, 29947, 31382, 1, 0, 5488, 15901, 22490, 26764, 29217, 75, 0, 61,
      12497, 20739, 25857, 28681, 6, 0, 4022, 11170, 17442, 21682, 24925, 75, 0, 4, 7890, 14887, 20318, 24465, 75, 0, 3011, 9192, 14601, 19495, 22381, 0,
      0, 328, 6291, 12024, 16828, 20336, 1, 0, 1563, 4884, 8005, 10967, 13252, 90, 0, 14, 3264, 6674, 9678, 12501, 90, 0, 28318, 32551, 32737, 32741,
      32745, 75, 0, 8123, 31532, 32680, 32736, 32740, 76, 0, 21238, 31149, 32509, 32707, 32732, 75, 0, 138, 28353, 32132, 32659, 32732, 0, 0, 16317,
      28616, 31700, 32471, 32706, 1, 0, 645, 23978, 30123, 31941, 32494, 83, 0, 8177, 21167, 27635, 30495, 31817, 93, 0, 240, 16105, 25295, 29540, 31448,
      75, 0, 3393, 9936, 15268, 19487, 22467, 76, 0, 100, 7031, 13173, 17962, 21368, 1, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461,
      10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307,
      0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461,
      10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307,
      0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 14193, 27782, 31321, 32004, 32607, 50, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1210, 13319, 22982, 27380, 30780, 37, 0, 4,
      7290, 20938, 26753, 30532, 32, 0, 6129, 19017, 24319, 27326, 29222, 32, 0, 108, 12264, 17594, 22318, 25161, 57, 0, 3672, 16362, 17673, 20077,
      22838, 26, 0, 1389, 4066, 11635, 17622, 22074, 7, 0, 2395, 9381, 12019, 14390, 17169, 40, 0, 123, 3545, 5521, 12207, 15924, 33, 0, 2084, 5758,
      9241, 11873, 14327, 93, 0, 14, 4141, 8239, 10165, 13119, 93, 0, 1510, 4925, 7765, 10264, 12295, 18, 0, 424, 2326, 5212, 9049, 12105, 93, 0, 1310,
      4491, 6944, 9377, 11560, 17, 0, 796, 2092, 4230, 6299, 9460, 18, 0, 575, 2082, 3357, 4723, 5504, 93, 0, 407, 1183, 2575, 3784, 5063, 90, 0, 21859,
      29753, 31615, 32585, 32702, 31, 0, 3511, 29157, 31832, 32567, 32701, 65, 0, 13469, 26644, 30586, 31697, 32163, 27, 0, 43, 24491, 30511, 31649,
      32156, 32, 0, 11517, 23927, 28667, 30593, 31651, 1, 0, 25, 17446, 24435, 28271, 30325, 6, 0, 6058, 16232, 22050, 26218, 27912, 1, 0, 168, 8904,
      17397, 23318, 27175, 75, 0, 3216, 9575, 15671, 19813, 23338, 76, 0, 65, 6797, 12411, 18393, 22224, 1, 0, 2705, 8581, 12260, 16653, 20249, 90, 0,
      396, 5255, 11135, 16441, 20215, 0, 0, 1193, 3568, 6140, 8638, 10114, 93, 0, 11, 2647, 5137, 7270, 9301, 75, 0, 27677, 32597, 32738, 32742, 32746,
      26, 0, 9101, 31116, 32717, 32736, 32740, 2, 0, 17896, 30207, 32257, 32653, 32732, 75, 0, 325, 26949, 31766, 32617, 32732, 16, 0, 13007, 26339,
      30456, 31958, 32494, 75, 0, 638, 21532, 29168, 31580, 32346, 80, 0, 6432, 18636, 25684, 29741, 31417, 0, 0, 399, 14022, 22914, 27926, 30488, 1, 0,
      2460, 7366, 11813, 15406, 18038, 90, 0, 141, 5139, 9696, 13649, 16881, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 3361, 19325, 24366, 31088, 31928, 50, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1632, 15337, 24150, 28503, 30563, 2, 0, 4, 5295,
      20829, 28126, 30850, 0, 0, 6632, 16063, 23298, 27040, 29721, 3, 0, 4, 11374, 19507, 24923, 28568, 25, 0, 4909, 11090, 17838, 22385, 26279, 15, 0,
      35, 6017, 15862, 22480, 26459, 0, 0, 3589, 9811, 14531, 19054, 22695, 3, 0, 4, 6364, 9855, 16927, 21591, 0, 0, 2743, 7444, 12418, 15058, 19040, 0,
      0, 6, 2870, 8495, 12527, 16693, 18, 0, 1596, 6378, 10210, 14940, 17169, 93, 0, 4, 1626, 3090, 7519, 9718, 18, 0, 648, 4541, 7588, 11572, 14642, 5,
      0, 5, 3893, 6075, 9405, 12116, 18, 0, 1519, 3450, 5055, 6173, 7170, 8, 0, 5, 2567, 3706, 7533, 9113, 90, 0, 14288, 28805, 31683, 32583, 32700, 78,
      0, 64, 24516, 31405, 32371, 32655, 6, 0, 8353, 22447, 29049, 31579, 32315, 78, 0, 4, 16982, 27998, 31526, 32421, 0, 0, 7498, 18802, 25718, 29605,
      31419, 75, 0, 4, 13992, 23750, 28392, 31093, 0, 0, 5931, 15139, 22182, 27418, 29974, 78, 0, 4, 12206, 21157, 26583, 29002, 0, 0, 4417, 12408,
      19565, 24937, 27743, 0, 0, 6, 8793, 17130, 22092, 26855, 1, 0, 3697, 10293, 16641, 21345, 25242, 78, 0, 4, 7551, 14182, 20667, 25647, 18, 0, 3788,
      10092, 15480, 20531, 23568, 76, 0, 30, 4783, 10714, 16396, 20863, 0, 0, 18808, 30564, 32414, 32708, 32732, 93, 0, 8341, 26149, 31856, 32628, 32726,
      3, 0, 13189, 27414, 31625, 32526, 32712, 90, 0, 95, 21665, 30252, 32221, 32614, 3, 0, 9837, 22542, 28890, 31327, 32298, 78, 0, 6, 16453, 26512,
      30728, 32308, 75, 0, 7017, 18407, 25212, 29652, 31622, 78, 0, 31, 11962, 22617, 28211, 31109, 75, 0, 5446, 14294, 21338, 26300, 29677, 78, 0, 156,
      8220, 17040, 23841, 28514, 78, 0, 24803, 31286, 32079, 32381, 32540, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 12821, 26214, 30050, 31373,
      31972, 93, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 7896, 17264, 23904, 27850, 29752, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 7045, 14770,
      19995, 23659, 26108, 78, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 2310, 6418, 12150, 16868, 20631, 78, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      1672, 5533, 10030, 13735, 17567, 93, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1219, 4524, 7028, 10416, 13388, 93, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 29688, 32425, 32651, 32731, 32735, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 15856, 26584, 30786, 32053, 32570, 90, 0, 5461,
      10923, 16384, 21845, 27307, 0, 0, 8823, 17890, 24454, 28342, 30615, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 7001, 15331, 21333, 25485,
      28372, 93, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 3542, 10300, 15274, 19865, 23271, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 20460,
      32339, 32513, 32662, 32732, 13, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 283, 17174, 26580, 30375, 31638, 75, 0, 4, 5576, 21745, 28213, 30821,
      75, 0, 11048, 22170, 26485, 29197, 30921, 0, 0, 4, 16199, 25093, 29139, 30504, 0, 0, 6377, 13511, 19779, 25102, 28132, 0, 0, 4, 7377, 18122, 23594,
      27200, 78, 0, 4500, 10287, 15895, 21180, 24672, 0, 0, 16, 5691, 12262, 17802, 21695, 0, 0, 2790, 7843, 12604, 16931, 20564, 93, 0, 4, 4821, 9847,
      13980, 18278, 91, 0, 1381, 7439, 10964, 14802, 18073, 76, 0, 1522, 2450, 6619, 10499, 14157, 16, 0, 2025, 5643, 8935, 12150, 14843, 90, 0, 224,
      2917, 6661, 10512, 13337, 90, 0, 1368, 3825, 6654, 9038, 11091, 90, 0, 41, 2582, 5312, 7720, 10479, 90, 0, 20410, 31676, 32514, 32692, 32732, 80,
      0, 25631, 26346, 32305, 32649, 32732, 6, 0, 9017, 26371, 30820, 32288, 32624, 75, 0, 4, 20642, 29893, 32138, 32626, 0, 0, 11957, 24371, 29434,
      31605, 32329, 90, 0, 4, 19715, 28037, 30945, 32081, 1, 0, 6587, 17392, 24549, 28765, 30910, 75, 0, 4, 13017, 22846, 28010, 30563, 75, 0, 4820,
      13076, 20235, 25274, 28367, 90, 0, 4, 9517, 18022, 23590, 27505, 75, 0, 3839, 11042, 17152, 22327, 25816, 93, 0, 4, 7434, 14558, 20495, 24720, 90,
      0, 3178, 9048, 14018, 18246, 21456, 93, 0, 41, 4587, 9592, 14488, 18984, 75, 0, 24602, 32389, 32700, 32736, 32740, 75, 0, 7626, 30290, 32589,
      32730, 32734, 75, 0, 17206, 30451, 32404, 32696, 32732, 90, 0, 4, 26159, 31880, 32631, 32732, 75, 0, 12799, 26717, 31223, 32384, 32678, 75, 0, 4,
      21576, 29603, 32028, 32595, 0, 0, 7923, 20676, 27760, 30909, 32092, 78, 0, 10, 15320, 25351, 29888, 31811, 78, 0, 4552, 13193, 20089, 24958, 28270,
      78, 0, 29, 9104, 17079, 23044, 27203, 78, 0, 29032, 32327, 32595, 32682, 32720, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 16965, 29286, 31651,
      32307, 32527, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 9346, 21389, 27317, 29974, 31327, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 6585,
      15649, 21693, 25674, 28044, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 3417, 10093, 16159, 21188, 24606, 90, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 2304, 7456, 12293, 16563, 20267, 93, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1811, 5284, 8853, 12277, 15769, 93, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 30975, 32679, 32738, 32742, 32746, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 20345, 30725, 32278, 32643, 32726, 93,
      0, 5461, 10923, 16384, 21845, 27307, 0, 0, 12243, 25011, 29788, 31583, 32260, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 8494, 19928, 26600,
      29501, 31142, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 4992, 13924, 20358, 24637, 27524, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      24594, 32389, 32641, 32718, 32732, 37, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 2358, 19217, 26997, 30649, 31793, 1, 0, 4, 10990, 24500, 28869,
      31218, 5, 0, 12447, 24328, 28566, 30469, 31468, 1, 0, 4, 18559, 25929, 29452, 30837, 1, 0, 6059, 14350, 21101, 25538, 28284, 0, 0, 4, 8626, 17947,
      23810, 27621, 1, 0, 3725, 10288, 16087, 20666, 24016, 75, 0, 4, 6533, 12288, 17848, 22413, 80, 0, 2171, 7502, 12172, 15887, 19156, 0, 0, 7, 5094,
      9919, 14712, 18887, 90, 0, 2182, 6455, 10199, 13836, 17142, 75, 0, 4, 4141, 8300, 12354, 15957, 75, 0, 1639, 5232, 8372, 11445, 14349, 75, 0, 10,
      3077, 6545, 10446, 13509, 0, 0, 1084, 4304, 6721, 9558, 11647, 75, 0, 545, 1846, 4045, 6508, 8619, 15, 0, 24344, 31910, 32550, 32682, 32732, 86, 0,
      26511, 26812, 32257, 32605, 32732, 6, 0, 11758, 27192, 31302, 32386, 32693, 76, 0, 4, 22871, 30546, 32311, 32672, 76, 0, 14135, 26534, 30495,
      32044, 32475, 1, 0, 4, 20045, 27213, 30377, 31787, 5, 0, 7076, 18263, 25043, 28687, 30681, 78, 0, 4, 13464, 22336, 27466, 30144, 0, 0, 4633, 13655,
      20720, 25269, 27732, 90, 0, 4, 8679, 16355, 22272, 26693, 90, 0, 3748, 10999, 17182, 22075, 25415, 75, 0, 4, 7508, 14197, 19726, 24108, 90, 0,
      2184, 7460, 12244, 16404, 19473, 75, 0, 69, 5366, 10343, 14774, 18517, 76, 0, 25069, 32379, 32715, 32736, 32740, 90, 0, 5129, 30522, 32636, 32736,
      32740, 75, 0, 19064, 30841, 32497, 32710, 32732, 75, 0, 4, 27337, 32042, 32655, 32732, 0, 0, 15344, 28138, 31636, 32491, 32707, 0, 0, 10, 23734,
      30387, 32192, 32638, 0, 0, 8553, 21612, 28244, 31035, 32141, 93, 0, 4, 16669, 26367, 30466, 32062, 75, 0, 4707, 13756, 20729, 25449, 28537, 75, 0,
      9, 9798, 18016, 23799, 27538, 75, 0, 30472, 32430, 32636, 32704, 32730, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 16740, 29432, 31724, 32306,
      32530, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 9770, 21395, 26819, 29645, 31040, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5883, 13836,
      19460, 22882, 25424, 6, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 3255, 9742, 15113, 19977, 23209, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      2318, 6734, 11462, 15492, 18969, 91, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 1344, 4886, 8490, 11147, 13803, 1, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 31970, 32735, 32740, 32744, 32748, 15, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 21766, 31615, 32549, 32682, 32732, 75, 0, 5461,
      10923, 16384, 21845, 27307, 0, 0, 14071, 27537, 31162, 32180, 32564, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 9394, 22451, 28320, 30624,
      31619, 93, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 6357, 16098, 22083, 26080, 28701, 76, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 22670,
      31040, 32062, 32396, 32494, 62, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 6204, 18887, 26106, 29994, 31527, 1, 0, 4, 13216, 24238, 29218, 31178,
      0, 0, 10730, 22881, 27929, 30084, 31344, 25, 0, 4, 18763, 26180, 29027, 30353, 26, 0, 4419, 14204, 19910, 24823, 27593, 6, 0, 4, 9746, 17528,
      23820, 27251, 0, 0, 3252, 8648, 14582, 18530, 21957, 31, 0, 4, 6941, 13319, 18486, 23105, 75, 0, 2193, 8919, 13231, 16176, 19402, 75, 0, 957, 4227,
      8679, 14052, 18540, 0, 0, 1055, 5756, 9129, 12574, 14838, 26, 0, 822, 4183, 8160, 12989, 16983, 75, 0, 2072, 7295, 11937, 15990, 18808, 90, 0,
      1296, 1658, 4422, 5572, 8265, 26, 0, 1733, 4681, 7680, 10654, 12528, 75, 0, 4, 1678, 2994, 4855, 6537, 75, 0, 24889, 31894, 32576, 32692, 32732, 6,
      0, 7489, 28023, 32440, 32702, 32732, 12, 0, 13420, 28082, 31481, 32420, 32693, 2, 0, 4, 24196, 30708, 32346, 32682, 5, 0, 14158, 26101, 30271,
      31760, 32366, 5, 0, 4, 20337, 27469, 30511, 31808, 5, 0, 6545, 17433, 24600, 28570, 30488, 15, 0, 4, 14301, 23067, 27600, 30048, 0, 0, 4611, 12681,
      19425, 24119, 27368, 75, 0, 6, 8765, 16411, 22190, 26422, 90, 0, 3293, 10520, 16126, 21429, 23703, 0, 0, 13, 7300, 14277, 19168, 23448, 75, 0,
      2464, 7343, 11864, 15738, 18418, 90, 0, 85, 4192, 8349, 12391, 15795, 0, 0, 26166, 32502, 32728, 32736, 32740, 0, 0, 4561, 31126, 32673, 32736,
      32740, 76, 0, 19676, 30981, 32490, 32712, 32732, 75, 0, 5, 27917, 32248, 32677, 32732, 1, 0, 15573, 28642, 31918, 32572, 32718, 1, 0, 33, 24002,
      30459, 32142, 32635, 80, 0, 8718, 22161, 28870, 31388, 32324, 76, 0, 37, 17061, 26380, 30433, 31990, 75, 0, 4574, 13326, 20007, 24664, 27510, 75,
      0, 75, 9240, 17009, 22503, 26129, 80, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 15828, 27456, 29866, 30952,
      31512, 62, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 4322, 17878, 25258, 29337, 30946, 31, 0, 4, 11985, 23302, 27957, 30495, 6, 0, 9877, 22124,
      26984, 29481, 30923, 1, 0, 4, 18007, 23542, 27862, 29724, 7, 0, 4896, 15934, 20448, 22985, 25552, 6, 0, 882, 5246, 14586, 20929, 25166, 31, 0,
      2897, 11697, 15855, 19987, 22265, 1, 0, 4, 5352, 8285, 14883, 19798, 1, 0, 2550, 7215, 11328, 15219, 17984, 3, 0, 4, 4270, 8893, 12038, 15001, 18,
      0, 1976, 5938, 10048, 13248, 15220, 1, 0, 74, 2872, 5881, 8719, 12203, 3, 0, 1557, 5182, 7687, 10041, 12530, 18, 0, 302, 3173, 6064, 9146, 12139,
      16, 0, 1041, 2835, 4612, 6619, 7701, 75, 0, 284, 1622, 3979, 5622, 7317, 75, 0, 23459, 31826, 32523, 32706, 32732, 32, 0, 4370, 28739, 32302,
      32698, 32732, 30, 0, 14211, 27544, 31308, 32252, 32647, 0, 0, 4, 24453, 30550, 32209, 32593, 1, 0, 13549, 26000, 29944, 31604, 32248, 1, 0, 4,
      19875, 26915, 30003, 31480, 6, 0, 6688, 18459, 24591, 28101, 29825, 1, 0, 956, 10175, 19300, 25085, 28308, 1, 0, 4149, 12273, 18024, 22204, 25189,
      0, 0, 4, 7907, 14615, 20513, 24277, 0, 0, 3084, 9362, 14515, 19060, 22086, 0, 0, 881, 5812, 11992, 16891, 21229, 1, 0, 2270, 6094, 9436, 13046,
      15065, 90, 0, 4, 2628, 6124, 9042, 11413, 1, 0, 26213, 32584, 32715, 32736, 32740, 31, 0, 9595, 31175, 32663, 32736, 32740, 81, 0, 19100, 30551,
      32351, 32675, 32732, 80, 0, 42, 27427, 31958, 32640, 32732, 1, 0, 14907, 27403, 31007, 32163, 32585, 0, 0, 74, 23383, 30040, 31948, 32492, 6, 0,
      8140, 21140, 27523, 30537, 31800, 1, 0, 601, 15748, 25003, 29331, 31277, 1, 0, 3878, 11230, 17295, 21736, 24654, 75, 0, 267, 7839, 14608, 19822,
      23499, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 100, 16721, 28276, 31260, 32398, 1, 0, 4, 6986, 23211, 29768, 31892, 1, 0, 6124, 20746, 26659, 30297, 32090, 80, 0, 4,
      20450, 26906, 29984, 32052, 42, 0, 2483, 9881, 20654, 28573, 31617, 7, 0, 4478, 5170, 20007, 29247, 31101, 12, 0, 4402, 12594, 21642, 24821, 29711,
      60, 0, 119, 12229, 15790, 22676, 27425, 28, 0, 5174, 12072, 22420, 24145, 25869, 0, 0, 728, 2913, 5825, 21117, 22574, 90, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461,
      10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 18225, 31062, 32659, 32736, 32740, 31, 0, 747, 25457, 32313, 32736,
      32740, 43, 0, 9428, 30477, 32339, 32668, 32696, 18, 0, 4, 21160, 31076, 32661, 32732, 0, 0, 14256, 29803, 32043, 32616, 32732, 75, 0, 10, 23629,
      31540, 32549, 32730, 32, 0, 8535, 25300, 30787, 31549, 32463, 85, 0, 1351, 18749, 29052, 31248, 32599, 90, 0, 5461, 10923, 16384, 21845, 27307, 0,
      0, 3855, 9638, 17348, 19275, 23130, 50, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 20884, 32507, 32740, 32744, 32748, 15, 0, 11439, 30717, 32718, 32736, 32740, 83, 0,
      16651, 32234, 32676, 32736, 32740, 15, 0, 2783, 29097, 32503, 32736, 32740, 80, 0, 14119, 29823, 32164, 32617, 32692, 12, 0, 2682, 23298, 31008,
      32517, 32684, 88, 0, 10503, 29407, 31508, 31928, 32348, 25, 0, 886, 19484, 30111, 30997, 31882, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 29595, 31985, 32553, 32665, 32732, 93, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 16090, 27467, 31184,
      32157, 32704, 1, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 11881, 22576, 26436, 31160, 32105, 27, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 4886,
      21845, 24001, 27882, 28169, 60, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 29540, 32735, 32740, 32744, 32748, 6, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 21479, 29463, 32511, 32736, 32740, 93,
      0, 5461, 10923, 16384, 21845, 27307, 0, 0, 15056, 26273, 29816, 32178, 32473, 25, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 10519,
      30400, 31391, 32327, 32713, 15, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 86, 20785, 28528, 31103, 32087, 0, 0, 4, 6067, 24484, 29795, 31615, 0,
      0, 10869, 20589, 26954, 30327, 31505, 0, 0, 4, 15477, 26105, 29564, 31257, 1, 0, 4914, 15045, 23040, 27717, 30490, 0, 0, 4, 10307, 19393, 25816,
      29383, 15, 0, 2819, 10379, 17295, 23231, 27208, 75, 0, 2939, 6238, 14472, 21322, 25358, 1, 0, 2510, 8572, 13721, 19650, 24615, 91, 0, 4, 6558,
      12858, 16531, 22847, 1, 0, 2098, 8373, 11493, 16534, 21082, 10, 0, 371, 3300, 8699, 14469, 19163, 76, 0, 1409, 6107, 9513, 13859, 18674, 40, 0,
      1882, 3210, 8081, 12842, 17048, 85, 0, 780, 5461, 7802, 10923, 13263, 0, 0, 537, 4835, 8058, 10744, 13967, 90, 0, 21042, 31954, 32667, 32736,
      32740, 18, 0, 28136, 28288, 32626, 32720, 32732, 57, 0, 7851, 28094, 31782, 32677, 32732, 78, 0, 4, 21935, 31329, 32631, 32732, 1, 0, 12762, 26468,
      31109, 32414, 32693, 90, 0, 4, 21556, 29551, 32049, 32643, 0, 0, 10020, 22866, 29258, 31456, 32395, 90, 0, 4, 17576, 27446, 31017, 32403, 0, 0,
      7348, 19414, 26844, 30566, 31941, 90, 0, 4, 12308, 22780, 28574, 31279, 75, 0, 6457, 17740, 24197, 28585, 30902, 78, 0, 769, 11802, 20680, 26000,
      30085, 15, 0, 4625, 14072, 20960, 25388, 28438, 40, 0, 185, 8492, 16246, 20861, 25568, 90, 0, 24491, 32563, 32740, 32744, 32748, 90, 0, 10193,
      31065, 32692, 32736, 32740, 75, 0, 18023, 31654, 32683, 32736, 32740, 78, 0, 4, 28229, 32493, 32736, 32740, 0, 0, 15126, 29669, 32385, 32717,
      32732, 3, 0, 4, 25310, 31745, 32662, 32732, 0, 0, 11803, 26851, 31619, 32578, 32732, 90, 0, 4, 21347, 30308, 32362, 32732, 75, 0, 8413, 22123,
      28902, 31454, 32484, 91, 0, 533, 15815, 26833, 31091, 32338, 1, 0, 30851, 32572, 32702, 32736, 32740, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      15898, 29692, 32156, 32573, 32722, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 9275, 21031, 27592, 31095, 32259, 78, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 7586, 16864, 22782, 27672, 30277, 83, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 4779, 14336, 21504, 25259, 27307, 25, 0, 5461,
      10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307,
      0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 32033, 32744, 32748, 32752, 32756, 3, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 21905, 31682, 32689,
      32736, 32740, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 16223, 28310, 31943, 32665, 32704, 2, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      10587, 25458, 29995, 32012, 32516, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 20744, 31573, 32432, 32575, 32732, 37, 0, 2048, 24576, 26624, 28672, 30720, 50, 0, 1512, 20783, 28537, 31233, 32030, 0, 0, 4,
      9686, 25465, 29825, 31669, 0, 0, 11418, 22879, 28443, 30589, 31691, 0, 0, 4, 18611, 26971, 30180, 31489, 1, 0, 5931, 14893, 21314, 26301, 29130, 0,
      0, 4, 10485, 20060, 26727, 29964, 2, 0, 4511, 11376, 17124, 22328, 26530, 90, 0, 109, 4550, 13218, 19861, 24578, 6, 0, 2402, 9192, 14384, 19305,
      22990, 75, 0, 4, 5323, 10546, 15982, 20848, 76, 0, 3030, 8069, 12594, 17208, 20711, 3, 0, 4, 4225, 9697, 14319, 18246, 75, 0, 2223, 6369, 10286,
      13595, 18323, 83, 0, 175, 2961, 7374, 11755, 15610, 3, 0, 1367, 6180, 9659, 13156, 15544, 90, 0, 505, 2440, 6344, 10284, 13648, 92, 0, 22323,
      32120, 32586, 32723, 32732, 6, 0, 28677, 28707, 32573, 32736, 32740, 31, 0, 9067, 28461, 31803, 32646, 32732, 90, 0, 4, 23713, 31500, 32628, 32732,
      6, 0, 14440, 27462, 31270, 32400, 32671, 75, 0, 4, 21690, 28829, 31630, 32453, 5, 0, 8061, 20968, 27850, 30659, 31948, 93, 0, 4, 16746, 25908,
      29977, 31832, 5, 0, 5820, 16451, 23783, 28293, 30655, 90, 0, 4, 10996, 20608, 26697, 30042, 5, 0, 4853, 14377, 20953, 25793, 29037, 75, 0, 4,
      10112, 18364, 24708, 28619, 75, 0, 3528, 10929, 17584, 23009, 26629, 78, 0, 5, 8177, 15921, 21527, 25499, 75, 0, 24757, 32619, 32740, 32744, 32748,
      1, 0, 8837, 31099, 32688, 32736, 32740, 78, 0, 19775, 31747, 32667, 32736, 32740, 75, 0, 4, 28933, 32511, 32732, 32736, 0, 0, 17105, 29988, 32352,
      32704, 32732, 75, 0, 5, 26112, 31741, 32633, 32732, 0, 0, 10631, 24891, 30498, 32167, 32638, 93, 0, 4, 20962, 29880, 32217, 32689, 76, 0, 7259,
      19563, 26854, 30459, 32035, 90, 0, 161, 13687, 24042, 29325, 31661, 75, 0, 31243, 32617, 32724, 32736, 32740, 75, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 15771, 29814, 32176, 32618, 32719, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 8991, 20335, 27006, 30538, 31920, 1, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 11004, 16889, 22530, 26291, 28694, 32, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 2048, 4096, 16384, 20480, 28672, 50,
      0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 32375, 32744, 32748, 32752, 32756, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      21853, 32148, 32719, 32736, 32740, 90, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 14100, 28596, 31850, 32559, 32685, 85, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 11320, 25619, 29193, 31576, 32172, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461,
      10923, 16384, 21845, 27307, 0, 0, 17586, 29249, 30954, 31637, 31943, 60, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 6607, 19220, 27249, 31067,
      32015, 15, 0, 4, 12693, 25132, 30060, 31735, 0, 0, 11218, 23056, 28975, 31289, 32045, 5, 0, 4, 16611, 26400, 28905, 30652, 1, 0, 4973, 15646,
      22529, 27020, 30234, 75, 0, 4, 11786, 18820, 25595, 28661, 75, 0, 4994, 11005, 17116, 23193, 25485, 0, 0, 10, 5820, 14233, 19478, 24366, 75, 0,
      1327, 8818, 15358, 18969, 22525, 25, 0, 1517, 5910, 11125, 16349, 21591, 0, 0, 123, 5065, 11340, 15150, 17222, 16, 0, 1786, 5857, 10807, 14291,
      19911, 75, 0, 2928, 7753, 12931, 17083, 20510, 75, 0, 549, 2673, 5713, 7772, 12679, 3, 0, 1125, 4606, 9305, 11931, 14884, 13, 0, 12, 3709, 6058,
      8777, 11932, 85, 0, 19675, 31285, 32524, 32698, 32732, 11, 0, 11455, 26740, 32279, 32717, 32732, 3, 0, 10345, 28211, 31805, 32644, 32732, 3, 0, 4,
      23277, 31209, 32545, 32732, 8, 0, 13559, 26348, 31030, 32344, 32653, 6, 0, 4, 19849, 28463, 31321, 32304, 83, 0, 7549, 20488, 27158, 30433, 31903,
      75, 0, 4, 15187, 24493, 29279, 31267, 0, 0, 4919, 15070, 22336, 27218, 29792, 75, 0, 296, 9560, 18580, 24640, 28571, 75, 0, 4449, 12778, 20939,
      26844, 28917, 5, 0, 4, 8819, 16299, 21272, 25505, 75, 0, 2662, 8971, 15434, 20936, 24242, 77, 0, 5, 7370, 13045, 17765, 21686, 90, 0, 23376, 32614,
      32740, 32744, 32748, 5, 0, 7252, 31056, 32698, 32736, 32740, 78, 0, 18958, 31560, 32655, 32736, 32740, 90, 0, 7, 28722, 32521, 32728, 32732, 76, 0,
      15525, 29433, 32224, 32682, 32732, 90, 0, 5, 25379, 31608, 32598, 32732, 1, 0, 10133, 24671, 30659, 32294, 32704, 75, 0, 194, 19014, 28420, 31496,
      32473, 75, 0, 6037, 17899, 25577, 29484, 31446, 75, 0, 675, 12416, 22211, 28031, 30591, 75, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 20160, 28303, 31010, 31935, 32259, 65, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 6387, 21131, 28651, 31386, 32236, 51,
      0, 4, 14343, 25805, 30386, 31978, 5, 0, 10794, 23651, 28414, 30514, 31623, 26, 0, 4, 18792, 26345, 29842, 31433, 26, 0, 7250, 18857, 23745, 26494,
      29185, 31, 0, 59, 5934, 16720, 25540, 28810, 51, 0, 4853, 13443, 19345, 23384, 26041, 0, 0, 4, 7130, 12348, 18932, 24173, 75, 0, 2667, 9653, 13863,
      18817, 21760, 1, 0, 4, 5477, 10652, 16140, 19594, 1, 0, 2595, 7918, 13026, 17820, 20007, 77, 0, 508, 3110, 7370, 10565, 14704, 2, 0, 1961, 6366,
      9476, 12294, 15249, 90, 0, 753, 2600, 6724, 10877, 14165, 15, 0, 1420, 4356, 6620, 8937, 10997, 90, 0, 120, 1977, 4498, 6986, 9746, 75, 0, 20741,
      31938, 32628, 32728, 32732, 35, 0, 9417, 28087, 32436, 32701, 32732, 3, 0, 12348, 28499, 31976, 32606, 32720, 0, 0, 4, 24379, 31121, 32398, 32684,
      0, 0, 13275, 26774, 30839, 32177, 32535, 16, 0, 4, 21429, 28887, 31453, 32269, 26, 0, 7379, 21206, 27561, 30526, 31713, 1, 0, 703, 12333, 22878,
      28540, 30860, 1, 0, 5216, 15396, 22184, 26885, 29262, 75, 0, 24, 9666, 18359, 24699, 28006, 0, 0, 4332, 12591, 18916, 23721, 26816, 3, 0, 499,
      7000, 14338, 19317, 23450, 0, 0, 3594, 9556, 14336, 19090, 22322, 75, 0, 17, 3572, 9288, 13324, 15737, 0, 0, 24009, 32537, 32740, 32744, 32748, 75,
      0, 10094, 31466, 32706, 32736, 32740, 0, 0, 19318, 31691, 32676, 32736, 32740, 80, 0, 319, 28584, 32312, 32719, 32732, 75, 0, 15897, 29451, 32143,
      32648, 32732, 75, 0, 219, 25102, 31471, 32488, 32732, 75, 0, 10046, 24716, 30457, 32055, 32572, 0, 0, 503, 18762, 28275, 31529, 32438, 75, 0, 5398,
      16028, 23301, 27427, 29942, 76, 0, 497, 11148, 20015, 25561, 28959, 76, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923,
      16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
      5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0, 5461, 10923, 16384, 21845,
      27307, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBasePh => [
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384,
      24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBr => [
      22305, 28743, 30345, 6, 0, 22663, 29948, 31320, 78, 0, 19776, 28658, 30435, 78, 0, 15436, 25313, 28181, 78, 0, 11214, 20671, 24854, 78, 0, 8548,
      16982, 21766, 78, 0, 5729, 11993, 17176, 78, 0, 24190, 30560, 31576, 30, 0, 24366, 30921, 31758, 78, 0, 21555, 29858, 31096, 3, 0, 16661, 26574,
      28953, 78, 0, 11988, 21738, 25479, 93, 0, 8920, 17446, 22214, 93, 0, 5802, 12294, 17499, 78, 0, 29897, 32392, 32630, 30, 0, 27484, 32113, 32486, 3,
      0, 23979, 31279, 32028, 3, 0, 19126, 28997, 30760, 3, 0, 14329, 25240, 28412, 0, 0, 10861, 20773, 25861, 75, 0, 7274, 15044, 21663, 0, 0, 31501,
      32621, 32738, 55, 0, 29651, 32500, 32698, 6, 0, 27204, 32153, 32586, 32, 0, 22529, 30751, 32001, 31, 0, 17048, 27341, 30583, 15, 0, 12558, 24036,
      28617, 6, 0, 9501, 18960, 24998, 13, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBrLf => [
      7943, 14193, 20775, 32, 0, 14297, 22400, 26238, 91, 0, 10557, 18683, 22550, 90, 0, 8289, 16068, 18454, 92, 0, 5258, 10730, 13709, 90, 0, 3933,
      8166, 10680, 90, 0, 2465, 5325, 6625, 90, 0, 10865, 16430, 19691, 6, 0, 14571, 22733, 26106, 15, 0, 14072, 23021, 25971, 75, 0, 11558, 20253,
      23235, 78, 0, 8603, 16200, 19466, 93, 0, 6641, 13086, 16612, 78, 0, 4240, 9043, 11946, 93, 0, 11992, 17977, 23847, 37, 0, 14229, 22329, 26075, 90,
      0, 11443, 20390, 22820, 76, 0, 8397, 16223, 19264, 90, 0, 5827, 11883, 14653, 90, 0, 4416, 9159, 11664, 90, 0, 2812, 6024, 7386, 93, 0, 16755,
      23759, 26700, 5, 0, 17293, 25940, 28518, 93, 0, 15547, 25297, 27304, 93, 0, 12584, 22225, 24378, 93, 0, 9185, 17517, 19977, 93, 0, 7015, 13961,
      16744, 93, 0, 4509, 9609, 11858, 93, 0, 13319, 21082, 26725, 37, 0, 15058, 23563, 27312, 75, 0, 12093, 21552, 24381, 91, 0, 9847, 18914, 21611, 76,
      0, 6984, 14207, 17984, 75, 0, 5580, 11627, 15411, 75, 0, 3907, 8590, 10683, 81, 0, 19858, 26499, 28738, 31, 0, 19608, 28127, 30429, 0, 0, 17478,
      27390, 29446, 0, 0, 14848, 25124, 27561, 0, 0, 11376, 21082, 24410, 75, 0, 9179, 17862, 21918, 90, 0, 6435, 13300, 17660, 75, 0, 13965, 20979,
      26518, 62, 0, 17417, 26343, 29434, 6, 0, 14569, 24464, 27796, 6, 0, 12532, 22823, 25671, 11, 0, 8586, 17291, 21825, 6, 0, 6326, 13118, 17907, 6, 0,
      4106, 9173, 12623, 15, 0, 24175, 29267, 31202, 35, 0, 22491, 30103, 31663, 1, 0, 19961, 29271, 31158, 6, 0, 17023, 27102, 29910, 6, 0, 13897,
      23531, 27451, 1, 0, 11233, 19762, 24691, 7, 0, 7378, 14545, 19934, 7, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBrUv => [
      20014, 26541, 29552, 7, 0, 20674, 27680, 30329, 78, 0, 16228, 24293, 28314, 75, 0, 9580, 16283, 20959, 75, 0, 24442, 29827, 31535, 75, 0, 22490,
      28954, 31256, 93, 0, 17882, 25670, 29377, 93, 0, 10664, 17735, 22437, 75, 0, 26645, 31153, 32251, 78, 0, 23320, 29627, 31652, 90, 0, 18265, 26040,
      29663, 75, 0, 11140, 18504, 23213, 1, 0, 26977, 31598, 32364, 50, 0, 24721, 30575, 32124, 93, 0, 18803, 26659, 30610, 90, 0, 11757, 20385, 25284,
      5, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBaseLfUv => [
      14076, 26464, 29938, 31308, 31828, 6, 0, 7520, 21227, 27766, 30312, 31477, 75, 0, 4377, 13290, 19811, 24220, 27064, 90, 0, 1682, 5139, 8601, 11973,
      15046, 90, 0, 15235, 28605, 31367, 32151, 32451, 6, 0, 10256, 24586, 29775, 31465, 32137, 93, 0, 5918, 15629, 22317, 26602, 29101, 90, 0, 2015,
      5704, 9835, 13705, 17299, 76, 0, 26420, 31955, 32312, 32430, 32526, 75, 0, 16374, 29560, 31531, 32023, 32291, 30, 0, 7197, 15954, 20986, 24934,
      27737, 6, 0, 4820, 9488, 11701, 14065, 16248, 11, 0, 15362, 27650, 30927, 32014, 32397, 6, 0, 9556, 22999, 28733, 31004, 31942, 75, 0, 5238, 14626,
      21567, 26015, 28727, 78, 0, 2196, 6512, 10780, 14847, 18294, 93, 0, 15569, 28727, 31706, 32423, 32650, 0, 0, 11506, 25824, 30517, 31948, 32443, 75,
      0, 6211, 16772, 23701, 27732, 29961, 90, 0, 2461, 7239, 11755, 15869, 19210, 90, 0, 26951, 32136, 32556, 32654, 32696, 75, 0, 17691, 30215, 31944,
      32399, 32550, 75, 0, 9349, 19307, 25385, 29027, 30821, 6, 0, 8528, 15111, 18457, 21676, 23767, 37, 0, 14853, 28192, 31400, 32275, 32557, 1, 0,
      10499, 24975, 30136, 31803, 32399, 75, 0, 5543, 15727, 22759, 27080, 29613, 75, 0, 2214, 6634, 11179, 15534, 19289, 90, 0, 15032, 28602, 31421,
      32234, 32548, 0, 0, 10857, 24883, 29885, 31603, 32255, 0, 0, 5068, 14275, 20979, 25484, 28338, 0, 0, 1825, 5574, 9437, 13284, 16813, 93, 0, 28668,
      32450, 32696, 32736, 32740, 15, 0, 17386, 30911, 32385, 32652, 32732, 90, 0, 9471, 20994, 27290, 30512, 31784, 15, 0, 7211, 13700, 19148, 23635,
      26679, 0, 0, 7986, 24484, 30470, 32123, 32478, 12, 0, 6385, 22268, 29781, 31884, 32479, 6, 0, 4563, 14337, 22377, 27527, 30631, 75, 0, 1768, 5903,
      10730, 16633, 21440, 90, 0, 7554, 22427, 29258, 31475, 32386, 5, 0, 6209, 20694, 28786, 31444, 32330, 90, 0, 4185, 12361, 19887, 25739, 29491, 93,
      0, 1583, 5456, 9702, 15370, 20474, 90, 0, 30183, 32316, 32574, 32639, 32703, 90, 0, 15147, 31729, 32521, 32669, 32719, 35, 0, 5461, 10923, 16384,
      21845, 27307, 0, 0, 5461, 10923, 16384, 21845, 27307, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBaseLfEobUv => [
      28950, 31443, 32009, 32257, 75, 0, 29916, 31919, 32224, 32441, 6, 0, 28902, 30805, 31579, 31816, 2, 0, 6554, 13107, 19661, 26214, 0, 0, 29843,
      32183, 32562, 32675, 75, 0, 29975, 31731, 32100, 32264, 12, 0, 30096, 31949, 32460, 32611, 27, 0, 6554, 13107, 19661, 26214, 0, 0, 30964, 32463,
      32673, 32733, 75, 0, 31731, 32623, 32730, 32740, 1, 0, 30879, 32453, 32716, 32740, 16, 0, 6554, 13107, 19661, 26214, 0, 0, 31345, 32511, 32676,
      32725, 76, 0, 31940, 32413, 32531, 32650, 50, 0, 6554, 13107, 19661, 26214, 0, 0, 6554, 13107, 19661, 26214, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBaseUv => [
      26904, 32102, 32598, 0, 0, 15749, 28898, 31610, 90, 0, 9106, 21329, 26962, 90, 0, 4828, 12923, 18983, 75, 0, 27779, 32406, 32689, 90, 0, 17414,
      30077, 32025, 90, 0, 9228, 22296, 27767, 81, 0, 4564, 12734, 19144, 90, 0, 29238, 32489, 32693, 80, 0, 19819, 30853, 32222, 25, 0, 9314, 19318,
      25346, 6, 0, 3060, 10265, 16088, 5, 0, 26264, 32282, 32667, 75, 0, 16468, 29532, 31912, 78, 0, 8915, 21647, 27531, 0, 0, 4341, 12415, 18782, 75, 0,
      27171, 32473, 32714, 90, 0, 18547, 30679, 32297, 75, 0, 9723, 23037, 28561, 0, 0, 4310, 12399, 18745, 75, 0, 29747, 32607, 32733, 75, 0, 21347,
      31575, 32509, 90, 0, 10548, 22298, 28335, 80, 0, 2124, 9709, 17598, 90, 0, 26928, 32457, 32720, 75, 0, 16472, 30015, 32195, 75, 0, 9599, 22905,
      28625, 75, 0, 4866, 13616, 20435, 75, 0, 27711, 32490, 32726, 75, 0, 16379, 30167, 32197, 75, 0, 9085, 22146, 28034, 1, 0, 3893, 11359, 17565, 75,
      0, 30658, 32684, 32748, 90, 0, 22171, 31876, 32636, 90, 0, 10726, 23535, 29193, 17, 0, 8192, 16384, 24576, 0, 0, 26130, 32392, 32726, 75, 0, 13730,
      29626, 32253, 75, 0, 9442, 23537, 29252, 6, 0, 4255, 13986, 21188, 35, 0, 24285, 32033, 32659, 0, 0, 11954, 28100, 31763, 75, 0, 7399, 19439,
      26435, 5, 0, 4096, 12081, 19339, 77, 0, 30583, 31894, 32331, 90, 0, 18905, 31508, 32138, 25, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBaseEobUv => [
      10923, 21845, 0, 0, 31214, 32437, 93, 0, 31888, 32447, 78, 0, 30612, 32073, 93, 0, 10923, 21845, 0, 0, 31595, 32587, 93, 0, 32266, 32710, 93, 0,
      32287, 32698, 93, 0, 10923, 21845, 0, 0, 32086, 32691, 93, 0, 32538, 32743, 93, 0, 32512, 32730, 93, 0, 10923, 21845, 0, 0, 31987, 32697, 93, 0,
      32662, 32756, 90, 0, 32487, 32698, 60, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBaseBob => [
      9917, 17060, 90, 0, 13841, 21928, 91, 0, 11228, 19107, 90, 0, 11194, 18097, 15, 0, 13829, 21552, 91, 0, 15625, 22723, 1, 0, 10164, 15059, 1, 0,
      11087, 15990, 0, 0, 12184, 18484, 31, 0, 16673, 23002, 75, 0, 19890, 25933, 90, 0, 18355, 25595, 75, 0, 19619, 25865, 0, 0, 22421, 27836, 0, 0,
      22018, 27887, 0, 0, 22395, 27670, 31, 0, 24275, 28656, 31, 0, 22595, 28026, 1, 0, 17507, 24673, 90, 0, 19003, 25281, 90, 0, 18718, 27145, 0, 0,
      22679, 29259, 15, 0, 24245, 30291, 0, 0, 25590, 31051, 0, 0, 26844, 31178, 6, 0, 28524, 31813, 1, 0, 29430, 32097, 1, 0, 20211, 31417, 5, 0, 22000,
      30309, 5, 0, 24619, 32031, 32, 0, 25412, 31853, 32, 0, 26802, 31283, 32, 0, 29204, 32091, 32, 0, 30348, 32633, 32, 0, 31094, 32686, 40, 0, 31665,
      32664, 7, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBrIdtx => [
      10358, 16536, 21006, 15, 0, 10820, 18219, 22881, 91, 0, 10100, 15687, 20193, 75, 0, 10388, 15552, 19869, 75, 0, 7467, 14671, 18379, 90, 0, 5068,
      8607, 12235, 15, 0, 3545, 6569, 9269, 93, 0, 10846, 17226, 21443, 0, 0, 13398, 20355, 24290, 15, 0, 11910, 18796, 23075, 1, 0, 12559, 18882, 23077,
      76, 0, 8733, 17495, 21561, 90, 0, 4080, 7646, 11249, 5, 0, 3404, 6120, 8842, 75, 0, 7328, 12456, 16707, 91, 0, 8772, 14457, 18914, 2, 0, 8195,
      13709, 17968, 2, 0, 10966, 15804, 19497, 7, 0, 5374, 13909, 17992, 7, 0, 2314, 4570, 7480, 31, 0, 1645, 3387, 5133, 76, 0, 11825, 18784, 22974, 0,
      0, 10844, 17662, 22290, 0, 0, 10616, 16959, 21303, 90, 0, 11817, 17622, 21664, 90, 0, 8267, 15623, 19902, 90, 0, 5350, 9801, 14462, 5, 0, 3443,
      6585, 9559, 75, 0, 13939, 20762, 24451, 31, 0, 16243, 23219, 26714, 31, 0, 15074, 22210, 25984, 6, 0, 16107, 22725, 26296, 6, 0, 10893, 20273,
      24826, 6, 0, 5645, 10671, 15100, 30, 0, 4335, 8679, 12492, 31, 0, 14250, 21163, 24941, 37, 0, 17217, 23934, 27433, 32, 0, 17090, 23993, 27574, 37,
      0, 19725, 25425, 28697, 37, 0, 12700, 23765, 28251, 37, 0, 6542, 11855, 17108, 37, 0, 5101, 10468, 15443, 37, 0, 15586, 23809, 28480, 31, 0, 13137,
      22338, 27776, 26, 0, 12960, 20989, 27007, 1, 0, 14487, 22004, 26872, 1, 0, 8977, 19506, 25832, 1, 0, 6689, 13456, 20960, 7, 0, 3660, 8043, 13467,
      0, 0, 19250, 25820, 29038, 31, 0, 20479, 27597, 30639, 31, 0, 19284, 26800, 30037, 26, 0, 19120, 26676, 30033, 31, 0, 14799, 24819, 29256, 31, 0,
      10041, 18099, 24102, 31, 0, 6659, 13728, 19983, 31, 0, 18981, 24347, 27397, 32, 0, 22083, 28198, 30532, 32, 0, 21589, 28346, 30716, 32, 0, 22576,
      28726, 31113, 32, 0, 17332, 27607, 30702, 37, 0, 10788, 18280, 24206, 32, 0, 7269, 15134, 21954, 62, 0, 32317, 32467, 32618, 62, 0, 8192, 16384,
      24576, 0, 0, 26624, 28672, 30720, 50, 0, 32099, 32322, 32545, 50, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0,
      31284, 32482, 32636, 62, 0, 31915, 32524, 32727, 62, 0, 32202, 32681, 32724, 60, 0, 32241, 32717, 32748, 60, 0, 30064, 32611, 32737, 62, 0, 29352,
      32394, 32715, 62, 0, 21876, 31279, 32303, 60, 0, 32083, 32670, 32719, 60, 0, 32154, 32631, 32700, 60, 0, 31950, 32686, 32727, 60, 0, 32416, 32734,
      32748, 60, 0, 31835, 32703, 32746, 62, 0, 30941, 32582, 32737, 60, 0, 28688, 32549, 32724, 60, 0,
  ];

  private static ReadOnlySpan<ushort> _CoeffBaseIdtx => [
      28343, 29890, 30977, 93, 0, 20601, 26193, 28764, 93, 0, 19490, 23791, 27048, 75, 0, 16423, 19493, 22007, 78, 0, 12176, 17688, 21070, 1, 0, 11254,
      15066, 18960, 1, 0, 7135, 9594, 11748, 1, 0, 30897, 31794, 32178, 93, 0, 20986, 28222, 30421, 15, 0, 18659, 24176, 27934, 0, 0, 15633, 18666,
      21224, 3, 0, 9693, 15878, 20636, 1, 0, 10083, 14089, 18515, 6, 0, 6265, 8352, 10523, 1, 0, 32379, 32564, 32633, 75, 0, 22177, 29474, 30765, 1, 0,
      18538, 23452, 26801, 1, 0, 14706, 16590, 18239, 75, 0, 6954, 12300, 15663, 7, 0, 5210, 7282, 11087, 6, 0, 2614, 3781, 4955, 75, 0, 28035, 30893,
      31756, 78, 0, 18097, 26957, 29476, 75, 0, 15075, 22557, 26893, 0, 0, 11632, 16975, 20254, 0, 0, 5659, 12007, 16445, 0, 0, 3855, 7854, 12411, 1, 0,
      2360, 4192, 5868, 0, 0, 31009, 32323, 32574, 78, 0, 21342, 29678, 31451, 78, 0, 16940, 25075, 29268, 0, 0, 12426, 17800, 21533, 0, 0, 6079, 13099,
      18572, 1, 0, 4249, 8763, 13561, 6, 0, 2473, 4631, 6923, 5, 0, 32079, 32614, 32706, 75, 0, 22634, 30655, 31942, 0, 0, 16704, 25079, 29917, 31, 0,
      12795, 17039, 20729, 6, 0, 5362, 11212, 18340, 37, 0, 3513, 6916, 12694, 31, 0, 1883, 3540, 5856, 6, 0, 29171, 31341, 32069, 3, 0, 19097, 27499,
      29866, 75, 0, 16660, 23539, 28386, 0, 0, 13020, 18986, 22564, 5, 0, 6762, 13469, 18997, 31, 0, 5230, 9452, 15176, 32, 0, 3282, 5921, 7884, 31, 0,
      31506, 32472, 32667, 75, 0, 20403, 29740, 31743, 3, 0, 14938, 24923, 30084, 0, 0, 10891, 19070, 24198, 30, 0, 4812, 12877, 20442, 31, 0, 3269,
      8035, 14577, 31, 0, 2373, 5157, 8269, 31, 0, 32371, 32695, 32745, 75, 0, 21598, 31049, 32391, 0, 0, 14515, 26494, 31233, 31, 0, 11239, 19165,
      24574, 31, 0, 4137, 12390, 21147, 32, 0, 2658, 7002, 14001, 31, 0, 2391, 5537, 8704, 26, 0, 31026, 32443, 32748, 25, 0, 22538, 31251, 32718, 5, 0,
      22228, 26294, 32627, 0, 0, 20903, 23313, 25862, 38, 0, 11627, 16067, 32345, 25, 0, 8192, 16384, 24576, 0, 0, 8192, 16384, 24576, 0, 0, 31817,
      32581, 32735, 25, 0, 19499, 31019, 32650, 0, 0, 13910, 24210, 32424, 31, 0, 12714, 20186, 29593, 62, 0, 4822, 12648, 29509, 32, 0, 2380, 7451,
      16774, 75, 0, 3072, 10791, 15675, 50, 0, 32485, 32734, 32748, 75, 0, 19059, 32009, 32725, 0, 0, 9309, 28748, 32484, 32, 0, 5722, 17292, 29536, 62,
      0, 2186, 8637, 26136, 57, 0, 1951, 5879, 15659, 33, 0, 2166, 5695, 11591, 36, 0,
  ];

  private static ReadOnlySpan<ushort> _IdtxSign => [
      15560, 93, 0, 24775, 93, 0, 7540, 93, 0, 27844, 0, 0, 3545, 75, 0, 28880, 82, 0, 4886, 80, 0, 32178, 6, 0, 1204, 75, 0, 14810, 3, 0, 26650, 75, 0,
      5063, 90, 0, 29212, 15, 0, 1994, 78, 0, 29106, 90, 0, 3267, 90, 0, 32118, 0, 0, 537, 93, 0, 11533, 31, 0, 28709, 76, 0, 2095, 90, 0, 31598, 90, 0,
      331, 93, 0, 31760, 91, 0, 319, 78, 0, 32511, 78, 0, 60, 43, 0, 17010, 0, 0, 25832, 0, 0, 7718, 3, 0, 29537, 1, 0, 8925, 31, 0, 30595, 75, 0, 4677,
      90, 0, 32471, 90, 0, 3023, 1, 0, 17528, 25, 0, 27808, 0, 0, 6222, 0, 0, 29747, 1, 0, 2848, 31, 0, 31635, 75, 0, 2513, 75, 0, 32514, 75, 0, 474, 18,
      0, 19157, 31, 0, 30551, 31, 0, 2788, 31, 0, 30752, 37, 0, 701, 26, 0, 32565, 15, 0, 359, 8, 0, 32515, 87, 0, 223, 37, 0, 20565, 0, 0, 28478, 25, 0,
      8011, 15, 0, 31569, 56, 0, 9937, 31, 0, 32166, 78, 0, 4360, 83, 0, 32715, 38, 0, 2253, 43, 0, 21616, 26, 0, 29474, 25, 0, 8169, 25, 0, 31873, 56,
      0, 6252, 31, 0, 32360, 18, 0, 2458, 0, 0, 32719, 52, 0, 682, 68, 0, 22816, 31, 0, 30531, 26, 0, 5700, 31, 0, 31507, 62, 0, 1539, 62, 0, 32572, 26,
      0, 1015, 32, 0, 32694, 35, 0, 412, 37, 0, 18478, 31, 0, 30410, 26, 0, 3274, 16, 0, 16384, 0, 0, 16384, 0, 0, 32138, 0, 0, 697, 50, 0, 16384, 0, 0,
      16384, 0, 0, 24519, 32, 0, 32572, 26, 0, 653, 13, 0, 32404, 50, 0, 16384, 0, 0, 32753, 83, 0, 78, 86, 0, 32612, 50, 0, 16384, 0, 0, 27765, 62, 0,
      32723, 78, 0, 368, 31, 0, 32138, 50, 0, 2521, 50, 0, 32764, 35, 0, 22, 53, 0, 32577, 50, 0, 16384, 0, 0,
  ];
}
