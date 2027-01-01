using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  /// <summary>6.19.2.1, Decode tile semantics.</summary>
  private void _ClearLeftContext() {
    for (var i = 0; i < this._miRows; ++i) {
      for (var plane = 0; plane < 3; ++plane) {
        this._leftDcContext[plane][i] = 0;
        this._leftLevelContext[plane][i] = 0;
      }
      this._leftSegPredContext[i] = 0;
    }
    var sbSize4 = Num4x4BlocksHigh[this._sbSize];
    var numSbs = (this._miRows + sbSize4 - 1) / sbSize4;
    for (var i = 0; i < numSbs * sbSize4; ++i) {
      this._leftMiSizes[0][i] = Block256x256;
      this._leftMiSizes[1][i] = Block256x256;
    }
    for (var reference = 0; reference < RefsPerFrame; ++reference) {
      this._warpBankSize[reference] = 0;
      this._warpBankStart[reference] = 0;
    }
    for (var reference = 0; reference < BankRefsPerFrame; ++reference) {
      this._refMvBankSize[reference] = 0;
      this._refMvBankStart[reference] = 0;
    }
  }

  /// <summary>6.19.2.1, Decode tile semantics.</summary>
  private void _ClearAboveContext() {
    for (var i = 0; i < this._miCols; ++i) {
      for (var plane = 0; plane < 3; ++plane) {
        this._aboveDcContext[plane][i] = 0;
        this._aboveLevelContext[plane][i] = 0;
      }
      this._aboveSegPredContext[i] = 0;
    }
    var sbSize4 = Num4x4BlocksWide[this._sbSize];
    var numSbs = (this._miCols + sbSize4 - 1) / sbSize4;
    for (var i = 0; i < numSbs * sbSize4; ++i) {
      this._aboveMiSizes[0][i] = Block256x256;
      this._aboveMiSizes[1][i] = Block256x256;
    }
  }

  private void _DipTransform(Span<int> f) {
    for (var i = 0; i < 8; ++i) {
      for (var j = 0; j < 8; ++j) {
        var c = 0;
        for (var k = 0; k < 11; ++k) {
          c += DipWeights[this._dipMode][i * 8 + j][k] * f[k];
        }
        var v = this._Clip1(Round2(c, 10));
        if (this._dipTranspose) {
          this._dipPred[j][i] = v;
        } else {
          this._dipPred[i][j] = v;
        }
      }
    }
  }

  private void _IntraEdgeFilter(int sz, int strength, int left) {
    if (strength == 0) {
      return;
    }
    for (var i = 0; i < sz; ++i) {
      this._intraEdgeFilterEdge[i] = left != 0 ? this._leftCol[(i - 1) + 16] : this._aboveRow[(i - 1) + 16];
    }
    for (var i = 1; i < sz; ++i) {
      var s = 0;
      for (var j = 0; j < IntraEdgeTaps; ++j) {
        var k = Clip3(0, sz - 1, i - 2 + j);
        s += IntraEdgeKernel[strength - 1][j] * this._intraEdgeFilterEdge[k];
      }
      if (left != 0) {
        this._leftCol[(i - 1) + 16] = (s + 8) >> 4;
      } else {
        this._aboveRow[(i - 1) + 16] = (s + 8) >> 4;
      }
    }
  }

  /// <summary>5.19, Tile group OBU syntax.</summary>
  private void _TileGroupObu(int sz) {
    var startBitPos = this._GetPosition();
    this._isFirstTileGroup = this._reader.ReadFlag();
    if (this._isFirstTileGroup) {
      this._frameHeaderPresentFlag = true;
    } else {
      this._frameHeaderPresentFlag = this._reader.ReadFlag();
    }
    if ((this._seenFrameHeader != 0) == this._isFirstTileGroup) {
      throw new System.IO.InvalidDataException("An AV2 tile group does not belong to the frame before it.");
    }
    if (this._frameHeaderPresentFlag) {
      this._FrameHeader(this._isFirstTileGroup);
    }
    if (this._bruInactive) {
      var headerBits = this._GetPosition() - startBitPos;
      var remainingBits = sz * 8 - headerBits;
      this._TrailingBits(remainingBits);
      return;
    }
    this._numTiles = this._tileCols * this._tileRows;
    this._tileStartAndEndPresentFlag = false;
    if (this._numTiles > 1) {
      this._tileStartAndEndPresentFlag = this._reader.ReadFlag();
    }
    if (this._numTiles == 1 || !this._tileStartAndEndPresentFlag) {
      this._tgStart = 0;
      this._tgEnd = this._numTiles - 1;
    } else {
      var tileBits = this._tileColsLog2 + this._tileRowsLog2;
      this._tgStart = this._reader.ReadBits(tileBits);
      this._tgEnd = this._reader.ReadBits(tileBits);
    }
    if (this._useBru) {
      if (this._numTiles > 1) {
        for (this._tileNum = this._tgStart; this._tileNum <= this._tgEnd; ++this._tileNum) {
          var tileRow = this._tileNum / this._tileCols;
          var tileCol = this._tileNum % this._tileCols;
          this._codedBruTileActive = this._reader.ReadFlag();
          this._bruTileActives[tileRow][tileCol] = (this._codedBruTileActive ? 1 : 0);
        }
      } else {
        this._bruTileActives[0][0] = 1;
      }
    }
    this._ByteAlignment();
    var endBitPos = this._GetPosition();
    var headerBytes = (endBitPos - startBitPos) / 8;
    sz -= headerBytes;
    this._TileGroupPayload(sz);
  }

  /// <summary>5.20.1, General tile group payload syntax.</summary>
  private void _TileGroupPayload(int sz) {
    var tileSize = 0;
    for (this._tileNum = this._tgStart; this._tileNum <= this._tgEnd; ++this._tileNum) {
      var tileRow = this._tileNum / this._tileCols;
      var tileCol = this._tileNum % this._tileCols;
      var lastTile = this._tileNum == this._tgEnd;
      if (lastTile) {
        tileSize = sz;
      } else if (!this._isBridge) {
        this._tileSizeMinus1 = this._reader.ReadLittleEndian(this._tileSizeBytes);
        tileSize = this._tileSizeMinus1 + 1;
        sz -= tileSize + this._tileSizeBytes;
      }
      this._miRowStart = this._miRowStarts[tileRow];
      this._miRowEnd = this._miRowStarts[tileRow + 1];
      this._miColStart = this._miColStarts[tileCol];
      this._miColEnd = this._miColStarts[tileCol + 1];
      this._bruTileActive = this._useBru ? this._bruTileActives[tileRow][tileCol] : 0;
      var align = Num4x4BlocksHigh[this._sbSize];
      var shift = MiHeightLog2[this._sbSize];
      for (var r = this._miRowStart; r < ((this._miRowEnd + align - 1) >> shift) << shift; ++r) {
        for (var c = this._miColStart; c < ((this._miColEnd + align - 1) >> shift) << shift; ++c) {
          this._ibcCoded[r][c] = 0;
        }
      }
      this._currentQIndex = this._baseQIdx;
      if (!this._isBridge) {
        this._InitSymbol(tileSize);
      }
      this._DecodeTile();
      if (!this._isBridge) {
        this._ExitSymbol();
      }
    }
    if (this._tgEnd == this._numTiles - 1) {
      if (!this._isBridge) {
        this._FrameEndUpdateCdf();
      }
      this._DecodeFrameWrapup();
      this._seenFrameHeader = 0;
    }
  }

  /// <summary>5.20.2.1, Decode tile syntax.</summary>
  private void _DecodeTile() {
    this._ClearAboveContext();
    for (var plane = 0; plane < WienerNsPlanes; ++plane) {
      for (var c = 0; c < WienerNsClasses; ++c) {
        for (var i = 0; i < WienerNsChromaCoeffs; ++i) {
          var min = WienerNsTapsMin[(plane != 0 ? 1 : 0)][i];
          var k = WienerNsTapsK[(plane != 0 ? 1 : 0)][i];
          this._refLrWienerNs[plane][c][0][i] = min + ((1 << k) >> 1);
        }
        this._wienerNsPtr[plane][c] = 0;
        this._wienerNsBankSize[plane][c] = 0;
      }
    }
    var sbSize4 = Num4x4BlocksWide[this._sbSize];
    for (var r = this._miRowStart; r < this._miRowEnd; r += sbSize4) {
      this._ClearLeftContext();
      for (var i = 0; i < IbcNumBuffers; ++i) {
        this._ibcBufferValid[i] = 0;
      }
      this._ibcBufferCurRow = r >> (IbcBufferSizeLog2 - MiSizeLog2);
      this._ibcBufferCurCol = 0;
      for (var c = this._miColStart; c < this._miColEnd; c += sbSize4) {
        this._ResetRefmvBank(r, c, sbSize4, r == this._miRowStart);
        this._readDeltas = this._deltaQPresent;
        this._ClearCdef(r, c);
        this._ClearBlockDecodedFlags(r, c, sbSize4);
        if (this._isBridge) {
          this._bruMode = BruInactive;
        } else if (this._bruTileActive != 0) {
          this._bruMode = this._ReadSymbol(Av2CdfLayout.BruMode, 3);
        } else {
          this._bruMode = this._useBru ? BruInactive : BruActive;
        }
        this._bruModes[r][c] = this._bruMode;
        this._regionType = MixedRegion;
        this._treeType = SharedPart;
        this._planeStart = 0;
        this._planeEnd = this._numPlanes;
        this._DecodePartition(r, c, this._sbSize, BlockInvalid, false, true, this._enableExtendedSdp && !this._frameIsIntra);
      }
    }
  }

  /// <summary>5.20.2.2, Reset reference motion vector bank function.</summary>
  private void _ResetRefmvBank(int r, int c, int sbSize4, bool topRow) {
    this._warpBankHits = 0;
    this._refMvBankHits = 0;
    this._refMvRemainHits = 0;
    this._refMvUnitHits = 0;
    if (this._frameIsIntra || topRow) {
      return;
    }
    var rowHits = 0;
    var candRow = r - 1;
    var candCol = c;
    while (candCol < this._miCols && candCol < c + sbSize4 && rowHits < 4) {
      var candCol2 = (candCol >> 1) << 1;
      if (this._isInters[candRow][candCol2] != 0) {
        ++rowHits;
        this._UpdateRefMvBank(this._refFrames[candRow].AsSpan(candCol2 * 2, 2), this._mvs[candRow].AsSpan(candCol2 * 2, 2), this._cwpIdxs[candRow][candCol2], 0);
        if (this._motionModes[candRow][candCol2] >= Localwarp) {
          this._UpdateWarpParamBank(this._refFrames[candRow].AsSpan(candCol2 * 2, 2), this._warpParams[candRow].AsSpan(candCol2 * 2, 2), 1);
        }
      }
      var candSize = this._miSizes[0][candRow][candCol2];
      candCol += Num4x4BlocksWide[candSize];
    }
  }

  /// <summary>5.20.2.3, Clear block decoded flags function.</summary>
  private void _ClearBlockDecodedFlags(int r, int c, int sbSize4) {
    for (var plane = 0; plane < this._numPlanes; ++plane) {
      var subX = (plane > 0) ? this._subsamplingX : 0;
      var subY = (plane > 0) ? this._subsamplingY : 0;
      var sbWidth4 = (this._miColEnd - c) >> subX;
      var sbHeight4 = (this._miRowEnd - r) >> subY;
      for (var y = -1; y <= (sbSize4 >> subY); ++y) {
        for (var x = -1; x <= ((2 * sbSize4) >> subX); ++x) {
          if (y < 0 && x < sbWidth4) {
            this._blockDecoded[plane][y + 1][x + 1] = 1;
          } else if (x < 0 && y < sbHeight4) {
            this._blockDecoded[plane][y + 1][x + 1] = 1;
          } else {
            this._blockDecoded[plane][y + 1][x + 1] = 0;
          }
        }
      }
      this._blockDecoded[plane][(sbSize4 >> subY) + 1][(-1) + 1] = 0;
    }
  }

  /// <summary>5.20.3.1, Decode partition syntax.</summary>
  private void _DecodePartition(int r, int c, int bSize, int parentSize, bool chromaOffset, bool hasChroma, bool extendedSdpAllowed) {
    if (r >= this._miRows || c >= this._miCols) {
      for (var y = 0; y < Num4x4BlocksHigh[bSize]; ++y) {
        for (var x = 0; x < Num4x4BlocksWide[bSize]; ++x) {
          this._ibcCoded[r + y][x + c] = 1;
        }
      }
      var widthChunks = Math.Max(1, BlockWidth[bSize] >> 6);
      var heightChunks = Math.Max(1, BlockHeight[bSize] >> 6);
      for (var chunkY = 0; chunkY < heightChunks; ++chunkY) {
        for (var chunkX = 0; chunkX < widthChunks; ++chunkX) {
          var miRowChunk = r + (chunkY << 4);
          var miColChunk = c + (chunkX << 4);
          this._UpdateIbcBuffers(miRowChunk, miColChunk);
        }
      }
      return;
    }
    if (this._enableSdp && this._treeType == SharedPart && bSize == Block64x64 && this._frameIsIntra) {
      this._treeType = LumaPart;
      this._planeStart = 0;
      this._planeEnd = 1;
      this._DecodePartition(r, c, Block64x64, parentSize, false, true, false);
      this._treeType = ChromaPart;
      this._planeStart = 1;
      this._planeEnd = this._numPlanes;
      this._DecodePartition(r, c, Block64x64, parentSize, false, true, false);
      this._treeType = SharedPart;
      this._planeStart = 0;
      this._planeEnd = this._numPlanes;
      return;
    }
    if (this._sbSize == bSize) {
      this._ReadLr(r, c, this._sbSize);
    }
    this._availU = this._IsInside(r - 1, c);
    this._availL = this._IsInside(r, c - 1);
    var num4x4wide = Num4x4BlocksWide[bSize];
    var halfBlock4x4wide = num4x4wide >> 1;
    var num4x4high = Num4x4BlocksHigh[bSize];
    var halfBlock4x4high = num4x4high >> 1;
    var partition = this._ReadPartition(r, c, bSize, chromaOffset, hasChroma);
    var subSize = PartitionSubsize[partition][bSize];
    var usingSdp = 0;
    if (bSize != this._sbSize && extendedSdpAllowed && this._treeType == SharedPart && this._IsBsizeAllowedForExtendedSdp(bSize, partition) && this._bruMode == BruActive) {
      this._codedRegionType = this._ReadSymbolFlag(Av2CdfLayout.RegionType + this._CtxRegionType(num4x4wide, num4x4high) * 3);
      if ((this._codedRegionType ? 1 : 0) == IntraRegion) {
        this._treeType = LumaPart;
        this._regionType = IntraRegion;
        this._planeStart = 0;
        this._planeEnd = 1;
        usingSdp = 1;
      }
    }
    extendedSdpAllowed = extendedSdpAllowed && BlockWidth[subSize] > 4 && BlockHeight[subSize] > 4;
    if (partition == PartitionHorz3 || partition == PartitionVert3) {
      var subSize2 = HPartitionMidsize[bSize];
      extendedSdpAllowed = extendedSdpAllowed && BlockWidth[subSize2] > 4 && BlockHeight[subSize2] > 4;
    }
    if (this._sbSize == Block128x128) {
      if (bSize == Block128x128) {
        this._allowExtraIBCRange = partition == PartitionHorz || partition == PartitionSplit;
      }
    } else {
      this._allowExtraIBCRange = false;
    }
    if (this._frameIsIntra) {
      if (this._treeType == LumaPart && bSize == Block64x64) {
        this._topLumaHorz = partition == PartitionHorz || partition == PartitionHorz3;
        this._topLumaVert = partition == PartitionVert || partition == PartitionVert3;
        this._topLumaUnevenHorz = partition == PartitionHorz4a || partition == PartitionHorz4b;
        this._topLumaUnevenVert = partition == PartitionVert4a || partition == PartitionVert4b;
        this._chromaFollowsLuma = (partition == PartitionNone) || this._topLumaHorz || this._topLumaVert;
        this._lumaPartitions[r][c] = partition;
      }
      var thisHorz = partition == PartitionHorz || partition == PartitionHorz3 || partition == PartitionHorz4a || partition == PartitionHorz4b;
      var thisVert = partition == PartitionVert || partition == PartitionVert3 || partition == PartitionVert4a || partition == PartitionVert4b;
      if (this._treeType == ChromaPart && bSize == Block64x64) {
        if (this._chromaFollowsLuma || partition == PartitionNone || (this._topLumaHorz || this._topLumaUnevenHorz) && thisHorz || (this._topLumaVert || this._topLumaUnevenVert) && thisVert) {
          this._cflAllowedInSdp = 1;
        } else {
          this._cflAllowedInSdp = 0;
        }
      }
      if (this._treeType == LumaPart && parentSize == Block64x64) {
        if (partition == PartitionNone || (this._topLumaHorz && thisHorz) || (this._topLumaVert && thisVert)) {
          this._chromaFollowsLuma = false;
        }
      }
    }
    if (!chromaOffset && hasChroma) {
      chromaOffset = this._IsChromaOffsetForPartition(partition, bSize) != 0;
      this._chromaMiRow = r;
      this._chromaMiCol = c;
      this._chromaMiSize = bSize;
    }
    if (partition == PartitionNone) {
      this._hasChroma = hasChroma && this._numPlanes > 1 && this._treeType != LumaPart;
      this._DecodeBlock(r, c, subSize);
    } else if (partition == PartitionHorz) {
      this._DecodePartition(r, c, subSize, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r + halfBlock4x4high, c, subSize, bSize, chromaOffset, hasChroma, extendedSdpAllowed);
    } else if (partition == PartitionVert) {
      this._DecodePartition(r, c, subSize, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r, c + halfBlock4x4wide, subSize, bSize, chromaOffset, hasChroma, extendedSdpAllowed);
    } else if (partition == PartitionHorz3) {
      this._DecodePartition(r, c, subSize, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      var middleChroma = bSize == Block8x32 && hasChroma && this._subsamplingX != 0;
      if (middleChroma) {
        this._chromaMiRow = r + (halfBlock4x4high >> 1);
        this._chromaMiCol = c;
        this._chromaMiSize = PartitionSubsize[PartitionHorz][bSize];
      }
      this._DecodePartition(r + (halfBlock4x4high >> 1), c, HPartitionMidsize[bSize], bSize, chromaOffset || middleChroma, hasChroma && !chromaOffset && !middleChroma, extendedSdpAllowed);
      this._DecodePartition(r + (halfBlock4x4high >> 1), c + halfBlock4x4wide, HPartitionMidsize[bSize], bSize, chromaOffset || middleChroma, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r + 3 * (halfBlock4x4high >> 1), c, subSize, bSize, chromaOffset, hasChroma, extendedSdpAllowed);
    } else if (partition == PartitionHorz4a) {
      var bSizeBig = PartitionSubsize[PartitionHorz][bSize];
      var bsizeMed = PartitionSubsize[PartitionHorz][bSizeBig];
      this._DecodePartition(r, c, subSize, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r + (num4x4high >> 3), c, bsizeMed, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r + 3 * (num4x4high >> 3), c, bSizeBig, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r + 7 * (num4x4high >> 3), c, subSize, bSize, chromaOffset, hasChroma, extendedSdpAllowed);
    } else if (partition == PartitionHorz4b) {
      var bSizeBig = PartitionSubsize[PartitionHorz][bSize];
      var bsizeMed = PartitionSubsize[PartitionHorz][bSizeBig];
      this._DecodePartition(r, c, subSize, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r + (num4x4high >> 3), c, bSizeBig, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r + 5 * (num4x4high >> 3), c, bsizeMed, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r + 7 * (num4x4high >> 3), c, subSize, bSize, chromaOffset, hasChroma, extendedSdpAllowed);
    } else if (partition == PartitionVert4a) {
      var bSizeBig = PartitionSubsize[PartitionVert][bSize];
      var bsizeMed = PartitionSubsize[PartitionVert][bSizeBig];
      this._DecodePartition(r, c, subSize, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r, c + (num4x4wide >> 3), bsizeMed, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r, c + 3 * (num4x4wide >> 3), bSizeBig, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r, c + 7 * (num4x4wide >> 3), subSize, bSize, chromaOffset, hasChroma, extendedSdpAllowed);
    } else if (partition == PartitionVert4b) {
      var bSizeBig = PartitionSubsize[PartitionVert][bSize];
      var bsizeMed = PartitionSubsize[PartitionVert][bSizeBig];
      this._DecodePartition(r, c, subSize, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r, c + (num4x4wide >> 3), bSizeBig, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r, c + 5 * (num4x4wide >> 3), bsizeMed, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r, c + 7 * (num4x4wide >> 3), subSize, bSize, chromaOffset, hasChroma, extendedSdpAllowed);
    } else if (partition == PartitionSplit) {
      this._DecodePartition(r, c, subSize, bSize, false, hasChroma, extendedSdpAllowed);
      this._DecodePartition(r, c + halfBlock4x4wide, subSize, bSize, false, hasChroma, extendedSdpAllowed);
      this._DecodePartition(r + halfBlock4x4high, c, subSize, bSize, false, hasChroma, extendedSdpAllowed);
      this._DecodePartition(r + halfBlock4x4high, c + halfBlock4x4wide, subSize, bSize, false, hasChroma, extendedSdpAllowed);
    } else {
      this._DecodePartition(r, c, subSize, bSize, chromaOffset, hasChroma && !chromaOffset, extendedSdpAllowed);
      var middleChroma = bSize == Block32x8 && hasChroma && this._subsamplingY != 0;
      if (middleChroma) {
        this._chromaMiRow = r;
        this._chromaMiCol = c + (halfBlock4x4wide >> 1);
        this._chromaMiSize = PartitionSubsize[PartitionVert][bSize];
      }
      this._DecodePartition(r, c + (halfBlock4x4wide >> 1), HPartitionMidsize[bSize], bSize, chromaOffset || middleChroma, hasChroma && !chromaOffset && !middleChroma, extendedSdpAllowed);
      this._DecodePartition(r + halfBlock4x4high, c + (halfBlock4x4wide >> 1), HPartitionMidsize[bSize], bSize, chromaOffset || middleChroma, hasChroma && !chromaOffset, extendedSdpAllowed);
      this._DecodePartition(r, c + 3 * (halfBlock4x4wide >> 1), subSize, bSize, chromaOffset, hasChroma, extendedSdpAllowed);
    }
    if (this._frameIsIntra && this._treeType == LumaPart && bSize == Block64x64) {
      this._chromaPartitionKnown[r][c] = (this._chromaFollowsLuma ? 1 : 0);
    }
    if (usingSdp != 0) {
      this._treeType = ChromaPart;
      this._hasChroma = true;
      this._planeStart = 1;
      this._planeEnd = this._numPlanes;
      this._chromaMiRow = r;
      this._chromaMiCol = c;
      this._chromaMiSize = bSize;
      this._availU = this._IsInside(r - 1, c);
      this._availL = this._IsInside(r, c - 1);
      this._DecodeBlock(r, c, bSize);
      this._treeType = SharedPart;
      this._planeStart = 0;
      this._planeEnd = this._numPlanes;
      this._regionType = MixedRegion;
    }
  }

  /// <summary>5.20.3.1, Decode partition syntax.</summary>
  private bool _IsBsizeAllowedForExtendedSdp(int bSize, int partition) {
    var bw = BlockWidth[bSize];
    var bh = BlockHeight[bSize];
    return bw <= InterSdpMaxBlockSize && bh <= InterSdpMaxBlockSize && bw >= 8 && bh >= 8 && partition < PartitionHorz4a && partition != PartitionNone;
  }

  /// <summary>5.20.3.2, Read partition syntax.</summary>
  private int _ReadPartition(int r, int c, int bSize, bool chromaOffset, bool hasChroma) {
    var implied = false;
    var partition = 0;
    var numAllowed = 0;
    var nonExtAllowed = 0;
    var extAllowed3 = 0;
    var extAllowed4 = false;
    (implied, partition) = this._PartitionImplied(r, c, bSize);
    var result1 = this._InitAllowedPartitions(r, c, bSize, chromaOffset, hasChroma);
    numAllowed = result1.Item1;
    Copy(result1.Item2, this._readPartitionAllowed);
    if (implied && this._readPartitionAllowed[partition] != 0) {
      return partition;
    }
    if (numAllowed == 1) {
      for (var p = 0; p < ExtPartitionTypes; ++p) {
        if (this._readPartitionAllowed[p] != 0) {
          return p;
        }
      }
    }
    if (this._bruMode != BruActive) {
      return PartitionNone;
    }
    if (this._readPartitionAllowed[PartitionNone] != 0) {
      this._doSplit = this._ReadSymbolFlag(Av2CdfLayout.DoSplit + this._planeStart * 192 + this._CtxDoSplit(r, c, bSize) * 3);
      if (!this._doSplit) {
        return PartitionNone;
      }
    }
    if (this._readPartitionAllowed[PartitionSplit] != 0) {
      this._doSquareSplit = this._ReadSymbolFlag(Av2CdfLayout.DoSquareSplit + this._planeStart * 24 + this._CtxDoSquareSplit(r, c, bSize) * 3);
      if (this._doSquareSplit) {
        return PartitionSplit;
      }
    }
    var rectType = this._RectTypeImpliedByBsize(bSize);
    if (rectType == RectInvalid) {
      var allowHorz = (this._readPartitionAllowed[PartitionHorz] != 0 || this._readPartitionAllowed[PartitionHorz3] != 0 || this._readPartitionAllowed[PartitionHorz4a] != 0 || this._readPartitionAllowed[PartitionHorz4b] != 0);
      var allowVert = (this._readPartitionAllowed[PartitionVert] != 0 || this._readPartitionAllowed[PartitionVert3] != 0 || this._readPartitionAllowed[PartitionVert4a] != 0 || this._readPartitionAllowed[PartitionVert4b] != 0);
      if (!allowHorz) {
        rectType = RectVert;
      } else if (!allowVert) {
        rectType = RectHorz;
      }
    }
    if (rectType == RectInvalid) {
      this._rectType = this._ReadSymbolFlag(Av2CdfLayout.RectType + this._planeStart * 192 + this._CtxRectType(r, c, bSize) * 3);
      rectType = (this._rectType ? 1 : 0);
    }
    if (rectType == RectHorz) {
      nonExtAllowed = this._readPartitionAllowed[PartitionHorz];
      extAllowed3 = this._readPartitionAllowed[PartitionHorz3];
      extAllowed4 = this._readPartitionAllowed[PartitionHorz4a] != 0 || this._readPartitionAllowed[PartitionHorz4b] != 0;
    } else {
      nonExtAllowed = this._readPartitionAllowed[PartitionVert];
      extAllowed3 = this._readPartitionAllowed[PartitionVert3];
      extAllowed4 = this._readPartitionAllowed[PartitionVert4a] != 0 || this._readPartitionAllowed[PartitionVert4b] != 0;
    }
    if (nonExtAllowed != 0 && (extAllowed3 != 0 || extAllowed4)) {
      this._doExtPartition = this._ReadSymbolFlag(Av2CdfLayout.DoExtPartition + this._planeStart * 192 + this._CtxDoExtPartition(r, c, bSize, rectType) * 3);
    } else {
      this._doExtPartition = extAllowed3 != 0 || extAllowed4;
    }
    this._doUneven4wayPartition = false;
    this._uneven4wayPartitionType = false;
    if (this._doExtPartition) {
      if (extAllowed3 != 0 && extAllowed4) {
        this._doUneven4wayPartition = this._ReadSymbolFlag(Av2CdfLayout.DoUneven4wayPartition + this._planeStart * 192 + this._CtxDoExtPartition(r, c, bSize, rectType) * 3);
      } else {
        this._doUneven4wayPartition = extAllowed4;
      }
      if (this._doUneven4wayPartition) {
        this._uneven4wayPartitionType = this._ReadLiteral(1) != 0;
      }
    }
    return RectPartTable[(this._doExtPartition ? 1 : 0)][(this._doUneven4wayPartition ? 1 : 0)][(this._uneven4wayPartitionType ? 1 : 0)][rectType];
  }

  /// <summary>5.20.3.2, Read partition syntax.</summary>
  private bool _BlockCoded(int r, int c) {
    return r < this._miRows && c < this._miCols;
  }

  /// <summary>5.20.3.2, Read partition syntax.</summary>
  private bool _CheckChroma(int bSize) {
    if (this._GetPlaneResidualSize(bSize, 1) == BlockInvalid) {
      return false;
    }
    return (this._treeType == LumaPart && BlockWidth[bSize] >= 64 && BlockHeight[bSize] >= 64);
  }

  /// <summary>5.20.3.2, Read partition syntax.</summary>
  private int _IsChromaOffsetForSubsize(int subSize) {
    if (this._subsamplingY != 0 && MiHeightLog2[subSize] == 0) {
      return 1;
    }
    if (this._subsamplingX != 0 && MiWidthLog2[subSize] == 0) {
      return 1;
    }
    return 0;
  }

  /// <summary>5.20.3.2, Read partition syntax.</summary>
  private int _IsChromaOffsetForPartition(int p, int bSize) {
    if (this._IsChromaOffsetForSubsize(PartitionSubsize[p][bSize]) != 0) {
      return 1;
    }
    if (p == PartitionHorz3) {
      var middleChroma = bSize == Block8x32 && this._subsamplingX != 0;
      if (!middleChroma) {
        if (this._IsChromaOffsetForSubsize(HPartitionMidsize[bSize]) != 0) {
          return 1;
        }
      }
    }
    return 0;
  }

  /// <summary>5.20.3.2, Read partition syntax.</summary>
  private bool _IsPartitionAllowed(int r, int c, int p, int bSize, bool chromaOffset, bool hasChroma, int numPlanes) {
    var subSize = PartitionSubsize[p][bSize];
    if (subSize == BlockInvalid) {
      return false;
    }
    if (!this._frameIsIntra && this._regionType == MixedRegion && subSize == Block4x4) {
      return false;
    }
    var rectType = this._RectTypeImpliedByBsize(bSize);
    if (rectType == RectVert && (p == PartitionHorz || p == PartitionHorz3 || p == PartitionHorz4a || p == PartitionHorz4b)) {
      return false;
    }
    if (rectType == RectHorz && (p == PartitionVert || p == PartitionVert3 || p == PartitionVert4a || p == PartitionVert4b)) {
      return false;
    }
    var bw = BlockWidth[subSize];
    var bh = BlockHeight[subSize];
    if (bw > bh * this._maxPbAspectRatio || bh > bw * this._maxPbAspectRatio) {
      if (p == PartitionNone) {
        return false;
      }
      if (bw >= bh * 8 || bh >= bw * 8) {
        return false;
      }
    }
    var num4x4wide = Num4x4BlocksWide[bSize];
    var num4x4high = Num4x4BlocksHigh[bSize];
    var halfBlock4x4wide = num4x4wide >> 1;
    var halfBlock4x4high = num4x4high >> 1;
    if (hasChroma && this._treeType != ChromaPart) {
      if (!chromaOffset) {
        chromaOffset = this._IsChromaOffsetForPartition(p, bSize) != 0;
      }
    }
    if ((hasChroma && !chromaOffset && this._treeType != LumaPart) || this._CheckChroma(bSize)) {
      if (this._GetPlaneResidualSize(subSize, 1) == BlockInvalid) {
        return false;
      }
    }
    if (p == PartitionHorz3) {
      if (!this._IsExtPartitionAllowed(bSize, RectHorz)) {
        return false;
      }
    } else if (p == PartitionVert3) {
      if (!this._IsExtPartitionAllowed(bSize, RectVert)) {
        return false;
      }
    } else if (p == PartitionHorz4a || p == PartitionHorz4b) {
      if (!this._IsExtPartitionAllowed(bSize, RectHorz) || !this._IsUneven4wayPartitionAllowed(bSize, RectHorz)) {
        return false;
      }
    } else if (p == PartitionVert4a || p == PartitionVert4b) {
      if (!this._IsExtPartitionAllowed(bSize, RectVert) || !this._IsUneven4wayPartitionAllowed(bSize, RectVert)) {
        return false;
      }
    } else if (p == PartitionNone) {
      var hasRows = (r + halfBlock4x4high) < this._miRows;
      var hasCols = (c + halfBlock4x4wide) < this._miCols;
      if ((this._treeType != ChromaPart || bSize != Block8x8) && (!hasRows || !hasCols)) {
        return false;
      }
    }
    if (hasChroma && this._treeType != LumaPart && numPlanes > 1) {
      if (chromaOffset) {
        if (p == PartitionHorz) {
          return this._BlockCoded(r + halfBlock4x4high, c);
        } else if (p == PartitionVert) {
          return this._BlockCoded(r, c + halfBlock4x4wide);
        } else if (p == PartitionHorz3) {
          return this._BlockCoded(r + 3 * (halfBlock4x4high >> 1), c);
        } else if (p == PartitionVert3) {
          return this._BlockCoded(r, c + 3 * (halfBlock4x4wide >> 1));
        } else if (p == PartitionHorz4a || p == PartitionHorz4b) {
          var h4 = Num4x4BlocksHigh[subSize];
          return this._BlockCoded(r + 7 * h4, c);
        } else if (p == PartitionVert4a || p == PartitionVert4b) {
          var w4 = Num4x4BlocksWide[subSize];
          return this._BlockCoded(r, c + 7 * w4);
        }
      }
    }
    return true;
  }

  /// <summary>5.20.3.2, Read partition syntax.</summary>
  private (int, int[]) _InitAllowedPartitions(int r, int c, int bSize, bool chromaOffset, bool hasChroma) {
    var numAllowed = 0;
    for (var p = 0; p < ExtPartitionTypes; ++p) {
      var good = this._IsPartitionAllowed(r, c, p, bSize, chromaOffset, hasChroma, this._numPlanes);
      numAllowed += (good ? 1 : 0);
      this._initAllowedPartitionsAllowed[p] = (good ? 1 : 0);
    }
    if (numAllowed == 0) {
      this._initAllowedPartitionsAllowed[PartitionNone] = 1;
      numAllowed = 1;
    }
    return (numAllowed, this._initAllowedPartitionsAllowed);
  }

  /// <summary>5.20.3.2, Read partition syntax.</summary>
  private int _RectTypeImpliedByBsize(int bSize) {
    if (bSize == Block4x8 || bSize == Block64x128 || bSize == Block128x256 || bSize == Block4x16) {
      return RectHorz;
    }
    if (bSize == Block8x4 || bSize == Block128x64 || bSize == Block256x128 || bSize == Block16x4) {
      return RectVert;
    }
    if (this._treeType == ChromaPart) {
      if (bSize == Block8x16 || bSize == Block8x32) {
        return RectHorz;
      }
      if (bSize == Block16x8 || bSize == Block32x8) {
        return RectVert;
      }
    }
    return RectInvalid;
  }

  /// <summary>5.20.3.2, Read partition syntax.</summary>
  private bool _IsExtPartitionAllowed(int bSize, int rectType) {
    if (!this._enableExtPartitions) {
      return false;
    }
    return this._treeType != ChromaPart || (rectType == RectHorz && BlockHeight[bSize] > 16 && BlockWidth[bSize] > 8) || (rectType == RectVert && BlockWidth[bSize] > 16 && BlockHeight[bSize] > 8);
  }

  /// <summary>5.20.3.2, Read partition syntax.</summary>
  private (bool, int) _PartitionImpliedAtBoundary(int r, int c, int bSize) {
    var numWide4x4 = Num4x4BlocksWide[bSize];
    var numHigh4x4 = Num4x4BlocksHigh[bSize];
    var hasRows = (r + (numHigh4x4 >> 1)) < this._miRows;
    var hasCols = (c + (numWide4x4 >> 1)) < this._miCols;
    if (hasRows && hasCols) {
      return (false, PartitionNone);
    }
    var impliedPartition = PartitionNone;
    if (numWide4x4 == numHigh4x4) {
      impliedPartition = hasRows ? PartitionVert : PartitionHorz;
    } else if (numHigh4x4 > numWide4x4) {
      if (!hasRows) {
        impliedPartition = PartitionHorz;
      } else {
        var subHasCols = (c + (numWide4x4 >> 2)) < this._miCols;
        if (numWide4x4 >= 4 && !subHasCols) {
          impliedPartition = PartitionHorz;
        }
      }
    } else {
      if (!hasCols) {
        impliedPartition = PartitionVert;
      } else {
        var subHasRows = (r + (numHigh4x4 >> 2)) < this._miRows;
        if (numHigh4x4 >= 4 && !subHasRows) {
          impliedPartition = PartitionVert;
        }
      }
    }
    return (impliedPartition != PartitionNone, impliedPartition);
  }
}
