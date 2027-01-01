using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  /// <summary>5.2.1, General OBU syntax.</summary>
  private bool _IsTipFrame() {
    return this._obuType == ObuLeadingTip || this._obuType == ObuRegularTip;
  }

  /// <summary>5.2.1, General OBU syntax.</summary>
  private bool _IsSef() {
    return this._obuType == ObuLeadingSef || this._obuType == ObuRegularSef;
  }

  /// <summary>5.2.1, General OBU syntax.</summary>
  private bool _IsTileGroup() {
    return this._obuType == ObuLeadingTileGroup || this._obuType == ObuRegularTileGroup || this._obuType == ObuClosedLoopKey || this._obuType == ObuOpenLoopKey || this._obuType == ObuSwitch || this._obuType == ObuRasFrame;
  }

  /// <summary>5.4.1, General sequence header OBU syntax.</summary>
  private void _SequenceHeaderObu() {
    var n = 0;
    this._seqHeaderId = this._reader.ReadUvlc();
    this._seqProfileIdc = this._reader.ReadBits(5);
    this._singlePictureHeaderFlag = this._reader.ReadFlag();
    this._seqLevelIdx = this._reader.ReadBits(5);
    if (this._seqLevelIdx > 3 && !this._singlePictureHeaderFlag) {
      this._seqTier = this._reader.ReadFlag();
    } else {
      this._seqTier = false;
    }
    this._chromaFormatIdc = this._reader.ReadUvlc();
    this._bitDepthIdc = this._reader.ReadUvlc();
    this._SetChromaFormatAndBitDepth();
    if (this._singlePictureHeaderFlag) {
      this._seqLcrId = 0;
      this._stillPicture = true;
      this._maxTlayerId = 0;
      this._maxMlayerId = 0;
      this._seqMaxMlayerCnt = 1;
      this._monotonicOutputOrderFlag = true;
    } else {
      this._seqLcrId = this._reader.ReadBits(3);
      this._stillPicture = this._reader.ReadFlag();
      this._maxTlayerId = this._reader.ReadBits(2);
      this._maxMlayerId = this._reader.ReadBits(3);
      if (this._maxMlayerId > 0) {
        n = CeilLog2(this._maxMlayerId + 1);
        this._seqMaxMlayerCntMinus1 = this._reader.ReadBits(n);
        this._seqMaxMlayerCnt = this._seqMaxMlayerCntMinus1 + 1;
      } else {
        this._seqMaxMlayerCnt = 1;
      }
      this._monotonicOutputOrderFlag = this._reader.ReadFlag();
    }
    this._frameWidthBitsMinus1 = this._reader.ReadBits(4);
    this._frameHeightBitsMinus1 = this._reader.ReadBits(4);
    n = this._frameWidthBitsMinus1 + 1;
    this._maxFrameWidthMinus1 = this._reader.ReadBits(n);
    n = this._frameHeightBitsMinus1 + 1;
    this._maxFrameHeightMinus1 = this._reader.ReadBits(n);
    this._seqCroppingWindowPresentFlag = this._reader.ReadFlag();
    if (this._seqCroppingWindowPresentFlag) {
      this._seqCroppingWinLeftOffset = this._reader.ReadUvlc();
      this._seqCroppingWinRightOffset = this._reader.ReadUvlc();
      this._seqCroppingWinTopOffset = this._reader.ReadUvlc();
      this._seqCroppingWinBottomOffset = this._reader.ReadUvlc();
    } else {
      this._seqCroppingWinLeftOffset = 0;
      this._seqCroppingWinRightOffset = 0;
      this._seqCroppingWinTopOffset = 0;
      this._seqCroppingWinBottomOffset = 0;
    }
    if (this._singlePictureHeaderFlag) {
      this._decoderModelInfoPresentFlag = false;
    } else {
      this._seqInitialDisplayDelayPresentFlag = this._reader.ReadFlag();
      if (this._seqInitialDisplayDelayPresentFlag) {
        this._seqInitialDisplayDelayMinus1 = this._reader.ReadBits(4);
      }
      this._decoderModelInfoPresentFlag = this._reader.ReadFlag();
      if (this._decoderModelInfoPresentFlag) {
        this._numUnitsInDecodingTick = this._reader.ReadBits(32);
        this._seqDecoderModelInfoPresentFlag = this._reader.ReadFlag();
        if (this._seqDecoderModelInfoPresentFlag) {
          this._SeqDecoderModelInfo();
        }
      }
    }
    for (var mLayer = 0; mLayer < MaxNumMlayers; ++mLayer) {
      for (var currTLayer = 0; currTLayer < MaxNumTlayers; ++currTLayer) {
        for (var refTLayer = 0; refTLayer < MaxNumTlayers; ++refTLayer) {
          this._tLayerDependencyMap[mLayer][currTLayer][refTLayer] = (refTLayer <= currTLayer && currTLayer <= this._maxTlayerId && mLayer <= this._maxMlayerId ? 1 : 0);
        }
      }
    }
    for (var currLayer = 0; currLayer < MaxNumMlayers; ++currLayer) {
      for (var refLayer = 0; refLayer < MaxNumMlayers; ++refLayer) {
        this._mLayerDependencyMap[currLayer][refLayer] = (refLayer <= currLayer && currLayer <= this._maxMlayerId ? 1 : 0);
      }
    }
    if (this._maxMlayerId > 0) {
      this._mlayerDependencyPresentFlag = this._reader.ReadFlag();
      if (this._mlayerDependencyPresentFlag) {
        for (var currLayer = 1; currLayer <= this._maxMlayerId; ++currLayer) {
          for (var refLayer = currLayer; refLayer >= 0; --refLayer) {
            this._mlayerDependencyMap = this._reader.ReadFlag();
            this._mLayerDependencyMap[currLayer][refLayer] = (this._mlayerDependencyMap ? 1 : 0);
          }
        }
      }
    }
    if (this._maxTlayerId > 0) {
      this._tlayerDependencyPresentFlag = this._reader.ReadFlag();
      if (this._tlayerDependencyPresentFlag) {
        if (this._maxMlayerId > 0) {
          this._multiTlayerDependencyMapPresentFlag = this._reader.ReadFlag();
        } else {
          this._multiTlayerDependencyMapPresentFlag = false;
        }
        for (var mLayer = 0; mLayer <= this._maxMlayerId; ++mLayer) {
          for (var currTLayer = 1; currTLayer <= this._maxTlayerId; ++currTLayer) {
            for (var refTLayer = currTLayer; refTLayer >= 0; --refTLayer) {
              if ((this._multiTlayerDependencyMapPresentFlag ? 1 : 0) > 0 || mLayer == 0) {
                this._tlayerDependencyMap = this._reader.ReadFlag();
                this._tLayerDependencyMap[mLayer][currTLayer][refTLayer] = (this._tlayerDependencyMap ? 1 : 0);
              } else {
                this._tLayerDependencyMap[mLayer][currTLayer][refTLayer] = this._tLayerDependencyMap[0][currTLayer][refTLayer];
              }
            }
          }
        }
      }
    }
    for (var mlayerId = 0; mlayerId < MaxNumMlayers; ++mlayerId) {
      for (var refMlayer = 0; refMlayer < MaxNumMlayers; ++refMlayer) {
        this._mLayerPresenceMap[mlayerId][refMlayer] = 0;
        if (mlayerId == refMlayer || this._mLayerDependencyMap[mlayerId][refMlayer] != 0) {
          this._mLayerPresenceMap[mlayerId][refMlayer] = 1;
          for (var depMLayerId = 0; depMLayerId < refMlayer; ++depMLayerId) {
            this._mLayerPresenceMap[mlayerId][depMLayerId] |= this._mLayerPresenceMap[refMlayer][depMLayerId];
          }
        }
      }
    }
    this._SequencePartitionConfig();
    this._SequenceSegmentConfig();
    this._SequenceIntraConfig();
    this._SequenceInterConfig();
    this._SequenceSccConfig();
    this._SequenceTransformQuantEntropyConfig();
    this._SequenceFilterConfig();
    this._SequenceTileConfig();
    this._filmGrainParamsPresent = this._reader.ReadFlag();
    this._SaveSequenceHeader();
  }

  /// <summary>5.4.2, Sequence tile config syntax.</summary>
  private void _SequenceTileConfig() {
    var sbShift = 0;
    this._seqTileInfoPresentFlag = this._reader.ReadFlag();
    if (this._seqTileInfoPresentFlag) {
      this._allowTileInfoChange = this._reader.ReadFlag();
      var seqSbSize = this._GetSeqSbSize();
      var result1 = this._TileParams(this._maxFrameWidthMinus1 + 1, this._maxFrameHeightMinus1 + 1, seqSbSize, seqSbSize, false);
      Copy(result1.Item1, this._seqSbRowStarts);
      this._seqSbRows = result1.Item2;
      this._seqTileRows = result1.Item3;
      this._seqTileRowsLog2 = result1.Item4;
      Copy(result1.Item5, this._seqSbColStarts);
      this._seqSbCols = result1.Item6;
      this._seqTileCols = result1.Item7;
      this._seqTileColsLog2 = result1.Item8;
      this._seqUniformTileSpacingFlag = result1.Item9;
      sbShift = result1.Item10;
    }
  }

  /// <summary>5.4.3, Sequence partition config syntax.</summary>
  private void _SequencePartitionConfig() {
    this._use256x256Superblock = this._reader.ReadFlag();
    if (!this._use256x256Superblock) {
      this._use128x128Superblock = this._reader.ReadFlag();
    }
    if (this._monochrome) {
      this._enableSdp = false;
    } else {
      this._enableSdp = this._reader.ReadFlag();
    }
    if (this._enableSdp && !this._singlePictureHeaderFlag) {
      this._enableExtendedSdp = this._reader.ReadFlag();
    } else {
      this._enableExtendedSdp = false;
    }
    this._enableExtPartitions = this._reader.ReadFlag();
    if (this._enableExtPartitions) {
      this._enableUneven4wayPartitions = this._reader.ReadFlag();
    } else {
      this._enableUneven4wayPartitions = false;
    }
    this._reducePbAspectRatio = this._reader.ReadFlag();
    if (this._reducePbAspectRatio) {
      this._maxPbAspectRatioLog2Minus1 = this._reader.ReadFlag();
      this._maxPbAspectRatio = 1 << ((this._maxPbAspectRatioLog2Minus1 ? 1 : 0) + 1);
    } else {
      this._maxPbAspectRatio = 8;
    }
  }

  /// <summary>5.4.4, Sequence segment config syntax.</summary>
  private void _SequenceSegmentConfig() {
    this._enableExtSeg = this._reader.ReadFlag();
    this._maxSegments = this._enableExtSeg ? 16 : 8;
    this._seqSegInfoPresentFlag = this._reader.ReadFlag();
    if (this._seqSegInfoPresentFlag) {
      this._seqAllowSegInfoChange = this._reader.ReadFlag();
      var result1 = this._SegInfo(this._maxSegments);
      Copy(result1.Item1, this._seqFeatureEnabled);
      Copy(result1.Item2, this._seqFeatureData);
    }
  }

  /// <summary>5.4.5, Sequence intra config syntax.</summary>
  private void _SequenceIntraConfig() {
    this._enableDip = this._reader.ReadFlag();
    this._enableIntraEdgeFilter = this._reader.ReadFlag();
    this._enableMrls = this._reader.ReadFlag();
    this._enableCflIntra = this._reader.ReadFlag();
    if (this._monochrome) {
      this._cflDsFilterIndex = 0;
    } else {
      this._cflDsFilterIndex = this._reader.ReadBits(2);
    }
    this._enableMhccp = this._reader.ReadFlag();
    this._enableIbp = this._reader.ReadFlag();
  }

  /// <summary>5.4.6, Sequence inter config syntax.</summary>
  private void _SequenceInterConfig() {
    if (this._singlePictureHeaderFlag) {
      for (var i = 0; i < MotionModes; ++i) {
        this._seqEnabledMotionModes[i] = 0;
      }
      this._enableSixParamWarpDelta = false;
      this._enableMaskedCompound = false;
      this._enableRefFrameMvs = false;
      this._reducedRefFrameMvsMode = false;
      this._orderHintBits = 0;
      this._enableOpflRefine = RefineNone;
      this._enableRefmvbank = this._reader.ReadFlag();
      this._disableDrlReorder = this._reader.ReadFlag();
      if (this._disableDrlReorder) {
        this._drlReorder = DrlReorderDisabled;
      } else {
        this._constrainDrlReorder = this._reader.ReadFlag();
        this._drlReorder = this._constrainDrlReorder ? DrlReorderConstraint : DrlReorderAlways;
      }
      var n = MaxRefBvStackSize - 1;
      this._seqMaxBvpDrlBitsMinus1 = this._reader.ReadNonSymmetric(n);
      this._allowFrameMaxBvpDrlBits = this._reader.ReadFlag();
      this._enableBawp = this._reader.ReadFlag();
      this._enableMvTraj = false;
      this._enableImpMskBld = false;
      this._numRefFrames = 2;
      this._longTermFrameIdBits = 0;
    } else {
      var motionModeEnabled = 0;
      for (var mode = Interintra; mode < MotionModes; ++mode) {
        this._seqEnabledMotionModes[mode] = (this._reader.ReadFlag() ? 1 : 0);
        motionModeEnabled |= this._seqEnabledMotionModes[mode];
      }
      if (motionModeEnabled != 0) {
        this._seqFrameMotionModesPresentFlag = this._reader.ReadFlag();
      } else {
        this._seqFrameMotionModesPresentFlag = false;
      }
      if (this._seqEnabledMotionModes[Deltawarp] != 0) {
        this._enableSixParamWarpDelta = this._reader.ReadFlag();
      } else {
        this._enableSixParamWarpDelta = false;
      }
      this._enableMaskedCompound = this._reader.ReadFlag();
      this._enableRefFrameMvs = this._reader.ReadFlag();
      if (this._enableRefFrameMvs) {
        this._reducedRefFrameMvsMode = this._reader.ReadFlag();
      } else {
        this._reducedRefFrameMvsMode = false;
      }
      this._orderHintBitsMinus1 = this._reader.ReadBits(4);
      this._orderHintBits = this._orderHintBitsMinus1 + 1;
      this._enableRefmvbank = this._reader.ReadFlag();
      this._disableDrlReorder = this._reader.ReadFlag();
      if (this._disableDrlReorder) {
        this._drlReorder = DrlReorderDisabled;
      } else {
        this._constrainDrlReorder = this._reader.ReadFlag();
        this._drlReorder = this._constrainDrlReorder ? DrlReorderConstraint : DrlReorderAlways;
      }
      this._explicitRefFrameMap = this._reader.ReadFlag();
      this._explicitNumRefFrames = this._reader.ReadFlag();
      if (this._explicitNumRefFrames) {
        this._numRefFramesMinus1 = this._reader.ReadBits(4);
        this._numRefFrames = this._numRefFramesMinus1 + 1;
      } else {
        this._numRefFrames = 8;
      }
      this._activeNumRefFrames = Math.Min(RefsPerFrame, this._numRefFrames);
      this._longTermFrameIdBits = this._reader.ReadBits(3);
      var n = MaxRefMvStackSize - 1;
      this._seqMaxDrlBitsMinus1 = this._reader.ReadNonSymmetric(n);
      this._allowFrameMaxDrlBits = this._reader.ReadFlag();
      n = MaxRefBvStackSize - 1;
      this._seqMaxBvpDrlBitsMinus1 = this._reader.ReadNonSymmetric(n);
      this._allowFrameMaxBvpDrlBits = this._reader.ReadFlag();
      this._codedNumSameRefCompound = this._reader.ReadBits(2);
      this._enableTip = this._reader.ReadFlag();
      if (this._enableTip) {
        this._disableTipOutput = this._reader.ReadFlag();
        this._enableTipOutput = !this._disableTipOutput;
        this._enableTipHoleFill = this._reader.ReadFlag();
      } else {
        this._enableTipHoleFill = false;
        this._enableTipOutput = false;
      }
      this._enableMvTraj = this._reader.ReadFlag();
      this._enableBawp = this._reader.ReadFlag();
      this._enableCwp = this._reader.ReadFlag();
      this._enableImpMskBld = this._reader.ReadFlag();
      this._enableDfSubPu = this._reader.ReadFlag();
      if (this._enableTipOutput && this._enableDfSubPu) {
        this._enableTipExplicitQp = this._reader.ReadFlag();
      } else {
        this._enableTipExplicitQp = false;
      }
      this._enableOpflRefine = this._reader.ReadBits(2);
      this._enableRefinemv = this._reader.ReadFlag();
      if (this._enableTip && (this._enableOpflRefine != 0 || this._enableRefinemv)) {
        this._enableTipRefinemv = this._reader.ReadFlag();
      } else {
        this._enableTipRefinemv = false;
      }
      this._enableBru = this._reader.ReadFlag();
      this._enableAdaptiveMvd = this._reader.ReadFlag();
      this._enableMvdSignDerive = this._reader.ReadFlag();
      this._enableFlexMvres = this._reader.ReadFlag();
      if (this._singlePictureHeaderFlag) {
        this._enableGlobalMotion = false;
      } else {
        this._enableGlobalMotion = this._reader.ReadFlag();
      }
      this._enableShortRefreshFrameFlags = this._reader.ReadFlag();
    }
  }

  /// <summary>5.4.7, Sequence screen content config syntax.</summary>
  private void _SequenceSccConfig() {
    if (this._singlePictureHeaderFlag) {
      this._seqForceScreenContentTools = SelectScreenContentTools;
      this._seqForceIntegerMv = SelectIntegerMv;
    } else {
      this._seqChooseScreenContentTools = this._reader.ReadFlag();
      if (this._seqChooseScreenContentTools) {
        this._seqForceScreenContentTools = SelectScreenContentTools;
      } else {
        this._seqForceScreenContentTools = (this._reader.ReadFlag() ? 1 : 0);
      }
      if (this._seqForceScreenContentTools > 0) {
        this._seqChooseIntegerMv = this._reader.ReadFlag();
        if (this._seqChooseIntegerMv) {
          this._seqForceIntegerMv = SelectIntegerMv;
        } else {
          this._seqForceIntegerMv = (this._reader.ReadFlag() ? 1 : 0);
        }
      } else {
        this._seqForceIntegerMv = SelectIntegerMv;
      }
    }
  }

  /// <summary>5.4.8, Sequence transform quant entropy config syntax.</summary>
  private void _SequenceTransformQuantEntropyConfig() {
    this._enableFsc = this._reader.ReadFlag();
    if (this._enableFsc) {
      this._enableIdtxIntra = true;
    } else {
      this._enableIdtxIntra = this._reader.ReadFlag();
    }
    this._enableIntraIst = this._reader.ReadFlag();
    this._enableInterIst = this._reader.ReadFlag();
    if (this._monochrome) {
      this._enableChromaDctonly = false;
    } else {
      this._enableChromaDctonly = this._reader.ReadFlag();
    }
    if (!this._singlePictureHeaderFlag) {
      this._enableInterDdt = this._reader.ReadFlag();
    }
    this._reducedTxPartSet = this._reader.ReadFlag();
    if (this._monochrome) {
      this._enableCctx = false;
    } else {
      this._enableCctx = this._reader.ReadFlag();
    }
    this._enableTcq = this._reader.ReadFlag();
    if (this._enableTcq && !this._singlePictureHeaderFlag) {
      this._chooseTcqPerFrame = this._reader.ReadFlag();
    } else {
      this._chooseTcqPerFrame = false;
    }
    if (this._enableTcq && !this._chooseTcqPerFrame) {
      this._enableParityHiding = false;
    } else {
      this._enableParityHiding = this._reader.ReadFlag();
    }
    if (this._singlePictureHeaderFlag) {
      this._enableAvgCdf = true;
      this._avgCdfType = true;
    } else {
      this._enableAvgCdf = this._reader.ReadFlag();
      if (this._enableAvgCdf) {
        this._avgCdfType = this._reader.ReadFlag();
      }
    }
    if (this._monochrome) {
      this._separateUvDeltaQ = false;
    } else {
      this._separateUvDeltaQ = this._reader.ReadFlag();
    }
    this._baseYDcDeltaQ = 0;
    this._baseUVDcDeltaQ = 0;
    this._baseUVAcDeltaQ = 0;
    this._yDcDeltaQEnabled = false;
    this._uvDcDeltaQEnabled = false;
    this._uvAcDeltaQEnabled = false;
    this._equalAcDcQ = this._reader.ReadFlag();
    if (!this._equalAcDcQ) {
      this._codedBaseYDcDeltaQ = this._reader.ReadBits(DeltaDcquantBits);
      this._baseYDcDeltaQ = DeltaDcquantMin + this._codedBaseYDcDeltaQ;
      this._yDcDeltaQEnabled = this._reader.ReadFlag();
    }
    if (!this._monochrome) {
      if (!this._equalAcDcQ) {
        this._baseUvDcDeltaQ = this._reader.ReadBits(DeltaDcquantBits);
        this._baseUVDcDeltaQ = DeltaDcquantMin + this._baseUvDcDeltaQ;
        this._uvDcDeltaQEnabled = this._reader.ReadFlag();
      }
      this._baseUvAcDeltaQ = this._reader.ReadBits(DeltaDcquantBits);
      this._baseUVAcDeltaQ = DeltaDcquantMin + this._baseUvAcDeltaQ;
      this._uvAcDeltaQEnabled = this._reader.ReadFlag();
      if (this._equalAcDcQ) {
        this._baseUVDcDeltaQ = this._baseUVAcDeltaQ;
      }
    }
  }

  /// <summary>5.4.9, Segment information syntax.</summary>
  private (int[][], int[][]) _SegInfo(int numSegments) {
    for (var i = 0; i < numSegments; ++i) {
      for (var j = 0; j < SegLvlMax; ++j) {
        this._codedFeatureEnabled = this._reader.ReadFlag();
        this._segInfoEnabled[i][j] = (this._codedFeatureEnabled ? 1 : 0);
        var clippedValue = 0;
        if (this._codedFeatureEnabled) {
          var bitsToRead = SegmentationFeatureBits[j];
          var limit = SegmentationFeatureMax[j];
          if (SegmentationFeatureSigned[j] == 1) {
            var n = 1 + bitsToRead;
            this._featureValue = this._reader.ReadSigned(n);
            clippedValue = Clip3(-limit, limit, this._featureValue);
          } else {
            this._featureValue = this._reader.ReadBits(bitsToRead);
            clippedValue = Clip3(0, limit, this._featureValue);
          }
        }
        this._segInfoData[i][j] = clippedValue;
      }
    }
    return (this._segInfoEnabled, this._segInfoData);
  }

  /// <summary>5.4.10, Sequence filter config syntax.</summary>
  private void _SequenceFilterConfig() {
    this._disableLoopfiltersAcrossTiles = this._reader.ReadFlag();
    this._enableCdef = this._reader.ReadFlag();
    this._enableGdf = this._reader.ReadFlag();
    if (this._enableGdf && this._GetSeqSbSize() == Block64x64) {
      this._gdfUnitMatchesSbSize = this._reader.ReadFlag();
    } else {
      this._gdfUnitMatchesSbSize = false;
    }
    this._enableRestoration = this._reader.ReadFlag();
    if (this._enableRestoration) {
      this._lrToolsDisable[0][RestorePcWiener] = (this._reader.ReadFlag() ? 1 : 0);
      this._lrToolsDisable[0][RestoreWienerNonsep] = (this._reader.ReadFlag() ? 1 : 0);
      this._lrToolsDisable[1][RestorePcWiener] = 1;
      this._lrToolsUvPresent = this._reader.ReadFlag();
      if (this._lrToolsUvPresent) {
        this._lrToolsDisable[1][RestoreWienerNonsep] = (this._reader.ReadFlag() ? 1 : 0);
      } else {
        this._lrToolsDisable[1][RestoreWienerNonsep] = this._lrToolsDisable[0][RestoreWienerNonsep];
      }
    }
    this._enableCcso = this._reader.ReadFlag();
    if (this._enableCcso) {
      this._ccsoUnitMatchesSbSize = this._reader.ReadFlag();
    } else {
      this._ccsoUnitMatchesSbSize = false;
    }
    if (this._singlePictureHeaderFlag) {
      this._cdefOnSkipTxfm = CdefOnSkipTxfmAdaptive;
    } else {
      this._cdefOnSkipTxfmAlwaysOn = this._reader.ReadFlag();
      if (this._cdefOnSkipTxfmAlwaysOn) {
        this._cdefOnSkipTxfm = CdefOnSkipTxfmAlwaysOn;
      } else {
        this._cdefOnSkipTxfmDisabled = this._reader.ReadFlag();
        this._cdefOnSkipTxfm = this._cdefOnSkipTxfmDisabled ? CdefOnSkipTxfmDisabled : CdefOnSkipTxfmAdaptive;
      }
    }
    this._dfParBitsMinus2 = this._reader.ReadBits(2);
  }

  /// <summary>5.7, Multi frame header OBU syntax.</summary>
  private void _MultiFrameHeaderObu() {
    this._codedMfhSeqHeaderId = this._reader.ReadUvlc();
    this._mfhIdMinus1 = this._reader.ReadUvlc();
    var mfhId = this._mfhIdMinus1 + 1;
    this._mfhSeqHeaderId[mfhId] = this._codedMfhSeqHeaderId;
    this._mfhTLayerId[mfhId] = this._obuTlayerId;
    this._mfhMLayerId[mfhId] = this._obuMlayerId;
    this._mfhFrameSizePresentFlag[mfhId] = (this._reader.ReadFlag() ? 1 : 0);
    if (this._mfhFrameSizePresentFlag[mfhId] != 0) {
      this._mfhFrameWidthBitsMinus1 = this._reader.ReadBits(4);
      this._mfhFrameHeightBitsMinus1 = this._reader.ReadBits(4);
      var n = this._mfhFrameWidthBitsMinus1 + 1;
      this._mfhFrameWidthMinus1[mfhId] = this._reader.ReadBits(n);
      n = this._mfhFrameHeightBitsMinus1 + 1;
      this._mfhFrameHeightMinus1[mfhId] = this._reader.ReadBits(n);
    }
    this._mfhDeblockingFilterUpdate[mfhId] = (this._reader.ReadFlag() ? 1 : 0);
    if (this._mfhDeblockingFilterUpdate[mfhId] != 0) {
      for (var i = 0; i < 4; ++i) {
        this._mfhApplyDeblockingFilter[mfhId][i] = (this._reader.ReadFlag() ? 1 : 0);
      }
    }
    this._mfhSegInfoPresentFlag[mfhId] = (this._reader.ReadFlag() ? 1 : 0);
    if (this._mfhSegInfoPresentFlag[mfhId] != 0) {
      this._mfhExtSegFlag[mfhId] = (this._reader.ReadFlag() ? 1 : 0);
      this._mfhAllowSegInfoChange[mfhId] = (this._reader.ReadFlag() ? 1 : 0);
      var result1 = this._SegInfo(this._mfhExtSegFlag[mfhId] != 0 ? 16 : 8);
      Copy(result1.Item1, this._mfhFeatureEnabled[mfhId]);
      Copy(result1.Item2, this._mfhFeatureData[mfhId]);
    }
  }
}
