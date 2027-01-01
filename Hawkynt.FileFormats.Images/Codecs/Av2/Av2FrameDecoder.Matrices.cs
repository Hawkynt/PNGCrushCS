using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  /// <summary>5.4.11, User defined QM syntax.</summary>
  private void _UserDefinedQm(int level, int t, int plane) {
    var row = 0;
    var col = 0;
    var txSz = FundamentalTxSize[t];
    var w = TxWidth[txSz];
    var h = TxHeight[txSz];
    if (plane > 0) {
      this._qmCopyFromPreviousPlane = this._reader.ReadFlag();
      if (this._qmCopyFromPreviousPlane) {
        for (var i = 0; i < h; ++i) {
          for (var j = 0; j < w; ++j) {
            this._userQm[level][t][plane][i][j] = this._userQm[level][t][plane - 1][i][j];
          }
        }
        return;
      }
    }
    if (t == 0) {
      this._qm8x8IsSymmetric = this._reader.ReadFlag();
    } else if (t == 2) {
      this._qm4x8IsTransposeOf8x4 = this._reader.ReadFlag();
      if (this._qm4x8IsTransposeOf8x4) {
        for (var i = 0; i < h; ++i) {
          for (var j = 0; j < w; ++j) {
            this._userQm[level][t][plane][i][j] = this._userQm[level][1][plane][j][i];
          }
        }
        return;
      }
    }
    Copy(this._GetScan(txSz, TxClass2d), this._userDefinedQmScan);
    var quant = 32;
    var coefRepeat = 0;
    for (var c = 0; c < w * h; ++c) {
      var pos = this._userDefinedQmScan[c];
      (row, col) = this._GetTxRowCol(pos, txSz);
      if (t == 0 && this._qm8x8IsSymmetric && col > row) {
        quant = this._userQm[level][t][plane][col][row];
        this._userQm[level][t][plane][row][col] = (byte)quant;
      } else if (coefRepeat != 0) {
        this._userQm[level][t][plane][row][col] = (byte)quant;
      } else {
        this._quantDelta = this._reader.ReadSvlc();
        var quant2 = (quant + this._quantDelta) & 255;
        if (quant2 == 0) {
          coefRepeat = 1;
        } else {
          quant = quant2;
        }
        this._userQm[level][t][plane][row][col] = (byte)quant;
      }
    }
  }

  /// <summary>5.4.13, Sequence decoder model info syntax.</summary>
  private void _SeqDecoderModelInfo() {
    this._decoderBufferDelay = this._reader.ReadUvlc();
    this._encoderBufferDelay = this._reader.ReadUvlc();
    this._lowDelayModeFlag = this._reader.ReadFlag();
  }

  /// <summary>5.13, Quantizer Matrix OBU syntax.</summary>
  private void _QuantizerMatrixObu() {
    this._qmBitMap = this._reader.ReadBits(15);
    this._qmChromaInfoPresentFlag = this._reader.ReadFlag();
    var numPlanes = this._qmChromaInfoPresentFlag ? 3 : 1;
    if (this._qmBitMap == 0) {
      for (var level = 0; level < NumCustomQms; ++level) {
        this._qmProtected[level] = 1;
        this._qmNumPlanes[level] = numPlanes;
        this._qmDataPresent[level] = 0;
        this._qmMLayerId[level] = -1;
        this._qmTLayerId[level] = -1;
      }
    } else {
      for (var level = 0; level < 15; ++level) {
        if ((this._qmBitMap & (1 << level)) != 0) {
          this._qmSeen[level] = 1;
          this._qmProtected[level] = 1;
          this._qmNumPlanes[level] = numPlanes;
          this._qmMLayerId[level] = this._obuMlayerId;
          this._qmTLayerId[level] = this._obuTlayerId;
          this._qmDataPresent[level] = 1;
          this._qmIsDefaultFlag = this._reader.ReadFlag();
          if (this._qmIsDefaultFlag) {
            this._qmDataPresent[level] = 0;
          } else {
            for (var t = 0; t < 3; ++t) {
              for (var plane = 0; plane < numPlanes; ++plane) {
                this._UserDefinedQm(level, t, plane);
              }
            }
          }
        }
      }
    }
  }
}
