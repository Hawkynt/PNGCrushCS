using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {

  /// <summary>5.18.1, General frame header syntax.</summary>
  private void _FrameHeader(bool isFirst) {
    if (isFirst) {
      this._seenFrameHeader = 1;
      this._frameSymbolCount = 0;
      var startBitPos = this._GetPosition();
      this._FrameHeaderInfo();
      this._numFrameHeaderBits = this._GetPosition() - startBitPos;
      this._firstPictureInTU = 0;
      if (this._isBridge) {
        this._numTiles = this._tileCols * this._tileRows;
        this._tgStart = 0;
        this._tgEnd = this._numTiles - 1;
        this._TileGroupPayload(0);
      } else if (this._showExistingFrame || this._tipFrameMode == TipFrameAsOutput || this._bruInactive) {
        this._DecodeFrameWrapup();
        this._seenFrameHeader = 0;
      } else {
        this._tileNum = 0;
      }
    } else {
      this._FrameHeaderCopy();
    }
  }

  /// <summary>5.18.1, General frame header syntax.</summary>
  private void _FrameHeaderCopy() {
    for (var i = 0; i < this._numFrameHeaderBits; ++i) {
      this._headerBit[i] = (this._reader.ReadFlag() ? 1 : 0);
    }
  }

  /// <summary>5.18.2, Frame header info syntax.</summary>
  private void _FrameHeaderInfo() {
    var explicitRefFrameMap = false;
    var refIdx = 0;
    var keyFrame = this._obuType == ObuClosedLoopKey || this._obuType == ObuOpenLoopKey;
    this._isRegular = (this._obuType == ObuOpenLoopKey || this._obuType == ObuRegularTileGroup || this._obuType == ObuRegularTip || this._obuType == ObuRegularSef || this._obuType == ObuSwitch || this._obuType == ObuRasFrame || this._obuType == ObuBridgeFrame);
    for (var i = 0; i < NumCustomQms; ++i) {
      this._qmSeen[i] = 0;
    }
    var startCVS = this._obuType == ObuClosedLoopKey && this._firstPictureInTU != 0;
    if (startCVS) {
      this._olkEncountered = 0;
      for (var i = 0; i < MaxNumMlayers; ++i) {
        this._olkRefresh[i] = 0;
      }
      this._FlushImplicitOutputFrames(false);
    }
    if (this._olkEncountered != 0 && this._isRegular && this._firstPictureInTU != 0) {
      this._FlushImplicitOutputFrames(true);
      this._olkEncountered = 0;
      var allowedFrames = 0;
      for (var i = 0; i < MaxNumMlayers; ++i) {
        allowedFrames |= this._olkRefresh[i];
        this._olkRefresh[i] = 0;
      }
      for (var i = 0; i < NumRefFrames; ++i) {
        if ((allowedFrames & (1 << i)) == 0 && this._refLongTermId[i] == -1) {
          this._refValid[i] = 0;
        }
      }
    }
    this._isBridge = this._obuType == ObuBridgeFrame;
    if (this._isBridge) {
      this._curMfhId = 0;
    } else {
      this._curMfhId = this._reader.ReadUvlc();
    }
    if (this._curMfhId == 0) {
      this._seqHeaderIdInFrameHeader = this._reader.ReadUvlc();
      this._LoadSequenceHeader(this._seqHeaderIdInFrameHeader);
      this._mfhDeblockingFilterUpdate[this._curMfhId] = 0;
    } else {
      this._LoadSequenceHeader(this._mfhSeqHeaderId[this._curMfhId]);
    }
    if (keyFrame) {
      if (this._seqLcrId != 0) {
        this._ActivateLayerConfigurationRecord(this._seqLcrId);
      }
    }
    if (this._curMfhId == 0 || !(this._mfhFrameSizePresentFlag[this._curMfhId] != 0)) {
      this._mfhFrameWidthMinus1[this._curMfhId] = this._maxFrameWidthMinus1;
      this._mfhFrameHeightMinus1[this._curMfhId] = this._maxFrameHeightMinus1;
    }
    if (keyFrame && this._firstPictureInTU != 0) {
      this._ResetQm();
    }
    if (this._isBridge) {
      var n = CeilLog2(this._numRefFrames);
      this._bridgeFrameRefIdx = this._reader.ReadBits(n);
    }
    var allFrames = (1 << this._numRefFrames) - 1;
    this._useBru = false;
    this._bruInactive = false;
    if (this._singlePictureHeaderFlag) {
      this._showExistingFrame = false;
      this._frameType = KeyFrame;
      this._frameIsIntra = true;
      this._immediateOutputFrame = true;
      this._implicitOutputFrame = false;
    } else {
      this._showExistingFrame = this._IsSef();
      if (this._showExistingFrame) {
        var n = CeilLog2(this._numRefFrames);
        this._frameToShowMapIdx = this._reader.ReadBits(n);
        this._deriveSefOrderHint = this._reader.ReadFlag();
        if (!this._deriveSefOrderHint) {
          this._sefOrderHint = this._reader.ReadBits(this._orderHintBits);
          this._orderHintLsbs = this._sefOrderHint;
          this._orderHint = this._GetDispOrderHint();
        } else {
          this._orderHint = this._refOrderHint[this._frameToShowMapIdx];
        }
        if (this._isRegular && this._olkEncountered != 0 && !(this._firstPictureInTU != 0)) {
          this._olkTUOrderHint = this._deriveSefOrderHint ? this._refOrderHint[this._frameToShowMapIdx] : this._orderHint;
        }
        this._refreshFrameFlags = 0;
        this._frameType = this._refFrameType[this._frameToShowMapIdx];
        this._immediateOutputFrame = true;
        this._FilmGrainConfig();
        if (this._deriveSefOrderHint) {
          this._SaveGrainParams(this._frameToShowMapIdx);
        }
        this._tipFrameMode = TipFrameDisabled;
        return;
      }
      if (this._isBridge) {
        this._frameType = InterFrame;
      } else if (this._obuType == ObuSwitch || this._obuType == ObuRasFrame) {
        this._restrictedPredictionSwitch = this._reader.ReadFlag();
        this._frameType = SwitchFrame;
      } else if (this._IsTipFrame()) {
        this._frameType = InterFrame;
      } else if (this._obuType == ObuClosedLoopKey || this._obuType == ObuOpenLoopKey) {
        this._frameType = KeyFrame;
      } else {
        this._frameIsInter = this._reader.ReadFlag();
        this._frameType = this._frameIsInter ? InterFrame : IntraOnlyFrame;
      }
      this._longTermId = -1;
      if (this._frameType == KeyFrame) {
        this._longTermIdPlus1 = this._reader.ReadBits(this._longTermFrameIdBits);
        this._longTermId = this._longTermIdPlus1 - 1;
      }
      this._numKeyRefFrames = 0;
      if ((this._obuType == ObuRasFrame || this._obuType == ObuOpenLoopKey) && this._longTermFrameIdBits != 0) {
        this._numKeyRefFrames = this._reader.ReadBits(3);
        for (var i = 0; i < this._numKeyRefFrames; ++i) {
          this._codedRefLongTermId[i] = this._reader.ReadBits(this._longTermFrameIdBits);
        }
      }
      if (this._frameType == SwitchFrame && this._restrictedPredictionSwitch) {
        for (var i = 0; i < NumRefFrames; ++i) {
          if (this._mLayerPresenceMap[this._refMLayerId[i]][this._obuMlayerId] != 0) {
            if (this._IsFrameEligibleForOutput(i)) {
              this._OutputFrameBuffers(i);
            }
            this._refOrderHint[i] = RestrictedOh;
          }
        }
      }
      if (this._obuType == ObuRasFrame || (this._obuType == ObuSwitch && this._restrictedPredictionSwitch)) {
        this._ResetQm();
      }
      this._frameIsIntra = (this._frameType == IntraOnlyFrame || this._frameType == KeyFrame);
      if (this._isBridge || this._obuType == ObuOpenLoopKey) {
        this._immediateOutputFrame = false;
      } else {
        this._immediateOutputFrame = this._reader.ReadFlag();
      }
      if (this._isBridge || this._immediateOutputFrame || this._monotonicOutputOrderFlag) {
        this._implicitOutputFrame = false;
      } else {
        this._implicitOutputFrame = this._reader.ReadFlag();
      }
    }
    if (this._use256x256Superblock) {
      this._sbSize = this._frameIsIntra ? Block128x128 : Block256x256;
    } else if (this._use128x128Superblock) {
      this._sbSize = Block128x128;
    } else {
      this._sbSize = Block64x64;
    }
    if (this._frameType == KeyFrame && this._immediateOutputFrame) {
      for (var i = 0; i < RefsPerFrame; ++i) {
        this._orderHints[i] = 0;
      }
    }
    this._disableCrossFrameCdfInit = false;
    if (this._isBridge) {
      this._primaryRefFrame = PrimaryRefNone;
      this._orderHintLsbs = this._refOrderHintLsbs[this._bridgeFrameRefIdx];
      this._orderHint = this._refOrderHint[this._bridgeFrameRefIdx];
    } else {
      if (this._frameType == SwitchFrame) {
        this._frameSizeOverrideFlag = true;
      } else if (this._singlePictureHeaderFlag) {
        this._frameSizeOverrideFlag = false;
      } else {
        this._frameSizeOverrideFlag = this._reader.ReadFlag();
      }
      this._codedOrderHint = this._reader.ReadBits(this._orderHintBits);
      this._orderHintLsbs = this._codedOrderHint;
      this._orderHint = this._GetDispOrderHint();
      if (this._frameIsIntra || this._frameType == SwitchFrame) {
        this._primaryRefFrame = PrimaryRefNone;
      } else {
        this._signalPrimaryRefFrame = this._reader.ReadFlag();
        if (!this._IsTipFrame()) {
          this._disableCrossFrameCdfInit = this._reader.ReadFlag();
        }
        if (this._signalPrimaryRefFrame) {
          this._primaryRefFrame = this._reader.ReadBits(3);
        } else {
          this._primaryRefFrame = PrimaryRefChoose;
        }
      }
    }
    this._frameMvPrecision = MvPrecisionOnePel;
    this._mvPrecision = this._frameMvPrecision;
    this._allowHighPrecisionMv = false;
    this._useRefFrameMvs = false;
    this._allowIntrabc = false;
    this._allowGlobalIntrabc = false;
    this._allowLocalIntrabc = false;
    this._allowHighPrecisionMv = false;
    this._allowDfSubPu = false;
    if (this._isBridge) {
      this._bridgeFrameOverwriteFlag = this._reader.ReadFlag();
    }
    if (this._frameType == KeyFrame) {
      if (this._obuType == ObuClosedLoopKey && this._maxMlayerId == 0) {
        this._refreshFrameFlags = allFrames;
      } else if (this._enableShortRefreshFrameFlags) {
        var n = CeilLog2(this._numRefFrames);
        this._frameToRefresh = this._reader.ReadBits(n);
        this._refreshFrameFlags = 1 << this._frameToRefresh;
      } else {
        this._refreshFrameFlags = this._reader.ReadBits(this._numRefFrames);
      }
      if (this._obuType == ObuClosedLoopKey && this._firstPictureInTU != 0) {
        for (var i = 0; i < this._numRefFrames; ++i) {
          this._refValid[i] = 0;
        }
      }
      if (this._obuType == ObuClosedLoopKey) {
        this._olkEncountered = 0;
        for (var i = 0; i < MaxNumMlayers; ++i) {
          this._olkRefresh[i] = 0;
        }
      }
      if (this._obuType == ObuOpenLoopKey) {
        this._olkEncountered = 1;
        this._olkRefresh[this._obuMlayerId] = this._refreshFrameFlags;
        if (this._implicitOutputFrame) {
          this._olkTUOrderHint = this._orderHint;
        }
      }
    } else if (this._isBridge && !this._bridgeFrameOverwriteFlag) {
      this._refreshFrameFlags = 1 << this._bridgeFrameRefIdx;
    } else if (this._obuType == ObuRasFrame && this._maxMlayerId == 0) {
      this._refreshFrameFlags = 0;
      for (var i = 0; i < this._numRefFrames; ++i) {
        if (!(this._refValid[i] != 0) || !(this._LongTermIdInUse(this._refLongTermId[i]) != 0)) {
          this._refreshFrameFlags |= (1 << i);
        }
      }
    } else if (this._frameType == SwitchFrame) {
      this._refreshFrameFlags = this._reader.ReadBits(this._numRefFrames);
    } else if (this._enableShortRefreshFrameFlags && this._frameType != SwitchFrame && this._frameType != KeyFrame) {
      this._hasRefreshFrameFlags = this._reader.ReadFlag();
      if (this._hasRefreshFrameFlags) {
        var n = CeilLog2(this._numRefFrames);
        this._frameToRefresh = this._reader.ReadBits(n);
        this._refreshFrameFlags = 1 << this._frameToRefresh;
      } else {
        this._refreshFrameFlags = 0;
      }
    } else {
      this._refreshFrameFlags = this._reader.ReadBits(this._numRefFrames);
    }
    this._allowedFrames = -1;
    if (this._isRegular && this._olkEncountered != 0 && !(this._firstPictureInTU != 0)) {
      this._allowedFrames = 0;
      for (var i = 0; i < MaxNumMlayers; ++i) {
        this._allowedFrames |= this._olkRefresh[i];
      }
      this._olkRefresh[this._obuMlayerId] |= this._refreshFrameFlags;
      if (this._immediateOutputFrame || this._implicitOutputFrame) {
        this._olkTUOrderHint = this._orderHint;
      }
    }
    if (this._frameIsIntra) {
      this._FrameSize();
      this._ScreenContentParams();
      this._IntrabcParams();
      this._numTotalRefs = 0;
      this._tipFrameMode = TipFrameDisabled;
    } else {
      if (this._frameType == SwitchFrame || this._isBridge) {
        explicitRefFrameMap = true;
      } else if (this._explicitRefFrameMap) {
        this._frameExplicitRefFrameMap = this._reader.ReadFlag();
        explicitRefFrameMap = this._frameExplicitRefFrameMap;
      } else {
        explicitRefFrameMap = false;
      }
      if (this._isBridge) {
        this._numTotalRefs = 1;
      } else if (explicitRefFrameMap) {
        this._codedNumTotalRefs = this._reader.ReadBits(3);
        this._numTotalRefs = this._codedNumTotalRefs;
      } else {
        this._GetRefFrames(0);
      }
      for (var i = 0; i < this._numTotalRefs; ++i) {
        if (this._isBridge) {
          this._refFrameIdx[i] = this._bridgeFrameRefIdx;
        } else if (explicitRefFrameMap) {
          var n = CeilLog2(this._numRefFrames);
          this._refFrameIdx[i] = this._reader.ReadBits(n);
        }
      }
      if (this._isBridge) {
        this._FrameSizeWithBridge();
      } else if (this._frameSizeOverrideFlag && this._frameType != SwitchFrame) {
        this._FrameSizeWithRefs();
      } else {
        this._FrameSize();
      }
      if (!explicitRefFrameMap) {
        this._GetRefFrames(1);
      }
      this._numSameRefCompound = Math.Min(this._codedNumSameRefCompound, this._numTotalRefs);
      if (this._enableBru && this._frameType == InterFrame && !this._IsTipFrame() && !this._isBridge) {
        this._useBru = this._reader.ReadFlag();
        if (this._useBru) {
          var n = CeilLog2(this._numTotalRefs);
          this._bruRef = this._reader.ReadBits(n);
          this._bruInactive = this._reader.ReadFlag();
        }
      }
      if (explicitRefFrameMap) {
        for (var i = 0; i < this._numTotalRefs; ++i) {
          this._scoresDistance[i] = this._GetRelativeDist(this._orderHint, this._refOrderHint[this._refFrameIdx[i]]);
        }
      }
      this._GetPastFutureCurRefLists();
      if (this._frameType == SwitchFrame || !this._enableRefFrameMvs || this._isBridge || this._bruInactive) {
        this._useRefFrameMvs = false;
      } else {
        this._useRefFrameMvs = this._reader.ReadFlag();
      }
      if (this._useRefFrameMvs && this._numTotalRefs > 1 && this._sbSize != Block64x64) {
        this._tmvpSampleStepMinus1 = this._reader.ReadFlag();
        this._projStep = (this._tmvpSampleStepMinus1 ? 1 : 0) + 1;
      } else {
        this._projStep = 1;
      }
      for (var i = 0; i < this._numTotalRefs; ++i) {
        this._frameDistance[i] = this._GetRelativeDist(this._orderHint, this._refOrderHint[this._refFrameIdx[i]]);
        if (this._refOrderHint[this._refFrameIdx[i]] == RestrictedOh) {
          this._frameDistance[i] = -this._frameDistance[i];
        }
      }
      for (var i = 0; i < this._numTotalRefs; ++i) {
        var refFrame = i;
        var hint = this._refOrderHint[this._refFrameIdx[i]];
        this._orderHints[refFrame] = hint;
      }
      if (this._enableTip && (this._useRefFrameMvs && this._numTotalRefs >= 2) && !this._bruInactive) {
        this._tipInterpFilter = EighttapSharp;
        this._tipGlobalMv[0] = 0;
        this._tipGlobalMv[1] = 0;
        if (this._enableTipOutput && this._IsTipFrame()) {
          this._tipFrameMode = TipFrameAsOutput;
        } else {
          this._codedTipFrameMode = this._reader.ReadFlag();
          this._tipFrameMode = (this._codedTipFrameMode ? 1 : 0);
        }
        this._FrameOpflRefineType();
        if (this._tipFrameMode != TipFrameDisabled && this._enableTipHoleFill) {
          this._allowTipHoleFill = this._reader.ReadFlag();
        } else {
          this._allowTipHoleFill = false;
        }
        var usesEqualWeight = this._enableTipRefinemv && this._numFutureRefs > 0 && this._numPastRefs > 0 && (this._opflRefineType != RefineNone || this._enableRefinemv);
        if (this._tipFrameMode == TipFrameDisabled || usesEqualWeight) {
          this._tipGlobalWtdIndex = 0;
        } else {
          this._tipGlobalWtdIndex = this._reader.ReadBits(3);
        }
        if (this._tipFrameMode == TipFrameAsOutput) {
          this._tipMvZero = this._reader.ReadFlag();
          if (!this._tipMvZero) {
            this._tipMvRow = this._reader.ReadBits(4);
            this._tipMvCol = this._reader.ReadBits(4);
            if (this._tipMvRow != 0) {
              this._tipMvRowSign = this._reader.ReadFlag();
              this._tipGlobalMv[0] = this._tipMvRowSign ? -this._tipMvRow : this._tipMvRow;
            }
            if (this._tipMvCol != 0) {
              this._tipMvColSign = this._reader.ReadFlag();
              this._tipGlobalMv[1] = this._tipMvColSign ? -this._tipMvCol : this._tipMvCol;
            }
          }
          this._tipSharp = this._reader.ReadFlag();
          if (this._tipSharp) {
            this._tipInterpFilter = EighttapSharp;
          } else {
            this._tipRegular = this._reader.ReadFlag();
            this._tipInterpFilter = this._tipRegular ? Eighttap : EighttapSmooth;
          }
        }
      } else {
        this._tipFrameMode = TipFrameDisabled;
        if (!this._bruInactive && !this._isBridge) {
          this._FrameOpflRefineType();
        }
      }
      if (this._tipFrameMode != TipFrameAsOutput && !this._bruInactive && !this._isBridge) {
        this._ScreenContentParams();
        this._IntrabcParams();
        this._maxDrlBitsMinus1 = this._seqMaxDrlBitsMinus1;
        if (this._allowFrameMaxDrlBits) {
          this._changeDrl = this._reader.ReadFlag();
          if (this._changeDrl) {
            var n = MaxRefMvStackSize - 2;
            this._maxDrlBitsMinus1 = this._reader.ReadNonSymmetric(n);
            if (this._maxDrlBitsMinus1 >= this._seqMaxDrlBitsMinus1) {
              this._maxDrlBitsMinus1 += 1;
            }
          }
        }
        if (this._forceIntegerMv != 0) {
          this._frameMvPrecision = MvPrecisionOnePel;
          this._usePerBlockMvPrecision = false;
        } else {
          this._useQtrPrecisionMv = this._reader.ReadFlag();
          if (this._useQtrPrecisionMv) {
            this._frameMvPrecision = MvPrecisionQuarterPel;
          } else {
            this._allowHighPrecisionMv = this._reader.ReadFlag();
            this._frameMvPrecision = this._allowHighPrecisionMv ? MvPrecisionEighthPel : MvPrecisionHalfPel;
          }
          this._usePerBlockMvPrecision = this._enableFlexMvres;
        }
        this._mvPrecision = this._frameMvPrecision;
        this._ReadInterpolationFilter();
        for (var mode = Interintra; mode < MotionModes; ++mode) {
          if (!this._seqFrameMotionModesPresentFlag) {
            this._frameEnabledMotionModes[mode] = this._seqEnabledMotionModes[mode];
          } else if (this._seqEnabledMotionModes[mode] != 0) {
            this._frameEnabledMotionModes[mode] = (this._reader.ReadFlag() ? 1 : 0);
          } else {
            this._frameEnabledMotionModes[mode] = 0;
          }
        }
      }
    }
    if (this._tipFrameMode == TipFrameAsOutput) {
      if (this._enableTipExplicitQp) {
        this._QuantizationParams();
      }
      if (this._enableDfSubPu) {
        this._allowDfSubPu = this._reader.ReadFlag();
      }
      if (this._allowDfSubPu) {
        this._applyDeblockingFilterTip = this._reader.ReadFlag();
      } else {
        this._applyDeblockingFilterTip = false;
      }
    }
    if (this._tipFrameMode == TipFrameAsOutput || this._bruInactive || this._isBridge) {
      for (var i = 0; i < 3; ++i) {
        this._frameFiltersOn[i] = 0;
      }
      if (this._bruInactive || this._isBridge) {
        if (this._isBridge) {
          this._TileInfo();
          refIdx = this._bridgeFrameRefIdx;
        } else {
          refIdx = this._refFrameIdx[this._bruRef];
        }
        this._baseQIdx = this._refBaseQIdx[refIdx];
        this._deltaQUAc = this._refDeltaQUAc[refIdx];
        this._deltaQVAc = this._refDeltaQVAc[refIdx];
        this._SetPrimaryRefFrameAndCtx(0);
      } else if (this._applyDeblockingFilterTip) {
        this._TileInfo();
      }
      this._FilmGrainConfig();
      if (this._bruInactive || this._isBridge) {
        this._SetPrimaryRefFrameAndCtx(1);
      }
      for (var row = 0; row < this._miRows; ++row) {
        for (var col = 0; col < this._miCols; ++col) {
          this._segmentIds[row][col] = 0;
        }
      }
      for (var reference = 0; reference < RefsPerFrame; ++reference) {
        for (var i = 0; i < 6; ++i) {
          this._gmParams[reference][i] = DefaultWarpParams[i];
        }
      }
    } else {
      this._disableCdfUpdate = this._reader.ReadFlag();
    }
    if (this._bruInactive || this._isBridge) {
      this._applyDeblockingFilter[0] = 0;
      this._applyDeblockingFilter[1] = 0;
      this._cdefFrameEnable = false;
      for (var plane = 0; plane < this._numPlanes; ++plane) {
        this._ccsoPlanes[plane] = 0;
      }
      this._frameRestorationType[0] = RestoreNone;
      this._frameRestorationType[1] = RestoreNone;
      this._frameRestorationType[2] = RestoreNone;
      this._gdfFrameEnable = false;
      this._segmentationEnabled = false;
      for (var i = 0; i < MaxSegments; ++i) {
        for (var j = 0; j < SegLvlMax; ++j) {
          this._featureEnabled[i][j] = 0;
          this._featureData[i][j] = 0;
        }
      }
      if (this._primaryRefFrame == PrimaryRefNone || this._disableCrossFrameCdfInit) {
        this._InitCoeffCdfs();
      }
      return;
    }
    if (this._useRefFrameMvs) {
      this._hasBothRefs = this._closestFuture != None && this._closestPast != None;
      this._MotionFieldEstimation();
      if (this._tipFrameMode == TipFrameAsOutput) {
        if (!this._enableTipExplicitQp) {
          var slot0 = this._refFrameIdx[this._closestPast];
          var slot1 = this._refFrameIdx[this._closestFuture];
          this._baseQIdx = Round2(this._refBaseQIdx[slot0] + this._refBaseQIdx[slot1], 1);
          this._deltaQUAc = Round2(this._refDeltaQUAc[slot0] + this._refDeltaQUAc[slot1], 1);
          this._deltaQVAc = Round2(this._refDeltaQVAc[slot0] + this._refDeltaQVAc[slot1], 1);
        }
        this._SetPrimaryRefFrameAndCtx(1);
        for (var i = 0; i < MaxSegments; ++i) {
          for (var j = 0; j < SegLvlMax; ++j) {
            this._featureData[i][j] = 0;
            this._featureEnabled[i][j] = 0;
          }
        }
        for (var row = 0; row < this._miRows; ++row) {
          for (var col = 0; col < this._miCols; ++col) {
            this._prevSegmentIds[row][col] = 0;
          }
        }
        for (var plane = 0; plane < 3; ++plane) {
          this._ccsoPlanes[plane] = 0;
        }
        if (this._primaryRefFrame == PrimaryRefNone || this._disableCrossFrameCdfInit) {
          this._InitCoeffCdfs();
        }
      }
      if (this._tipFrameMode == TipFrameDisabled) {
        this._FillTplMvsSampleGap();
      }
    }
    if (this._tipFrameMode != TipFrameDisabled) {
      this._SetupTipMotionField();
    }
    if (this._tipFrameMode == TipFrameAsOutput) {
      return;
    }
    this._TileInfo();
    this._QuantizationParams();
    this._SetPrimaryRefFrameAndCtx(1);
    this._SegmentationParams();
    this._SetupQmParams();
    this._DeltaQParams();
    if (this._primaryRefFrame == PrimaryRefNone || this._disableCrossFrameCdfInit) {
      this._InitCoeffCdfs();
    }
    if (this._derivedPrimaryRefFrame != PrimaryRefNone) {
      this._LoadPreviousSegmentIds();
    }
    this._codedLossless = 1;
    this._hasLosslessSegment = 0;
    for (var segmentId = 0; segmentId < this._maxSegments; ++segmentId) {
      var qindex = this._GetQindex(1, segmentId);
      this._losslessArray[segmentId] = (qindex == 0 && !this._deltaQPresent && this._deltaQYDc + this._baseYDcDeltaQ <= 0 && this._deltaQUDc + this._baseUVDcDeltaQ <= 0 && this._deltaQVDc + this._baseUVDcDeltaQ <= 0 && this._deltaQUAc + this._baseUVAcDeltaQ <= 0 && this._deltaQVAc + this._baseUVAcDeltaQ <= 0 ? 1 : 0);
      if (this._losslessArray[segmentId] != 0) {
        this._hasLosslessSegment = 1;
      } else {
        this._codedLossless = 0;
      }
      if (this._usingQmatrix) {
        if (this._losslessArray[segmentId] != 0) {
          this._segQMLevel[0][segmentId] = 15;
          this._segQMLevel[1][segmentId] = 15;
          this._segQMLevel[2][segmentId] = 15;
        } else {
          var qmNum = this._picQmNumMinus1 + 1;
          var qmIndexBits = CeilLog2(qmNum);
          this._qmIndex = this._reader.ReadBits(qmIndexBits);
          this._segQMLevel[0][segmentId] = this._qmY[this._qmIndex];
          this._segQMLevel[1][segmentId] = this._qmU[this._qmIndex];
          this._segQMLevel[2][segmentId] = this._qmV[this._qmIndex];
        }
      }
    }
    if (this._codedLossless != 0) {
      this._allowTcq = false;
    } else if (this._chooseTcqPerFrame) {
      this._allowTcq = this._reader.ReadFlag();
    } else {
      this._allowTcq = this._enableTcq;
    }
    if (this._codedLossless != 0 || !this._enableParityHiding || this._allowTcq) {
      this._allowParityHiding = false;
    } else {
      this._allowParityHiding = this._reader.ReadFlag();
    }
    this._DeblockingFilterParams();
    this._GdfParams();
    this._CdefParams();
    this._LrParams();
    this._CcsoParams();
    this._ReadTxMode();
    this._FrameReferenceMode();
    this._SkipModeParams();
    if (!this._frameIsIntra && this._enableBawp) {
      this._allowBawp = this._reader.ReadFlag();
    } else {
      this._allowBawp = false;
    }
    if (!this._frameIsIntra && this._frameEnabledMotionModes[Deltawarp] != 0) {
      this._allowWarpmvMode = this._reader.ReadFlag();
    } else {
      this._allowWarpmvMode = false;
    }
    this._reducedTxSet = this._reader.ReadBits(2);
    this._GlobalMotionParams();
    this._FilmGrainConfig();
  }

  /// <summary>5.18.2, Frame header info syntax.</summary>
  private void _ResetQm() {
    var needsReset = false;
    for (var level = 0; level < 15; ++level) {
      if (this._obuType == ObuSwitch || this._obuType == ObuRasFrame) {
        needsReset = this._qmMLayerId[level] == -1 || this._mLayerPresenceMap[this._qmMLayerId[level]][this._obuMlayerId] != 0;
      } else {
        needsReset = true;
      }
      if (!(this._qmProtected[level] != 0) && needsReset) {
        this._qmDataPresent[level] = 0;
        this._qmNumPlanes[level] = this._numPlanes;
        this._qmMLayerId[level] = -1;
        this._qmTLayerId[level] = -1;
      }
    }
  }

  /// <summary>5.18.2, Frame header info syntax.</summary>
  private int _GetDispOrderHint() {
    if (this._obuType == ObuClosedLoopKey || (!this._IsSef() && this._frameType == SwitchFrame && this._restrictedPredictionSwitch)) {
      return this._orderHintLsbs;
    }
    var maxDisp = this._GetMaxDispOrderHint(1);
    var dispOrderHint = this._orderHintLsbs;
    var offset = maxDisp - ((1 << this._orderHintBits) >> 1) - this._orderHintLsbs;
    if (offset >= 0) {
      dispOrderHint += ((offset >> this._orderHintBits) + 1) << this._orderHintBits;
    }
    return dispOrderHint;
  }

  /// <summary>5.18.2, Frame header info syntax.</summary>
  private int _GetMaxDispOrderHint(int onlyShowable) {
    var maxDisp = 0;
    for (var i = 0; i < this._numRefFrames; ++i) {
      if (this._refValid[i] != 0 && this._tLayerDependencyMap[this._obuMlayerId][this._obuTlayerId][this._refTLayerId[i]] != 0 && this._mLayerDependencyMap[this._obuMlayerId][this._refMLayerId[i]] != 0 && (!(onlyShowable != 0) || this._refImplicitOutputFrame[i] != 0 || this._refImmediateOutputFrame[i] != 0)) {
        maxDisp = Math.Max(maxDisp, this._refOrderHint[i]);
      }
    }
    return maxDisp;
  }

  /// <summary>5.18.2, Frame header info syntax.</summary>
  private void _SetPrimaryRefFrameAndCtx(int loadCdfs) {
    var derivedSecondaryRefFrame = 0;
    (this._derivedPrimaryRefFrame, derivedSecondaryRefFrame) = this._ChoosePrimarySecondaryRefFrame();
    if (this._primaryRefFrame == PrimaryRefChoose) {
      this._primaryRefFrame = this._derivedPrimaryRefFrame;
    }
    if (this._derivedPrimaryRefFrame == PrimaryRefNone || this._primaryRefFrame == PrimaryRefNone) {
      this._primaryRefFrame = PrimaryRefNone;
      this._derivedPrimaryRefFrame = PrimaryRefNone;
      this._disableCrossFrameCdfInit = true;
    }
    if (!(loadCdfs != 0)) {
      return;
    }
    if (this._primaryRefFrame == PrimaryRefNone || this._disableCrossFrameCdfInit) {
      this._InitNonCoeffCdfs();
    } else {
      this._LoadCdfs(this._refFrameIdx[this._primaryRefFrame]);
      if (this._tipFrameMode != TipFrameAsOutput) {
        var blendFrame = (this._primaryRefFrame == this._derivedPrimaryRefFrame) ? derivedSecondaryRefFrame : this._derivedPrimaryRefFrame;
        if (this._enableAvgCdf && !this._avgCdfType && blendFrame != PrimaryRefNone && !this._bruInactive) {
          this._BlendCdfs(this._refFrameIdx[blendFrame]);
        }
      }
    }
    if (this._derivedPrimaryRefFrame == PrimaryRefNone) {
      this._SetupPastIndependence();
    } else {
      this._LoadPrevious();
    }
  }

  /// <summary>5.18.2, Frame header info syntax.</summary>
  private (int, int) _ChoosePrimarySecondaryRefFrame() {
    if (this._frameIsIntra || this._frameType == SwitchFrame) {
      return (PrimaryRefNone, PrimaryRefNone);
    }
    var primary = PrimaryRefNone;
    var primaryQpDiff = 512;
    var secondary = PrimaryRefNone;
    var secondaryQpDiff = 512;
    var primaryD = 0;
    var secondaryD = 0;
    var primaryRatio = 0;
    var secondaryRatio = 0;
    for (var i = 0; i < this._numTotalRefs; ++i) {
      var idx = this._refFrameIdx[i];
      if (this._refFrameType[idx] == InterFrame && this._FirstSlotWithRef(idx) != 0 && this._refOrderHint[idx] != RestrictedOh) {
        var q = this._refBaseQIdx[idx];
        var d = this._refOrderHint[idx];
        var dRatio = FloorLog2(this._refFrameWidth[idx] * this._refFrameHeight[idx]);
        var qpDiff = Math.Abs(q - this._baseQIdx);
        if ((qpDiff < primaryQpDiff) || (qpDiff == primaryQpDiff && this._IsRefBetter(d, primaryD, dRatio, primaryRatio) != 0)) {
          secondary = primary;
          secondaryQpDiff = primaryQpDiff;
          secondaryD = primaryD;
          secondaryRatio = primaryRatio;
          primary = i;
          primaryQpDiff = qpDiff;
          primaryD = d;
          primaryRatio = dRatio;
        } else if ((qpDiff < secondaryQpDiff) || (qpDiff == secondaryQpDiff && this._IsRefBetter(d, secondaryD, dRatio, secondaryRatio) != 0)) {
          secondary = i;
          secondaryQpDiff = qpDiff;
          secondaryD = d;
          secondaryRatio = dRatio;
        }
      }
    }
    if (this._signalPrimaryRefFrame) {
      if (this._primaryRefFrame == PrimaryRefNone) {
        primary = PrimaryRefNone;
        secondary = PrimaryRefNone;
      } else if (this._primaryRefFrame != primary) {
        if (secondary == PrimaryRefNone || secondary == this._primaryRefFrame) {
          secondary = primary;
        }
        primary = this._primaryRefFrame;
      }
    }
    return (primary, secondary);
  }

  /// <summary>5.18.2, Frame header info syntax.</summary>
  private int _IsRefBetter(int refDisp, int bestDisp, int refRatio, int bestRatio) {
    var d0 = Math.Abs(this._GetRelativeDist(this._orderHint, refDisp)) - (refRatio << 1);
    var d1 = Math.Abs(this._GetRelativeDist(this._orderHint, bestDisp)) - (bestRatio << 1);
    if (d0 < d1) {
      return 1;
    }
    if (d0 == d1 && this._GetRelativeDist(refDisp, bestDisp) > 0) {
      return 1;
    }
    return 0;
  }

  /// <summary>5.18.2, Frame header info syntax.</summary>
  private int _LongTermIdInUse(int longTermId) {
    for (var j = 0; j < this._numKeyRefFrames; ++j) {
      if (longTermId == this._codedRefLongTermId[j]) {
        return 1;
      }
    }
    return 0;
  }

  /// <summary>5.18.3.1, Get relative distance function.</summary>
  private int _GetRelativeDist(int a, int b) {
    if (a == RestrictedOh && b == RestrictedOh) {
      return 0;
    } else if (a == RestrictedOh) {
      return 127;
    } else if (b == RestrictedOh) {
      return -127;
    } else {
      return Clip3(-127, 127, a - b);
    }
  }

  /// <summary>5.18.3.2, Frame optical flow refine type syntax.</summary>
  private void _FrameOpflRefineType() {
    if (this._tipFrameMode == TipFrameAsOutput) {
      this._opflRefineType = (!this._enableTipRefinemv || this._enableOpflRefine == RefineNone) ? RefineNone : RefineAll;
    } else if (this._enableOpflRefine == RefineAuto) {
      this._opflRefineType = (this._reader.ReadFlag() ? 1 : 0);
      if (this._opflRefineType != RefineSwitchable) {
        this._opflRefineAll = this._reader.ReadFlag();
        this._opflRefineType = this._opflRefineAll ? RefineAll : RefineNone;
      }
    } else {
      this._opflRefineType = this._enableOpflRefine;
    }
  }

  /// <summary>5.18.3.3, Screen content params syntax.</summary>
  private void _ScreenContentParams() {
    if (this._seqForceScreenContentTools == SelectScreenContentTools) {
      this._allowScreenContentTools = (this._reader.ReadFlag() ? 1 : 0);
    } else {
      this._allowScreenContentTools = this._seqForceScreenContentTools;
    }
    if (this._allowScreenContentTools != 0) {
      if (this._seqForceIntegerMv == SelectIntegerMv) {
        this._forceIntegerMv = (this._reader.ReadFlag() ? 1 : 0);
      } else {
        this._forceIntegerMv = this._seqForceIntegerMv;
      }
    } else {
      this._forceIntegerMv = 0;
    }
  }

  /// <summary>5.18.3.4, Intra block copy params syntax.</summary>
  private void _IntrabcParams() {
    this._allowIntrabc = this._reader.ReadFlag();
    if (this._allowIntrabc) {
      if (this._frameIsIntra) {
        this._allowGlobalIntrabc = this._reader.ReadFlag();
        if (this._allowGlobalIntrabc) {
          this._allowLocalIntrabc = this._reader.ReadFlag();
        } else {
          this._allowLocalIntrabc = true;
        }
      } else {
        this._allowGlobalIntrabc = false;
        this._allowLocalIntrabc = true;
      }
      this._maxBvpDrlBitsMinus1 = this._seqMaxBvpDrlBitsMinus1;
      if (this._allowFrameMaxBvpDrlBits) {
        this._changeBvpDrl = this._reader.ReadFlag();
        if (this._changeBvpDrl) {
          this._maxBvpDrlBitsMinus1 = this._reader.ReadNonSymmetric(2);
          if (this._maxBvpDrlBitsMinus1 >= this._seqMaxBvpDrlBitsMinus1) {
            this._maxBvpDrlBitsMinus1 += 1;
          }
        }
      }
    }
  }

  /// <summary>5.18.4.1, Frame size syntax.</summary>
  private void _FrameSize() {
    if (this._frameSizeOverrideFlag) {
      var n = this._frameWidthBitsMinus1 + 1;
      this._frameWidthMinus1 = this._reader.ReadBits(n);
      n = this._frameHeightBitsMinus1 + 1;
      this._frameHeightMinus1 = this._reader.ReadBits(n);
      this._frameWidth = this._frameWidthMinus1 + 1;
      this._frameHeight = this._frameHeightMinus1 + 1;
    } else {
      this._frameWidth = this._mfhFrameWidthMinus1[this._curMfhId] + 1;
      this._frameHeight = this._mfhFrameHeightMinus1[this._curMfhId] + 1;
    }
    this._ComputeImageSize();
  }

  /// <summary>5.18.4.2, Frame size with bridge syntax.</summary>
  private void _FrameSizeWithBridge() {
    var n = this._frameWidthBitsMinus1 + 1;
    this._bridgeFrameWidthMinus1 = this._reader.ReadBits(n);
    n = this._frameHeightBitsMinus1 + 1;
    this._bridgeFrameHeightMinus1 = this._reader.ReadBits(n);
    this._frameWidth = Math.Min(this._refFrameWidth[this._bridgeFrameRefIdx], this._bridgeFrameWidthMinus1 + 1);
    this._frameHeight = Math.Min(this._refFrameHeight[this._bridgeFrameRefIdx], this._bridgeFrameHeightMinus1 + 1);
    this._ComputeImageSize();
  }

  /// <summary>5.18.4.3, Frame size with refs syntax.</summary>
  private void _FrameSizeWithRefs() {
    for (var i = 0; i < this._numTotalRefs; ++i) {
      this._foundRef = this._reader.ReadFlag();
      if (this._foundRef) {
        this._frameWidth = this._refFrameWidth[this._refFrameIdx[i]];
        this._frameHeight = this._refFrameHeight[this._refFrameIdx[i]];
        break;
      }
    }
    if (this._numTotalRefs == 0 || !this._foundRef) {
      this._FrameSize();
    } else {
      this._ComputeImageSize();
    }
  }

  /// <summary>5.18.4.4, Compute image size function.</summary>
  private void _ComputeImageSize() {
    this._miCols = 2 * ((this._frameWidth + 7) >> 3);
    this._miRows = 2 * ((this._frameHeight + 7) >> 3);
    var maxFrameWidth = this._maxFrameWidthMinus1 + 1;
    var maxFrameHeight = this._maxFrameHeightMinus1 + 1;
    this._cropLeft = (this._seqCroppingWinLeftOffset * this._frameWidth) / maxFrameWidth;
    var cropRight = this._frameWidth - ((this._seqCroppingWinRightOffset * this._frameWidth) / maxFrameWidth);
    this._cropTop = (this._seqCroppingWinTopOffset * this._frameHeight) / maxFrameHeight;
    var cropBottom = this._frameHeight - ((this._seqCroppingWinBottomOffset * this._frameHeight) / maxFrameHeight);
    this._cropWidth = cropRight - this._cropLeft;
    this._cropHeight = cropBottom - this._cropTop;
    this._OnFrameSize();
  }

  /// <summary>5.18.5.1, Interpolation filter syntax.</summary>
  private void _ReadInterpolationFilter() {
    this._isFilterSwitchable = this._reader.ReadFlag();
    if (this._isFilterSwitchable) {
      this._interpolationFilter = Switchable;
    } else {
      this._interpolationFilter = this._reader.ReadBits(2);
    }
  }

  /// <summary>5.18.5.2, Deblocking filter params syntax.</summary>
  private void _DeblockingFilterParams() {
    if (this._codedLossless != 0) {
      this._applyDeblockingFilter[0] = 0;
      this._applyDeblockingFilter[1] = 0;
      return;
    }
    if (this._enableDfSubPu && this._frameType == InterFrame) {
      this._allowDfSubPu = this._reader.ReadFlag();
    } else {
      this._allowDfSubPu = false;
    }
    if (this._mfhDeblockingFilterUpdate[this._curMfhId] != 0) {
      this._applyDeblockingFilter[0] = this._mfhApplyDeblockingFilter[this._curMfhId][0];
      this._applyDeblockingFilter[1] = this._mfhApplyDeblockingFilter[this._curMfhId][1];
      this._applyDeblockingFilter[2] = 0;
      this._applyDeblockingFilter[3] = 0;
      if (this._numPlanes > 1) {
        if (this._applyDeblockingFilter[0] != 0 || this._applyDeblockingFilter[1] != 0) {
          this._applyDeblockingFilter[2] = this._mfhApplyDeblockingFilter[this._curMfhId][2];
          this._applyDeblockingFilter[3] = this._mfhApplyDeblockingFilter[this._curMfhId][3];
        }
      }
    } else {
      this._applyDeblockingFilter[0] = (this._reader.ReadFlag() ? 1 : 0);
      this._applyDeblockingFilter[1] = (this._reader.ReadFlag() ? 1 : 0);
      this._applyDeblockingFilter[2] = 0;
      this._applyDeblockingFilter[3] = 0;
      if (this._numPlanes > 1) {
        if (this._applyDeblockingFilter[0] != 0 || this._applyDeblockingFilter[1] != 0) {
          this._applyDeblockingFilter[2] = (this._reader.ReadFlag() ? 1 : 0);
          this._applyDeblockingFilter[3] = (this._reader.ReadFlag() ? 1 : 0);
        }
      }
    }
    for (var i = 0; i < 4; ++i) {
      if (this._applyDeblockingFilter[i] != 0) {
        this._dfDeltaQPresent[i] = (this._reader.ReadFlag() ? 1 : 0);
        if (this._dfDeltaQPresent[i] != 0) {
          var dfParBits = this._dfParBitsMinus2 + 2;
          this._codedDfDeltaQ[i] = this._reader.ReadBits(dfParBits);
          this._dfDeltaQ[i] = this._codedDfDeltaQ[i] - (1 << (dfParBits - 1));
        } else {
          this._dfDeltaQ[i] = (i == 1) ? this._dfDeltaQ[0] : 0;
        }
      } else {
        this._dfDeltaQ[i] = 0;
      }
    }
  }

  /// <summary>5.18.6.1, Quantization params syntax.</summary>
  private void _QuantizationParams() {
    var n = this._bitDepth == 8 ? 8 : 9;
    this._baseQIdx = this._reader.ReadBits(n);
    this._deltaQYDc = 0;
    this._deltaQUDc = 0;
    this._deltaQUAc = 0;
    this._deltaQVDc = 0;
    this._deltaQVAc = 0;
    if (this._tipFrameMode != TipFrameAsOutput && this._yDcDeltaQEnabled) {
      this._deltaQYDc = this._ReadDeltaQ();
    }
    if (this._numPlanes > 1 && (this._uvAcDeltaQEnabled || (this._tipFrameMode != TipFrameAsOutput && this._uvDcDeltaQEnabled))) {
      if (this._separateUvDeltaQ) {
        this._diffUvDelta = this._reader.ReadFlag();
      } else {
        this._diffUvDelta = false;
      }
      if (this._tipFrameMode != TipFrameAsOutput && this._uvDcDeltaQEnabled) {
        this._deltaQUDc = this._ReadDeltaQ();
      }
      if (this._uvAcDeltaQEnabled) {
        this._deltaQUAc = this._ReadDeltaQ();
      }
      if (this._equalAcDcQ) {
        this._deltaQUDc = this._deltaQUAc;
      }
      if (this._diffUvDelta) {
        if (this._tipFrameMode != TipFrameAsOutput && this._uvDcDeltaQEnabled) {
          this._deltaQVDc = this._ReadDeltaQ();
        }
        if (this._uvAcDeltaQEnabled) {
          this._deltaQVAc = this._ReadDeltaQ();
        }
        if (this._equalAcDcQ) {
          this._deltaQVDc = this._deltaQVAc;
        }
      } else {
        this._deltaQVDc = this._deltaQUDc;
        this._deltaQVAc = this._deltaQUAc;
      }
    }
  }

  /// <summary>5.18.6.2, Setup QM params syntax.</summary>
  private void _SetupQmParams() {
    this._usingQmatrix = this._reader.ReadFlag();
    if (this._usingQmatrix) {
      if (this._segmentationEnabled) {
        this._picQmNumMinus1 = this._reader.ReadBits(2);
      } else {
        this._picQmNumMinus1 = 0;
      }
      var qmNum = this._picQmNumMinus1 + 1;
      for (var i = 0; i < qmNum; ++i) {
        this._qmY[i] = this._reader.ReadBits(4);
        if (this._numPlanes > 1) {
          this._qmUvSameAsY = this._reader.ReadFlag();
          if (this._qmUvSameAsY) {
            this._qmU[i] = this._qmY[i];
            this._qmV[i] = this._qmY[i];
          } else {
            this._qmU[i] = this._reader.ReadBits(4);
            if (!this._separateUvDeltaQ) {
              this._qmV[i] = this._qmU[i];
            } else {
              this._qmV[i] = this._reader.ReadBits(4);
            }
          }
        }
      }
    }
  }

  /// <summary>5.18.6.3, Delta quantizer syntax.</summary>
  private int _ReadDeltaQ() {
    this._deltaCoded = this._reader.ReadFlag();
    if (this._deltaCoded) {
      this._deltaQ = this._reader.ReadSigned(7);
    } else {
      this._deltaQ = 0;
    }
    return this._deltaQ;
  }

  /// <summary>5.18.7.1, Segmentation params syntax.</summary>
  private void _SegmentationParams() {
    var haveSegParams = false;
    var allowChange = false;
    var mfhId = 0;
    this._segmentationEnabled = this._reader.ReadFlag();
    if (this._segmentationEnabled) {
      if (this._curMfhId > 0 && this._mfhSegInfoPresentFlag[this._curMfhId] != 0) {
        haveSegParams = this._mfhExtSegFlag[this._curMfhId] == (this._enableExtSeg ? 1 : 0);
        allowChange = haveSegParams && this._mfhAllowSegInfoChange[this._curMfhId] != 0;
        mfhId = this._curMfhId;
      } else if (this._seqSegInfoPresentFlag) {
        haveSegParams = true;
        allowChange = this._seqAllowSegInfoChange;
        mfhId = 0;
      } else {
        haveSegParams = false;
        allowChange = false;
      }
      if (allowChange) {
        this._reuseSegInfo = this._reader.ReadFlag();
      } else {
        this._reuseSegInfo = haveSegParams;
      }
      if (this._reuseSegInfo) {
        for (var i = 0; i < MaxSegments; ++i) {
          for (var j = 0; j < SegLvlMax; ++j) {
            if (mfhId == 0) {
              this._featureData[i][j] = this._seqFeatureData[i][j];
              this._featureEnabled[i][j] = this._seqFeatureEnabled[i][j];
            } else {
              this._featureData[i][j] = this._mfhFeatureData[mfhId][i][j];
              this._featureEnabled[i][j] = this._mfhFeatureEnabled[mfhId][i][j];
            }
          }
        }
      } else {
        var result1 = this._SegInfo(this._maxSegments);
        Copy(result1.Item1, this._featureEnabled);
        Copy(result1.Item2, this._featureData);
      }
      if (this._derivedPrimaryRefFrame == PrimaryRefNone) {
        this._segmentationUpdateMap = true;
        this._segmentationTemporalUpdate = false;
      } else {
        this._segmentationUpdateMap = this._reader.ReadFlag();
        if (this._segmentationUpdateMap && this._frameType != SwitchFrame) {
          this._segmentationTemporalUpdate = this._reader.ReadFlag();
        } else {
          this._segmentationTemporalUpdate = false;
        }
      }
    } else {
      for (var i = 0; i < MaxSegments; ++i) {
        for (var j = 0; j < SegLvlMax; ++j) {
          this._featureEnabled[i][j] = 0;
          this._featureData[i][j] = 0;
        }
      }
    }
    this._segIdPreSkip = 0;
    this._lastActiveSegId = 0;
    for (var i = 0; i < this._maxSegments; ++i) {
      for (var j = 0; j < SegLvlMax; ++j) {
        if (this._featureEnabled[i][j] != 0) {
          this._lastActiveSegId = i;
          if (j >= SegLvlSkip) {
            this._segIdPreSkip = 1;
          }
        }
      }
    }
  }

  /// <summary>5.18.7.2, Tile info syntax.</summary>
  private void _TileInfo() {
    var haveTileParams = false;
    var sbShift2 = 0;
    var uniformSpacing = false;
    var sb4x4 = Num4x4BlocksWide[this._sbSize];
    var sbShift = MiWidthLog2[this._sbSize];
    var sbCols = (this._miCols + sb4x4 - 1) >> sbShift;
    var sbRows = (this._miRows + sb4x4 - 1) >> sbShift;
    if (this._isBridge) {
      haveTileParams = false;
    } else {
      haveTileParams = this._seqTileInfoPresentFlag;
    }
    if (haveTileParams && (this._seqUniformTileSpacingFlag ? (this._UniformEligible(this._seqTileRowsLog2, sbRows) && this._UniformEligible(this._seqTileColsLog2, sbCols)) : (this._seqSbCols == sbCols && this._seqSbRows == sbRows))) {
      if (this._allowTileInfoChange) {
        this._reuseTileInfo = this._reader.ReadFlag();
      } else {
        this._reuseTileInfo = true;
      }
    } else {
      this._reuseTileInfo = false;
    }
    var seqSbSize = this._GetSeqSbSize();
    if (this._reuseTileInfo) {
      var result1 = this._ReuseTileParams(this._seqUniformTileSpacingFlag, this._seqSbRowStarts, this._seqTileRows, this._seqTileRowsLog2, this._seqSbColStarts, this._seqTileCols, this._seqTileColsLog2, seqSbSize, this._sbSize);
      Copy(result1.Item1, this._tileInfoSbRowStarts);
      this._tileRows = result1.Item2;
      this._tileRowsLog2 = result1.Item3;
      Copy(result1.Item4, this._tileInfoSbColStarts);
      this._tileCols = result1.Item5;
      this._tileColsLog2 = result1.Item6;
      sbShift2 = result1.Item7;
    } else {
      var result2 = this._TileParams(this._frameWidth, this._frameHeight, seqSbSize, this._sbSize, this._isBridge);
      Copy(result2.Item1, this._tileInfoSbRowStarts);
      sbRows = result2.Item2;
      this._tileRows = result2.Item3;
      this._tileRowsLog2 = result2.Item4;
      Copy(result2.Item5, this._tileInfoSbColStarts);
      sbCols = result2.Item6;
      this._tileCols = result2.Item7;
      this._tileColsLog2 = result2.Item8;
      uniformSpacing = result2.Item9;
      sbShift2 = result2.Item10;
    }
    for (var i = 0; i < this._tileCols; ++i) {
      this._miColStarts[i] = this._tileInfoSbColStarts[i] << sbShift2;
    }
    for (var i = 0; i < this._tileRows; ++i) {
      this._miRowStarts[i] = this._tileInfoSbRowStarts[i] << sbShift2;
    }
    this._miColStarts[this._tileCols] = this._miCols;
    this._miRowStarts[this._tileRows] = this._miRows;
    if ((this._tileCols > 1 || this._tileRows > 1) && !this._isBridge && this._tipFrameMode != TipFrameAsOutput) {
      if (!this._enableAvgCdf || !this._avgCdfType) {
        var n = this._tileRowsLog2 + this._tileColsLog2;
        this._contextUpdateTileId = this._reader.ReadBits(n);
      }
      this._tileSizeBytesMinus1 = this._reader.ReadBits(2);
      this._tileSizeBytes = this._tileSizeBytesMinus1 + 1;
    } else {
      this._contextUpdateTileId = 0;
    }
  }

  /// <summary>5.18.7.2, Tile info syntax.</summary>
  private bool _UniformEligible(int tileLog2, int sbNum) {
    var tileNum = 1 << tileLog2;
    var tileWidth = (sbNum + tileNum - 1) >> tileLog2;
    var lastTileWidth = sbNum - (tileNum - 1) * tileWidth;
    return tileWidth >= 1 && lastTileWidth >= 1;
  }

  /// <summary>5.18.7.3, Tile params syntax.</summary>
  private (int[], int, int, int, int[], int, int, int, bool, int) _TileParams(int frameWidth, int frameHeight, int uniformSbSize, int sbSize, bool isBridge) {
    var maxTileWidthSb = 0;
    var maxTileAreaSb = 0;
    var tileColsLog2 = 0;
    var tileCols = 0;
    var tileRowsLog2 = 0;
    var tileRows = 0;
    var i = 0;
    var miCols = 2 * ((frameWidth + 7) >> 3);
    var miRows = 2 * ((frameHeight + 7) >> 3);
    var sb4x4 = Num4x4BlocksWide[sbSize];
    var sbShift = MiWidthLog2[sbSize];
    var sbCols = (miCols + sb4x4 - 1) >> sbShift;
    var sbRows = (miRows + sb4x4 - 1) >> sbShift;
    if (this._seqLevelIdx != 31) {
      maxTileWidthSb = (TileWidthScalingFactor[(this._seqTier ? 1 : 0)][this._seqLevelIdx] * MaxTileWidth) >> (sbShift + 4);
      maxTileAreaSb = (TileAreaScalingFactor[(this._seqTier ? 1 : 0)][this._seqLevelIdx] * MaxTileArea) >> (2 * (sbShift + 2) + 2);
    } else {
      maxTileWidthSb = sbCols;
      maxTileAreaSb = sbCols * sbRows;
    }
    var minLog2TileCols = this._TileLog2(maxTileWidthSb, sbCols);
    var maxLog2TileCols = this._TileLog2(1, Math.Min(sbCols, MaxTileCols));
    var maxLog2TileRows = this._TileLog2(1, Math.Min(sbRows, MaxTileRows));
    var minLog2Tiles = Math.Max(minLog2TileCols, this._TileLog2(maxTileAreaSb, sbRows * sbCols));
    if (isBridge) {
      this._uniformTileSpacingFlag = true;
    } else {
      this._uniformTileSpacingFlag = this._reader.ReadFlag();
    }
    if (this._uniformTileSpacingFlag) {
      sbShift = MiWidthLog2[uniformSbSize];
      tileColsLog2 = minLog2TileCols;
      if (!isBridge) {
        while (tileColsLog2 < maxLog2TileCols) {
          this._incrementTileColsLog2 = this._reader.ReadFlag();
          if (this._incrementTileColsLog2) {
            tileColsLog2 += 1;
          } else {
            break;
          }
        }
      }
      var result1 = this._UniformSpacing(tileColsLog2, miCols, uniformSbSize);
      Copy(result1.Item1, this._tileParamsSbColStarts);
      tileCols = result1.Item2;
      tileColsLog2 = this._TileLog2(1, tileCols);
      var minLog2TileRows = Math.Max(minLog2Tiles - tileColsLog2, 0);
      tileRowsLog2 = minLog2TileRows;
      if (!isBridge) {
        while (tileRowsLog2 < maxLog2TileRows) {
          this._incrementTileRowsLog2 = this._reader.ReadFlag();
          if (this._incrementTileRowsLog2) {
            ++tileRowsLog2;
          } else {
            break;
          }
        }
      }
      var result2 = this._UniformSpacing(tileRowsLog2, miRows, uniformSbSize);
      Copy(result2.Item1, this._tileParamsSbRowStarts);
      tileRows = result2.Item2;
    } else {
      var widestTileSb = 1;
      var startSb = 0;
      for (i = 0; startSb < sbCols; ++i) {
        this._tileParamsSbColStarts[i] = startSb;
        var n = Math.Min(sbCols - startSb, maxTileWidthSb);
        this._widthInSbsMinus1 = this._reader.ReadNonSymmetric(n);
        var sizeSb = this._widthInSbsMinus1 + 1;
        widestTileSb = Math.Max(sizeSb, widestTileSb);
        startSb += sizeSb;
      }
      tileCols = i;
      tileColsLog2 = this._TileLog2(1, tileCols);
      if (minLog2Tiles > 0) {
        maxTileAreaSb = (sbRows * sbCols) >> (minLog2Tiles + 1);
      } else {
        maxTileAreaSb = sbRows * sbCols;
      }
      var maxTileHeightSb = Math.Max(maxTileAreaSb / widestTileSb, 1);
      startSb = 0;
      for (i = 0; startSb < sbRows; ++i) {
        this._tileParamsSbRowStarts[i] = startSb;
        var maxHeight = Math.Min(sbRows - startSb, maxTileHeightSb);
        this._heightInSbsMinus1 = this._reader.ReadNonSymmetric(maxHeight);
        var sizeSb = this._heightInSbsMinus1 + 1;
        startSb = startSb + sizeSb;
      }
      tileRows = i;
    }
    tileRowsLog2 = this._TileLog2(1, tileRows);
    return (this._tileParamsSbRowStarts, sbRows, tileRows, tileRowsLog2, this._tileParamsSbColStarts, sbCols, tileCols, tileColsLog2, this._uniformTileSpacingFlag, sbShift);
  }

  /// <summary>5.18.7.4, Reuse tile params function.</summary>
  private (int[], int, int, int[], int, int, int) _ReuseTileParams(bool uniformSpacing, int[] sbRowStarts, int tileRows, int tileRowsLog2, int[] sbColStarts, int tileCols, int tileColsLog2, int seqSbSize, int sbSize) {
    int[] unifSbColStarts = null!;
    int[] unifSbRowStarts = null!;
    if (uniformSpacing) {
      var sbShift = MiWidthLog2[seqSbSize];
      var result1 = this._UniformSpacing(tileColsLog2, this._miCols, seqSbSize);
      unifSbColStarts = (int[])result1.Item1.Clone();
      tileCols = result1.Item2;
      var result2 = this._UniformSpacing(tileRowsLog2, this._miRows, seqSbSize);
      unifSbRowStarts = (int[])result2.Item1.Clone();
      tileRows = result2.Item2;
      tileColsLog2 = this._TileLog2(1, tileCols);
      tileRowsLog2 = this._TileLog2(1, tileRows);
      return (unifSbRowStarts, tileRows, tileRowsLog2, unifSbColStarts, tileCols, tileColsLog2, sbShift);
    } else {
      var sbShift = MiWidthLog2[sbSize];
      tileColsLog2 = this._TileLog2(1, tileCols);
      tileRowsLog2 = this._TileLog2(1, tileRows);
      return (sbRowStarts, tileRows, tileRowsLog2, sbColStarts, tileCols, tileColsLog2, sbShift);
    }
  }

  /// <summary>5.18.7.5, Uniform spacing function.</summary>
  private (int[], int) _UniformSpacing(int tileLog2, int mis, int sbSize) {
    var extraSbs = 0;
    var i = 0;
    var sb4x4 = Num4x4BlocksWide[sbSize];
    var sbShift = MiWidthLog2[sbSize];
    var sbs = (mis + sb4x4 - 1) >> sbShift;
    var fullSbs = mis >> sbShift;
    var tileSb = fullSbs >> tileLog2;
    if (tileSb == 0) {
      extraSbs = sbs;
    } else {
      extraSbs = fullSbs - (tileSb << tileLog2);
    }
    var startSb = 0;
    for (i = 0; i < (1 << tileLog2) && startSb < sbs; ++i) {
      this._uniformSpacingSbStarts[i] = startSb;
      startSb += tileSb;
      if (i < extraSbs) {
        startSb += 1;
      }
    }
    return (this._uniformSpacingSbStarts, i);
  }

  /// <summary>5.18.7.6, Get sequence superblock size function.</summary>
  private int _GetSeqSbSize() {
    if (this._use256x256Superblock) {
      return Block256x256;
    } else if (this._use128x128Superblock) {
      return Block128x128;
    } else {
      return Block64x64;
    }
  }

  /// <summary>5.18.7.7, Tile size calculation function.</summary>
  private int _TileLog2(int blkSize, int target) {
    var k = 0;
    for (k = 0; (blkSize << k) < target; ++k) {
    }
    return k;
  }

  /// <summary>5.18.7.8, Quantizer index delta parameters syntax.</summary>
  private void _DeltaQParams() {
    this._deltaQRes = 0;
    this._deltaQPresent = false;
    if (this._baseQIdx > 0) {
      this._deltaQPresent = this._reader.ReadFlag();
    }
    if (this._deltaQPresent) {
      this._deltaQRes = this._reader.ReadBits(2);
    }
  }

  /// <summary>5.18.7.9, GDF params syntax.</summary>
  private void _GdfParams() {
    if (this._codedLossless != 0 || !this._enableGdf) {
      this._gdfFrameEnable = false;
    } else {
      if (this._singlePictureHeaderFlag) {
        this._gdfFrameEnable = true;
      } else {
        this._gdfFrameEnable = this._reader.ReadFlag();
      }
      if (!this._gdfFrameEnable) {
        return;
      }
      var gdfBlkSize = Math.Max(BlockWidth[this._sbSize], GdfMinSize);
      if (this._gdfUnitMatchesSbSize) {
        gdfBlkSize = BlockWidth[this._sbSize];
      } else if (this._sbSize == Block64x64) {
        var a = 0;
        for (var i = 0; i < this._tileCols; ++i) {
          a = a | this._miColStarts[i];
        }
        for (var i = 0; i < this._tileRows; ++i) {
          a = a | this._miRowStarts[i];
        }
        if ((a & 16) != 0) {
          gdfBlkSize = 64;
        }
      }
      this._gdfBlkSize = gdfBlkSize;
      if (this._miCols * MiSize > gdfBlkSize || this._miRows * MiSize > gdfBlkSize || (this._disableLoopfiltersAcrossTiles && (this._tileRows > 1 || this._tileCols > 1))) {
        this._gdfPerBlock = this._reader.ReadFlag();
      } else {
        this._gdfPerBlock = false;
      }
      this._gdfPicQcIdx = this._reader.ReadBits(2);
      this._gdfPicScaleIdx = this._reader.ReadBits(2);
      this._gdfPixScale = 1 + this._gdfPicScaleIdx;
    }
  }

  /// <summary>5.18.7.10, CDEF params syntax.</summary>
  private void _CdefParams() {
    if (this._codedLossless != 0 || !this._enableCdef) {
      this._cdefFrameEnable = false;
      return;
    }
    if (this._singlePictureHeaderFlag) {
      this._cdefFrameEnable = true;
    } else {
      this._cdefFrameEnable = this._reader.ReadFlag();
    }
    if (!this._cdefFrameEnable) {
      return;
    }
    this._cdefDampingMinus3 = this._reader.ReadBits(2);
    this._cdefDamping = this._cdefDampingMinus3 + 3;
    this._cdefStrengthsMinus1 = this._reader.ReadBits(3);
    this._cdefStrengths = this._cdefStrengthsMinus1 + 1;
    if (this._cdefOnSkipTxfm == CdefOnSkipTxfmAdaptive) {
      this._cdefOnSkipTxfmFrameEnable = this._reader.ReadFlag();
    } else if (this._cdefOnSkipTxfm == CdefOnSkipTxfmAlwaysOn) {
      this._cdefOnSkipTxfmFrameEnable = true;
    } else {
      this._cdefOnSkipTxfmFrameEnable = false;
    }
    for (var i = 0; i < this._cdefStrengths; ++i) {
      this._cdefYPriZero = this._reader.ReadFlag();
      if (this._cdefYPriZero) {
        this._cdefYPriStrength[i] = 0;
      } else {
        this._cdefYPriStrength[i] = this._reader.ReadBits(4);
      }
      this._cdefYSecStrength[i] = this._reader.ReadBits(2);
      if (this._cdefYSecStrength[i] == 3) {
        this._cdefYSecStrength[i] += 1;
      }
      if (this._numPlanes > 1) {
        this._cdefUvPriZero = this._reader.ReadFlag();
        if (this._cdefUvPriZero) {
          this._cdefUvPriStrength[i] = 0;
        } else {
          this._cdefUvPriStrength[i] = this._reader.ReadBits(4);
        }
        this._cdefUvSecStrength[i] = this._reader.ReadBits(2);
        if (this._cdefUvSecStrength[i] == 3) {
          this._cdefUvSecStrength[i] += 1;
        }
      }
    }
  }

  /// <summary>5.18.7.11, Loop restoration params syntax.</summary>
  private void _LrParams() {
    var shift = 0;
    if (this._codedLossless != 0 || !this._enableRestoration) {
      this._frameRestorationType[0] = RestoreNone;
      this._frameRestorationType[1] = RestoreNone;
      this._frameRestorationType[2] = RestoreNone;
      this._usesLr = false;
      for (var i = 0; i < 3; ++i) {
        this._frameFiltersOn[i] = 0;
      }
      return;
    }
    var usesLumaLr = 0;
    var usesChromaLr = 0;
    for (var plane = 0; plane < this._numPlanes; ++plane) {
      var toolsCount = 1;
      this._lrParamsIndexToTool[0] = RestoreNone;
      for (var i = 1; i < RestoreSwitchableTypes; ++i) {
        if (!(this._lrToolsDisable[(plane > 0 ? 1 : 0)][i] != 0)) {
          this._lrParamsIndexToTool[toolsCount] = i;
          toolsCount += 1;
        }
      }
      this._lrParamsIndexToTool[toolsCount] = RestoreSwitchable;
      var allowSwitchable = (toolsCount > 2);
      var n = toolsCount + (allowSwitchable ? 1 : 0);
      this._toolIndex = this._reader.ReadNonSymmetric(n);
      this._frameRestorationType[plane] = this._lrParamsIndexToTool[this._toolIndex];
      if (this._frameRestorationType[plane] != RestoreNone) {
        if (plane == 0) {
          usesLumaLr = 1;
        } else {
          usesChromaLr = 1;
        }
      }
      var r = this._frameRestorationType[plane];
      if (plane == 0) {
        this._numFilterClasses = 1;
      }
      this._frameFiltersOn[plane] = 0;
      this._temporalPredFlag[plane] = 0;
      if (r == RestoreWienerNonsep || r == RestoreSwitchable) {
        this._frameFiltersOn[plane] = (this._reader.ReadFlag() ? 1 : 0);
        if (this._frameFiltersOn[plane] != 0) {
          var numRefFrames = (this._frameIsIntra || this._frameType == SwitchFrame) ? 0 : this._numTotalRefs;
          if (numRefFrames > 0) {
            this._temporalPredFlag[plane] = (this._reader.ReadFlag() ? 1 : 0);
          }
          if (this._temporalPredFlag[plane] != 0 && numRefFrames > 1) {
            n = CeilLog2(numRefFrames);
            this._rstRefPicIdx = this._reader.ReadBits(n);
          } else {
            this._rstRefPicIdx = 0;
          }
          if (this._temporalPredFlag[plane] != 0) {
            var refIdx = this._refFrameIdx[this._rstRefPicIdx];
            var refPlane = plane;
            if (plane > 0 && !(this._refFrameFiltersOn[refIdx][plane] != 0)) {
              refPlane = plane == 1 ? 2 : 1;
            }
            if (plane == 0) {
              this._numFilterClasses = this._refNumFilterClasses[refIdx];
            }
            for (var c = 0; c < WienerNsClasses; ++c) {
              for (var i = 0; i < WienerNsChromaCoeffs; ++i) {
                this._frameLrWienerNs[plane][c][i] = this._refFrameLrWienerNs[refIdx][refPlane][c][i];
              }
            }
          }
        }
        if (plane == 0 && this._frameFiltersOn[0] != 0) {
          if (this._temporalPredFlag[plane] != 0) {
            this._numFilterClassesIdx = EncodeNumFilterClasses[this._numFilterClasses];
          } else {
            this._numFilterClassesIdx = this._reader.ReadBits(3);
            this._numFilterClasses = DecodeNumFilterClasses[this._numFilterClassesIdx];
          }
          var qindex = this._baseQIdx;
          var index = this._GetFilterSetIndex(qindex);
          Copy(PcWienerSubClassify2[index][this._numFilterClassesIdx], this._subclassLookup);
        }
      }
    }
    this._usesLr = usesLumaLr != 0 || usesChromaLr != 0;
    this._loopRestorationSize[0] = RestorationTilesizeMax >> 3;
    this._loopRestorationSize[1] = RestorationTilesizeMax >> (3 + Math.Max(this._subsamplingX, this._subsamplingY));
    if (usesLumaLr != 0) {
      this._lrLumaUseHalfSize = this._reader.ReadFlag();
      if (this._lrLumaUseHalfSize) {
        shift = 1;
      } else if (this._sbSize == Block256x256) {
        shift = 0;
      } else {
        this._lrLumaUseMaxSize = this._reader.ReadFlag();
        if (this._lrLumaUseMaxSize) {
          shift = 0;
        } else if (this._sbSize == Block128x128) {
          shift = 2;
        } else {
          this._lrLumaUseQuarterSize = this._reader.ReadFlag();
          shift = this._lrLumaUseQuarterSize ? 2 : 3;
        }
      }
      this._loopRestorationSize[0] = RestorationTilesizeMax >> shift;
    }
    if (usesChromaLr != 0) {
      this._loopRestorationSize[1] = RestorationTilesizeMax >> Math.Max(this._subsamplingX, this._subsamplingY);
      this._lrChromaUseHalfSize = this._reader.ReadFlag();
      if (this._lrChromaUseHalfSize) {
        shift = 1;
      } else if (this._sbSize == Block256x256) {
        shift = 0;
      } else {
        this._lrChromaUseMaxSize = this._reader.ReadFlag();
        if (this._lrChromaUseMaxSize) {
          shift = 0;
        } else if (this._sbSize == Block128x128) {
          shift = 2;
        } else {
          this._lrChromaUseQuarterSize = this._reader.ReadFlag();
          shift = this._lrChromaUseQuarterSize ? 2 : 3;
        }
      }
      this._loopRestorationSize[1] = this._loopRestorationSize[1] >> shift;
    }
    this._loopRestorationSize[2] = this._loopRestorationSize[1];
    for (var plane = 0; plane < this._numPlanes; ++plane) {
      if (this._frameFiltersOn[plane] != 0 && !(this._temporalPredFlag[plane] != 0)) {
        this._ReadWienernsFilter(plane, 0, 0, 1);
      }
    }
  }

  /// <summary>5.18.7.11, Loop restoration params syntax.</summary>
  private int _GetFilterSetIndex(int baseQindex) {
    if (baseQindex < 130) {
      return 0;
    } else if (baseQindex < 190) {
      return 1;
    } else if (baseQindex < 220) {
      return 2;
    } else {
      return 3;
    }
  }

  /// <summary>5.18.7.12, CCSO params syntax.</summary>
  private void _CcsoParams() {
    for (var plane = 0; plane < this._numPlanes; ++plane) {
      this._ccsoPlanes[plane] = 0;
    }
    if (this._codedLossless != 0 || !this._enableCcso) {
      return;
    }
    var a = 0;
    for (var i = 0; i < this._tileCols; ++i) {
      a = a | this._miColStarts[i];
    }
    for (var i = 0; i < this._tileRows; ++i) {
      a = a | this._miRowStarts[i];
    }
    if (this._ccsoUnitMatchesSbSize) {
      this._ccsoLumaSizeLog2 = MiWidthLog2[this._sbSize] + MiSizeLog2;
    } else if ((a & 63) == 0) {
      this._ccsoLumaSizeLog2 = 8;
    } else if ((a & 31) == 0) {
      this._ccsoLumaSizeLog2 = 7;
    } else {
      this._ccsoLumaSizeLog2 = 6;
    }
    if (this._singlePictureHeaderFlag) {
      this._ccsoFrameFlag = true;
    } else {
      this._ccsoFrameFlag = this._reader.ReadFlag();
    }
    if (!this._ccsoFrameFlag) {
      return;
    }
    for (var plane = 0; plane < this._numPlanes; ++plane) {
      this._ccsoPlanes[plane] = (this._reader.ReadFlag() ? 1 : 0);
      if (this._ccsoPlanes[plane] != 0) {
        if (this._frameIsIntra || this._frameType == SwitchFrame) {
          this._reuseCcso[plane] = 0;
          this._sbReuseCcso[plane] = 0;
        } else {
          this._reuseCcso[plane] = (this._reader.ReadFlag() ? 1 : 0);
          this._sbReuseCcso[plane] = (this._reader.ReadFlag() ? 1 : 0);
        }
        if (this._reuseCcso[plane] != 0 || this._sbReuseCcso[plane] != 0) {
          var n = CeilLog2(this._numTotalRefs);
          this._ccsoRefIdx[plane] = this._reader.ReadBits(n);
          var idx = this._refFrameIdx[this._ccsoRefIdx[plane]];
          var tmpCcsoLumaSizeLog2 = this._ccsoLumaSizeLog2;
          this._LoadCcsoParams(idx, plane);
          this._ccsoLumaSizeLog2 = tmpCcsoLumaSizeLog2;
        }
      }
      if (this._ccsoPlanes[plane] != 0 && !(this._reuseCcso[plane] != 0)) {
        this._ccsoBoOnly[plane] = (this._reader.ReadFlag() ? 1 : 0);
        this._ccsoScaleIdx[plane] = this._reader.ReadBits(2);
        if (this._ccsoBoOnly[plane] != 0) {
          this._ccsoQuantIdx[plane] = 0;
          this._ccsoExtFilter[plane] = 0;
          this._ccsoEdgeClf[plane] = 0;
        } else {
          this._ccsoQuantIdx[plane] = this._reader.ReadBits(2);
          this._ccsoExtFilter[plane] = this._reader.ReadBits(3);
          var quantStep = CCSOQuantSz[this._ccsoScaleIdx[plane]][this._ccsoQuantIdx[plane]];
          if (quantStep == 0) {
            this._ccsoEdgeClf[plane] = 0;
          } else {
            this._ccsoEdgeClf[plane] = (this._reader.ReadFlag() ? 1 : 0);
          }
        }
        var n = 2 + this._ccsoBoOnly[plane];
        this._ccsoMaxBandLog2[plane] = this._reader.ReadBits(n);
        var maxEdgeInterval = CcsoInputInterval - this._ccsoEdgeClf[plane];
        if (this._ccsoBoOnly[plane] != 0) {
          maxEdgeInterval = 1;
        }
        var maxBand = 1 << this._ccsoMaxBandLog2[plane];
        for (var d0 = 0; d0 < maxEdgeInterval; ++d0) {
          for (var d1 = 0; d1 < maxEdgeInterval; ++d1) {
            for (var band = 0; band < maxBand; ++band) {
              this._ccsoOffsetIdx = this._reader.ReadTruncatedUnary(7);
              var offset = CcsoOffset[this._ccsoOffsetIdx] * (this._ccsoScaleIdx[plane] + 1);
              this._ccsoFilterOffset[plane][band][d0][d1] = offset;
            }
          }
        }
      }
    }
  }

  /// <summary>5.18.8.1, TX mode syntax.</summary>
  private void _ReadTxMode() {
    if (this._codedLossless == 1) {
      this._txMode = Only4x4;
    } else {
      this._txModeSelect = this._reader.ReadFlag();
      if (this._txModeSelect) {
        this._txMode = TxModeSelect;
      } else {
        this._txMode = TxModeLargest;
      }
    }
  }

  /// <summary>5.18.8.2, Skip mode params syntax.</summary>
  private void _SkipModeParams() {
    var skipModeAllowed = 0;
    if (this._frameIsIntra || this._frameType == SwitchFrame) {
      skipModeAllowed = 0;
    } else {
      skipModeAllowed = 1;
      this._skipModeFrame[0] = 0;
      this._skipModeFrame[1] = this._numTotalRefs > 1 ? 1 : 0;
      if (this._numTotalRefs > 1) {
        var curToRef0 = Math.Abs(this._GetRelativeDist(this._orderHint, this._refOrderHint[this._refFrameIdx[0]]));
        var curToRef1 = Math.Abs(this._GetRelativeDist(this._orderHint, this._refOrderHint[this._refFrameIdx[1]]));
        if (this._orderHints[0] == RestrictedOh) {
          curToRef0 = 0;
        }
        if (this._orderHints[1] == RestrictedOh) {
          curToRef1 = 0;
        }
        if (Math.Abs(curToRef0 - curToRef1) > 1) {
          this._skipModeFrame[1] = 0;
        }
      }
    }
    if (skipModeAllowed != 0) {
      this._skipModePresent = this._reader.ReadFlag();
    } else {
      this._skipModePresent = false;
    }
  }

  /// <summary>5.18.8.3, Frame reference mode syntax.</summary>
  private void _FrameReferenceMode() {
    if (this._frameIsIntra) {
      this._referenceSelect = false;
    } else {
      this._referenceSelect = this._reader.ReadFlag();
    }
  }

  /// <summary>5.18.9.1, Global motion params syntax.</summary>
  private void _GlobalMotionParams() {
    var type = 0;
    for (var reference = 0; reference < RefsPerFrame; ++reference) {
      this._gmType[reference] = Identity;
      for (var i = 0; i < 6; ++i) {
        this._gmParams[reference][i] = ((i % 3 == 2) ? 1 << WarpedmodelPrecBits : 0);
      }
    }
    if (this._frameIsIntra || !this._enableGlobalMotion) {
      return;
    }
    this._useGlobalMotion = this._reader.ReadFlag();
    if (!this._useGlobalMotion) {
      return;
    }
    for (var i = 0; i < 6; ++i) {
      this._globalMotionParamsBaseParams[i] = DefaultWarpParams[i];
    }
    var baseDistance = 1;
    if (this._frameType == SwitchFrame) {
      this._ourRef = this._numTotalRefs;
    } else {
      var n = this._numTotalRefs + 1;
      this._ourRef = this._reader.ReadNonSymmetric(n);
    }
    if (this._ourRef != this._numTotalRefs) {
      var refIdx = this._refFrameIdx[this._ourRef];
      if (this._refNumTotalRefs[refIdx] > 0) {
        var n = this._refNumTotalRefs[refIdx];
        this._theirRef = this._reader.ReadNonSymmetric(n);
        for (var i = 0; i < 6; ++i) {
          this._globalMotionParamsBaseParams[i] = this._savedGmParams[refIdx][this._theirRef][i];
        }
        baseDistance = this._GetRelativeDist(this._orderHints[this._ourRef], this._savedOrderHints[refIdx][this._theirRef]);
      }
    }
    for (var reference = 0; reference < this._numTotalRefs; ++reference) {
      var dist = this._GetRelativeDist(this._orderHint, this._orderHints[reference]);
      if (dist == 0 || this._orderHints[reference] == RestrictedOh) {
        for (var i = 0; i < 6; ++i) {
          this._gmParams[reference][i] = DefaultWarpParams[i];
        }
        this._gmType[reference] = Identity;
      } else {
        for (var i = 0; i < 6; ++i) {
          Copy(this._ScaleWarpModel(this._globalMotionParamsBaseParams, baseDistance, dist), this._globalMotionParamsParameters);
          this._prevGmParams[reference][i] = this._globalMotionParamsParameters[i];
        }
        this._isGlobal = this._reader.ReadFlag();
        if (this._isGlobal) {
          this._isRotZoom = this._reader.ReadFlag();
          if (this._isRotZoom) {
            type = Rotzoom;
          } else {
            type = Affine;
          }
        } else {
          type = Identity;
        }
        this._gmType[reference] = type;
        if (type >= Rotzoom) {
          this._ReadGlobalParam(reference, 2);
          this._ReadGlobalParam(reference, 3);
          if (type == Affine) {
            this._ReadGlobalParam(reference, 4);
            this._ReadGlobalParam(reference, 5);
          } else {
            this._gmParams[reference][4] = -this._gmParams[reference][3];
            this._gmParams[reference][5] = this._gmParams[reference][2];
          }
          this._ReadGlobalParam(reference, 0);
          this._ReadGlobalParam(reference, 1);
        }
      }
    }
  }

  /// <summary>5.18.9.1, Global motion params syntax.</summary>
  private int[] _ScaleWarpModel(Span<int> baseParams, int baseDistance, int dist) {
    var divShift = 0;
    var divFactor = 0L;
    if (baseDistance == 0) {
      return DefaultWarpParams;
    }
    if (baseDistance < 0) {
      baseDistance = -baseDistance;
      dist = -dist;
    }
    for (var i = 0; i < 6; ++i) {
      long center = DefaultWarpParams[i];
      long limit = (1 << 22) - 1;
      long input = Clip3(-limit, limit, baseParams[i] - center);
      (divShift, divFactor) = this._ResolveDivisor(baseDistance);
      long scaled = Round2Signed(input * divFactor, divShift);
      long output = Round2Signed(scaled * dist, ParamShift[i]);
      output = Clip3((long)ParamMin[i], (long)ParamMax[i], output) << ParamShift[i];
      this._scaleWarpModelParameters[i] = (int)(center + output);
    }
    return this._scaleWarpModelParameters;
  }

  /// <summary>5.18.9.2, Global param syntax.</summary>
  private void _ReadGlobalParam(int reference, int idx) {
    var precBits = GmAlphaPrecBits;
    var mx = GmAlphaMax;
    if (idx < 2) {
      precBits = GmTransPrecBits;
      mx = GmTransMax;
    }
    var precDiff = WarpedmodelPrecBits - precBits;
    var round = (idx % 3) == 2 ? (1 << WarpedmodelPrecBits) : 0;
    var sub = (idx % 3) == 2 ? (1 << precBits) : 0;
    var r = (this._prevGmParams[reference][idx] >> precDiff) - sub;
    this._gmParams[reference][idx] = (this._DecodeSignedSubexpWithRef(-mx, mx + 1, r, 3) << precDiff) + round;
  }

  /// <summary>5.18.9.3, Decode signed subexp with ref syntax.</summary>
  private int _DecodeSignedSubexpWithRef(int low, int high, int r, int k) {
    var x = this._DecodeUnsignedSubexpWithRef(high - low, r - low, k);
    return x + low;
  }

  /// <summary>5.18.9.4, Decode unsigned subexp with ref syntax.</summary>
  private int _DecodeUnsignedSubexpWithRef(int mx, int r, int k) {
    var v = this._DecodeSubexp(mx, k);
    if ((r << 1) <= mx) {
      return this._InverseRecenter(r, v);
    } else {
      return mx - 1 - this._InverseRecenter(mx - 1 - r, v);
    }
  }

  /// <summary>5.18.9.5, Decode subexp syntax.</summary>
  private int _DecodeSubexp(int numSyms, int k) {
    var i = 0;
    var mk = 0;
    while (true) {
      var b2 = i != 0 ? k + i - 1 : k;
      var a = 1 << b2;
      if (numSyms <= mk + 3 * a) {
        var n = numSyms - mk;
        this._subexpFinalBits = this._reader.ReadNonSymmetric(n);
        return this._subexpFinalBits + mk;
      } else {
        this._subexpMoreBits = this._reader.ReadFlag();
        if (this._subexpMoreBits) {
          ++i;
          mk += a;
        } else {
          this._subexpBits = this._reader.ReadBits(b2);
          return this._subexpBits + mk;
        }
      }
    }
  }

  /// <summary>5.18.9.6, Inverse recenter function.</summary>
  private int _InverseRecenter(int r, int v) {
    if (v > 2 * r) {
      return v;
    } else if ((v & 1) != 0) {
      return r - ((v + 1) >> 1);
    } else {
      return r + (v >> 1);
    }
  }

  /// <summary>5.18.10.1, Film grain config syntax.</summary>
  private void _FilmGrainConfig() {
    if (!this._filmGrainParamsPresent || (!this._immediateOutputFrame && !this._implicitOutputFrame)) {
      this._grain.ApplyGrain = false;
    } else if (this._singlePictureHeaderFlag) {
      this._grain.ApplyGrain = true;
    } else {
      this._grain.ApplyGrain = this._reader.ReadFlag();
    }
    if (this._grain.ApplyGrain) {
      this._fgmId = this._reader.ReadBits(3);
      this._LoadGrainModel(this._fgmId);
      this._grain.GrainSeed = this._reader.ReadBits(16);
    }
  }

  /// <summary>5.18.10.2, Film grain model syntax.</summary>
  private void _FilmGrainModel(bool monochrome, int subX, int subY) {
    var bitsIncr = 0;
    var bitsScal = 0;
    var numPosChroma = 0;
    if (monochrome) {
      this._grain.ChromaScalingFromLuma = false;
    } else {
      this._grain.ChromaScalingFromLuma = this._reader.ReadFlag();
    }
    this._grain.NumYPoints = this._reader.ReadBits(4);
    if (this._grain.NumYPoints > 0) {
      this._pointValueIncrementBitsMinus1 = this._reader.ReadBits(3);
      bitsIncr = this._pointValueIncrementBitsMinus1 + 1;
      this._pointScalingBitsMinus5 = this._reader.ReadBits(2);
      bitsScal = this._pointScalingBitsMinus5 + 5;
    }
    for (var i = 0; i < this._grain.NumYPoints; ++i) {
      this._grain.PointYValue[i] = this._reader.ReadBits(bitsIncr);
      if (i > 0) {
        this._grain.PointYValue[i] += this._grain.PointYValue[i - 1];
      }
      this._grain.PointYScaling[i] = this._reader.ReadBits(bitsScal);
    }
    if (monochrome || this._grain.ChromaScalingFromLuma) {
      this._grain.NumCbPoints = 0;
      this._grain.NumCrPoints = 0;
    } else {
      this._grain.NumCbPoints = this._reader.ReadBits(4);
      if (this._grain.NumCbPoints > 0) {
        this._pointValueIncrementBitsMinus1 = this._reader.ReadBits(3);
        bitsIncr = this._pointValueIncrementBitsMinus1 + 1;
        this._pointScalingBitsMinus5 = this._reader.ReadBits(2);
        bitsScal = this._pointScalingBitsMinus5 + 5;
      }
      for (var i = 0; i < this._grain.NumCbPoints; ++i) {
        this._grain.PointCbValue[i] = this._reader.ReadBits(bitsIncr);
        if (i > 0) {
          this._grain.PointCbValue[i] += this._grain.PointCbValue[i - 1];
        }
        this._grain.PointCbScaling[i] = this._reader.ReadBits(bitsScal);
      }
      this._grain.NumCrPoints = this._reader.ReadBits(4);
      if (this._grain.NumCrPoints > 0) {
        this._pointValueIncrementBitsMinus1 = this._reader.ReadBits(3);
        bitsIncr = this._pointValueIncrementBitsMinus1 + 1;
        this._pointScalingBitsMinus5 = this._reader.ReadBits(2);
        bitsScal = this._pointScalingBitsMinus5 + 5;
      }
      for (var i = 0; i < this._grain.NumCrPoints; ++i) {
        this._grain.PointCrValue[i] = this._reader.ReadBits(bitsIncr);
        if (i > 0) {
          this._grain.PointCrValue[i] += this._grain.PointCrValue[i - 1];
        }
        this._grain.PointCrScaling[i] = this._reader.ReadBits(bitsScal);
      }
    }
    this._grain.GrainScalingMinus8 = this._reader.ReadBits(2);
    this._grain.ArCoeffLag = this._reader.ReadBits(2);
    var numPosLuma = 2 * this._grain.ArCoeffLag * (this._grain.ArCoeffLag + 1);
    if (this._grain.NumYPoints != 0) {
      this._bitsPerArCoeffYMinus5 = this._reader.ReadBits(2);
      var bitsCoef = this._bitsPerArCoeffYMinus5 + 5;
      numPosChroma = numPosLuma + 1;
      for (var i = 0; i < numPosLuma; ++i) {
        this._grain.ArCoeffsY[i] = this._reader.ReadBits(bitsCoef);
        this._grain.ArCoeffsY[i] -= (1 << (bitsCoef - 1));
      }
    } else {
      numPosChroma = numPosLuma;
    }
    if (this._grain.ChromaScalingFromLuma || this._grain.NumCbPoints != 0) {
      this._bitsPerArCoeffCbMinus5 = this._reader.ReadBits(2);
      var bitsCoef = this._bitsPerArCoeffCbMinus5 + 5;
      for (var i = 0; i < numPosChroma; ++i) {
        this._grain.ArCoeffsCb[i] = this._reader.ReadBits(bitsCoef);
        this._grain.ArCoeffsCb[i] -= (1 << (bitsCoef - 1));
      }
    }
    if (this._grain.ChromaScalingFromLuma || this._grain.NumCrPoints != 0) {
      this._bitsPerArCoeffCrMinus5 = this._reader.ReadBits(2);
      var bitsCoef = this._bitsPerArCoeffCrMinus5 + 5;
      for (var i = 0; i < numPosChroma; ++i) {
        this._grain.ArCoeffsCr[i] = this._reader.ReadBits(bitsCoef);
        this._grain.ArCoeffsCr[i] -= (1 << (bitsCoef - 1));
      }
    }
    this._grain.ArCoeffShiftMinus6 = this._reader.ReadBits(2);
    this._grain.GrainScaleShift = this._reader.ReadBits(2);
    if (this._grain.NumCbPoints != 0) {
      this._grain.CbMult = this._reader.ReadBits(8);
      this._grain.CbLumaMult = this._reader.ReadBits(8);
      this._grain.CbOffset = this._reader.ReadBits(9);
    }
    if (this._grain.NumCrPoints != 0) {
      this._grain.CrMult = this._reader.ReadBits(8);
      this._grain.CrLumaMult = this._reader.ReadBits(8);
      this._grain.CrOffset = this._reader.ReadBits(9);
    }
    this._grain.OverlapFlag = this._reader.ReadFlag();
    this._grain.ClipToRestrictedRange = this._reader.ReadFlag();
    if (this._grain.ClipToRestrictedRange) {
      this._grain.FgMcIdentity = this._reader.ReadFlag();
    } else {
      this._grain.FgMcIdentity = false;
    }
    this._grain.FilmGrainBlockSize = this._reader.ReadFlag();
  }

  /// <summary>6.4.1, General sequence header OBU semantics.</summary>
  private void _SetChromaFormatAndBitDepth() {
    if (this._chromaFormatIdc == ChromaFormat420) {
      this._subsamplingX = 1;
      this._subsamplingY = 1;
    } else if (this._chromaFormatIdc == ChromaFormat444) {
      this._subsamplingX = 0;
      this._subsamplingY = 0;
    } else if (this._chromaFormatIdc == ChromaFormat422) {
      this._subsamplingX = 1;
      this._subsamplingY = 0;
    } else if (this._chromaFormatIdc == ChromaFormat400) {
      this._subsamplingX = 1;
      this._subsamplingY = 1;
    }
    this._bitDepth = this._LookupBitdepth(this._bitDepthIdc);
    this._maxQ = this._LookupMaxq(this._bitDepthIdc);
    this._monochrome = this._chromaFormatIdc == ChromaFormat400;
    this._numPlanes = this._monochrome ? 1 : 3;
  }
}
