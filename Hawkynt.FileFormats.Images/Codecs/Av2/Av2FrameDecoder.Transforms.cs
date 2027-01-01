using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  private int _GetDcQuant(int plane) {
    if (plane == 0) {
      return this._GetQ(this._GetQindex(0, this._segmentId), this._deltaQYDc + this._baseYDcDeltaQ);
    }
    if (plane == 1) {
      return this._GetQ(this._GetQindex(0, this._segmentId), this._deltaQUDc + this._baseUVDcDeltaQ);
    }
    return this._GetQ(this._GetQindex(0, this._segmentId), this._deltaQVDc + this._baseUVDcDeltaQ);
  }

  private int _GetAcQuant(int plane) {
    if (plane == 0) {
      return this._GetQ(this._GetQindex(0, this._segmentId), 0);
    }
    if (plane == 1) {
      return this._GetQ(this._GetQindex(0, this._segmentId), this._deltaQUAc + this._baseUVAcDeltaQ);
    }
    return this._GetQ(this._GetQindex(0, this._segmentId), this._deltaQVAc + this._baseUVAcDeltaQ);
  }

  private void _Reconstruct(int plane, int x, int y, int txSz) {
    var w = TxWidth[txSz];
    var h = TxHeight[txSz];
    if (plane == 0 && this._secTxType != 0) {
      this._SecondaryTransform(txSz);
    }
    this._InverseTransformBlock(plane, txSz);
    for (var i = 0; i < h; ++i) {
      for (var j = 0; j < w; ++j) {
        this._currFrame[plane][y + i][x + j] = (ushort)this._Clip1(this._currFrame[plane][y + i][x + j] + this._residual[i][j]);
      }
    }
  }

  /// <summary>7.14.4, Dequantization process.</summary>
  private void _Dequant(int plane, int txSz) {
    var segLvl = 0L;
    var m = 0L;
    var q2 = 0L;
    long tw = Math.Min(32, TxWidth[txSz]);
    long th = Math.Min(32, TxHeight[txSz]);
    long pels = (long)TxWidth[txSz] * TxHeight[txSz];
    long shift = ((pels > 256 ? 1 : 0)) + ((pels > 1024 ? 1 : 0));
    long useFsc = (this._enableFsc && this._planeTxType == Idtx && plane == 0 && (this._fscMode || this._isInter) ? 1 : 0);
    if (this._allowTcq && plane == 0 && !(this._lossless != 0) && this._GetTxClass(this._planeTxType) == TxClass2d && !(useFsc != 0)) {
      shift += 1;
    }
    long dqDenom = 1 << (int)shift;
    if (tw > 8 || th > 8) {
      if (plane == 0) {
        segLvl = this._qmY[0];
      } else if (plane == 1) {
        segLvl = this._qmU[0];
      } else {
        segLvl = this._qmV[0];
      }
    } else {
      segLvl = this._segQMLevel[plane][this._segmentId];
    }
    long useQm = (this._usingQmatrix && this._planeTxType < Idtx && segLvl < NumCustomQms ? 1 : 0);
    long useUserQm = (useQm != 0 && tw <= 8 && th <= 8 && this._qmDataPresent[(int)segLvl] != 0 ? 1 : 0);
    long dcQ = this._GetDcQuant(plane);
    long acQ = this._GetAcQuant(plane);
    for (var i = 0; i < th; ++i) {
      for (var j = 0; j < tw; ++j) {
        long qc = this._quant[(int)(i * tw + j)];
        if (qc == 0) {
          this._dequant[i][j] = 0;
          continue;
        }
        long q = (i == 0 && j == 0) ? dcQ : acQ;
        if (useQm != 0) {
          if (useUserQm != 0) {
            if (tw < th) {
              m = this._userQm[(int)segLvl][2][plane][i][j];
            } else if (tw > th) {
              m = this._userQm[(int)segLvl][1][plane][i][j];
            } else {
              long qi = (long)i * 8 / th;
              long qj = (long)j * 8 / tw;
              m = this._userQm[(int)segLvl][0][plane][(int)qi][(int)qj];
            }
          } else {
            m = QuantizerMatrix[(int)segLvl][(plane > 0 ? 1 : 0)][(int)(QmOffset[txSz] + i * tw + j)];
          }
          q2 = Round2(q * m, 5);
        } else {
          q2 = q;
        }
        long wideQc = Math.Abs(qc);
        long dqHigh = wideQc * q2;
        long dq = Round2(dqHigh & 0xFFFFFF, QuantTableBits);
        long dq2 = (qc < 0 ? -1 : 1) * (dq / dqDenom);
        this._dequant[i][j] = (int)Clip3((long)(-(1 << (7 + this._bitDepth))), (long)((1 << (7 + this._bitDepth)) - 1), dq2);
      }
    }
  }

  /// <summary>7.14.5, Save dequant process.</summary>
  private void _SaveDequant(int plane, int txSz) {
    var tw = Math.Min(32, TxWidth[txSz]);
    var th = Math.Min(32, TxHeight[txSz]);
    for (var i = 0; i < th; ++i) {
      for (var j = 0; j < tw; ++j) {
        this._saveDequant[plane][i][j] = this._dequant[i][j];
      }
    }
  }

  /// <summary>7.14.6, Get dequant process.</summary>
  private void _GetDequant(int plane, int txSz, int cctxType) {
    var v = 0;
    var cU = 0;
    var cV = 0;
    var tw = Math.Min(32, TxWidth[txSz]);
    var th = Math.Min(32, TxHeight[txSz]);
    for (var i = 0; i < th; ++i) {
      for (var j = 0; j < tw; ++j) {
        if (cctxType == CctxNone) {
          v = this._saveDequant[plane][i][j];
        } else {
          var angle = cctxType - 1;
          if (plane == 1) {
            cU = CctxMtx[angle][0];
            cV = -CctxMtx[angle][1];
          } else {
            cU = CctxMtx[angle][1];
            cV = CctxMtx[angle][0];
          }
          var u = this._saveDequant[1][i][j];
          v = this._saveDequant[2][i][j];
          v = Round2Signed(u * cU + v * cV, CctxPrecBits);
          v = Clip3(-(1 << (this._bitDepth + 7)), (1 << (this._bitDepth + 7)) - 1, v);
        }
        this._dequant[i][j] = v;
      }
    }
  }

  /// <summary>7.15.2.1, 1d inverse transform process.</summary>
  private void _InverseTransform1d(Span<int> src, int txType1D, int sz, int shift, int colTx, Span<int> result) {
    for (var i = 0; i < sz; ++i) {
      var s = 0;
      if (sz == 4) {
        for (var j = 0; j < 4; ++j) {
          if (txType1D == Dct) {
            s += DctKernel4[j][i] * src[j];
          } else if (txType1D == Adst) {
            s += AdstKernel4[j][i] * src[j];
          } else {
            s += FdstKernel4[j][i] * src[j];
          }
        }
      } else if (sz == 8) {
        for (var j = 0; j < 8; ++j) {
          if (txType1D == Dct) {
            s += DctKernel8[j][i] * src[j];
          } else if (txType1D == Adst) {
            s += AdstKernel8[j][i] * src[j];
          } else if (txType1D == Fdst) {
            s += FdstKernel8[j][i] * src[j];
          } else if (txType1D == Ddtx) {
            s += DdtxKernel8[j][i] * src[j];
          } else {
            s += DdtxKernel8[j][7 - i] * src[j];
          }
        }
      } else if (sz == 16) {
        for (var j = 0; j < 16; ++j) {
          if (txType1D == Dct) {
            s += DctKernel16[j][i] * src[j];
          } else if (txType1D == Adst) {
            s += AdstKernel16[j][i] * src[j];
          } else if (txType1D == Fdst) {
            s += FdstKernel16[j][i] * src[j];
          } else if (txType1D == Ddtx) {
            s += DdtxKernel16[j][i] * src[j];
          } else {
            s += DdtxKernel16[j][15 - i] * src[j];
          }
        }
      } else {
        for (var j = 0; j < 32; ++j) {
          s += DctKernel32[j][i] * src[j];
        }
      }
      result[i] = Clip3(-(1 << (this._bitDepth + (colTx != 0 ? 0 : 7))), (1 << (this._bitDepth + (colTx != 0 ? 0 : 7))) - 1, Round2(s, shift));
    }
  }

  /// <summary>7.15.2.2, Inverse Walsh-Hadamard transform process.</summary>
  private void _InverseWht(Span<int> src, int shift, Span<int> result) {
    var a = src[0] >> shift;
    var c = src[1] >> shift;
    var d = src[2] >> shift;
    var b = src[3] >> shift;
    a += c;
    d -= b;
    var e = (a - d) >> 1;
    b = e - b;
    c = e - c;
    a -= b;
    d += c;
    result[0] = a;
    result[1] = b;
    result[2] = c;
    result[3] = d;
  }

  /// <summary>7.15.2.3, Inverse identity transform process.</summary>
  private void _InverseIdentity(Span<int> src, int scale, int sz, int shift, int colTx, Span<int> result) {
    for (var i = 0; i < sz; ++i) {
      result[i] = Clip3(-(1 << (this._bitDepth + (colTx != 0 ? 0 : 7))), (1 << (this._bitDepth + (colTx != 0 ? 0 : 7))) - 1, Round2(src[i] * scale, shift));
    }
  }

  /// <summary>7.15.3, Secondary transform process.</summary>
  private void _SecondaryTransform(int txSz) {
    var n = 0;
    var unusedAngle = 0;
    var kernel = 0;
    var pos = 0;
    var w = Math.Min(32, TxWidth[txSz]);
    var h = Math.Min(32, TxHeight[txSz]);
    var bwl = Math.Min(5, TxWidthLog2[txSz]);
    var large = w >= 8 && h >= 8;
    if (!large) {
      n = Ist4x4Height;
    } else if (txSz == Tx8x8 || this._planeTxType == AdstAdst) {
      n = Ist8x8HeightRed;
    } else {
      n = Ist8x8Height;
    }
    var mode = this._yMode;
    if (this._IsDirectionalMode(mode) != 0) {
      var pAngle = ModeToAngle[mode] + this._angleDeltaY * AngleStep + MrlIndexToDelta[this._mrlIndex];
      (mode, unusedAngle) = this._WideAngleMapping(mode, TxWidth[txSz], TxHeight[txSz], pAngle);
    }
    if (this._isInter) {
      kernel = 0;
    } else if (this._planeTxType == AdstAdst && TxWidth[txSz] >= 8 && TxHeight[txSz] >= 8) {
      kernel = InvMostProbableStxMappingAdst[mode][this._mostProbableStxSet];
    } else {
      kernel = InvMostProbableStxMapping[mode][this._mostProbableStxSet];
    }
    if (this._planeTxType == AdstAdst) {
      kernel += 7;
    }
    var transpose = (mode == HPred || mode == D157Pred || mode == D67Pred || mode == SmoothHPred);
    Copy(this._GetScan(txSz, TxClass2d).AsSpan(0, this._secondaryTransformScanIn.Length), this._secondaryTransformScanIn);
    for (var i = 0; i < n; ++i) {
      pos = this._secondaryTransformScanIn[i];
      var x = pos & (w - 1);
      var y = pos >> bwl;
      this._secondaryTransformCoefs[i] = this._dequant[y][x];
      this._dequant[y][x] = 0;
    }
    var scanBwl = large ? 3 : 2;
    var scanW = 1 << scanBwl;
    Copy(large ? StxScanOrder8x8 : StxScanOrder4x4, this._secondaryTransformScanOut);
    if (large) {
      Copy(StxScanMap[kernel][this._secTxType - 1], this._secondaryTransformScanMap);
    }
    var n2 = large ? Ist8x8Width : Ist4x4Width;
    for (var i = 0; i < n2; ++i) {
      var t = 0;
      for (var j = 0; j < n; ++j) {
        t += this._secondaryTransformCoefs[j] * (large ? Ist8x8Kernel[kernel][this._secTxType - 1][j][i] : Ist4x4Kernel[kernel][this._secTxType - 1][j][i]);
      }
      var v = Round2Signed(t, 7);
      v = Clip3(-(1 << (this._bitDepth + 7)), (1 << (this._bitDepth + 7)) - 1, v);
      if (large) {
        pos = this._secondaryTransformScanOut[this._secondaryTransformScanMap[i]];
      } else {
        pos = this._secondaryTransformScanOut[i];
      }
      var x = pos & (scanW - 1);
      var y = pos >> scanBwl;
      if (transpose) {
        this._dequant[x][y] = v;
      } else {
        this._dequant[y][x] = v;
      }
    }
  }

  /// <summary>7.15.4, 2D inverse transform process.</summary>
  private void _InverseTransformBlock(int plane, int txSz) {
    var adjTxSz = AdjustedTxSize[txSz];
    var w = TxWidth[adjTxSz];
    var h = TxHeight[adjTxSz];
    var pels = w * h;
    var shift = ((pels > 256 ? 1 : 0)) + ((pels > 1024 ? 1 : 0));
    if (this._lossless != 0 && this._planeTxType == Idtx) {
      for (var i = 0; i < h; ++i) {
        for (var j = 0; j < w; ++j) {
          this._residual[i][j] = this._dequant[i][j] >> (3 - shift);
        }
      }
    } else {
      this._MatrixTransform2d(adjTxSz, txSz);
    }
    var useDpcm = plane == 0 ? this._useDpcmY : this._useDpcmUv;
    var mode = plane == 0 ? this._yMode : this._uvMode;
    if (useDpcm) {
      if (mode == VPred) {
        for (var j = 0; j < w; ++j) {
          for (var i = 1; i < h; ++i) {
            this._residual[i][j] += this._residual[i - 1][j];
          }
        }
      } else {
        for (var j = 1; j < w; ++j) {
          for (var i = 0; i < h; ++i) {
            this._residual[i][j] += this._residual[i][j - 1];
          }
        }
      }
    }
    if (adjTxSz != txSz) {
      var w2 = TxWidth[txSz];
      if (w != w2) {
        for (var i = 0; i < h; ++i) {
          for (var j = w - 1; j >= 0; --j) {
            var r = this._residual[i][j];
            this._residual[i][2 * j] = r;
            this._residual[i][2 * j + 1] = r;
          }
        }
      }
      var h2 = TxHeight[txSz];
      if (h != h2) {
        for (var i = h - 1; i >= 0; --i) {
          for (var j = 0; j < w2; ++j) {
            var r = this._residual[i][j];
            this._residual[2 * i][j] = r;
            this._residual[2 * i + 1][j] = r;
          }
        }
      }
    }
  }

  private void _MatrixTransform2d(int adjTxSz, int txSz) {
    var log2W = TxWidthLog2[txSz];
    var log2H = TxHeightLog2[txSz];
    var w = TxWidth[adjTxSz];
    var h = TxHeight[adjTxSz];
    var rowShift = TransformShift[txSz][0];
    var colShift = TransformShift[txSz][1];
    var rowType = this._GetTransform1dType(0, w);
    var colType = this._GetTransform1dType(1, h);
    for (var j = 0; j < w; ++j) {
      this._matrixTransform2dTxRowIn[j] = 0;
    }
    for (var i = 0; i < h; ++i) {
      this._matrixTransform2dTxColIn[i] = 0;
    }
    for (var i = 0; i < Math.Min(h, 32); ++i) {
      for (var j = 0; j < Math.Min(w, 32); ++j) {
        if ((Math.Abs(log2W - log2H) & 1) != 0) {
          this._matrixTransform2dTxRowIn[j] = Round2(this._dequant[i][j] * 2896, 12);
        } else {
          this._matrixTransform2dTxRowIn[j] = this._dequant[i][j];
        }
      }
      if (this._lossless != 0) {
        this._InverseWht(this._matrixTransform2dTxRowIn, 3, this._matrixTransform2dTxRowOut);
      } else if (rowType == Idt) {
        this._InverseIdentity(this._matrixTransform2dTxRowIn, this._GetIdentityScale(log2W), w, rowShift, 0, this._matrixTransform2dTxRowOut);
      } else {
        this._InverseTransform1d(this._matrixTransform2dTxRowIn, rowType, w, rowShift, 0, this._matrixTransform2dTxRowOut);
      }
      for (var j = 0; j < w; ++j) {
        this._matrixTransform2dTxIntermediate[i][j] = this._matrixTransform2dTxRowOut[j];
      }
    }
    for (var j = 0; j < w; ++j) {
      for (var i = 0; i < Math.Min(h, 32); ++i) {
        this._matrixTransform2dTxColIn[i] = this._matrixTransform2dTxIntermediate[i][j];
      }
      if (this._lossless != 0) {
        this._InverseWht(this._matrixTransform2dTxColIn, 0, this._matrixTransform2dTxColOut);
      } else if (colType == Idt) {
        this._InverseIdentity(this._matrixTransform2dTxColIn, this._GetIdentityScale(log2H), h, colShift, 1, this._matrixTransform2dTxColOut);
      } else {
        this._InverseTransform1d(this._matrixTransform2dTxColIn, colType, h, colShift, 1, this._matrixTransform2dTxColOut);
      }
      for (var i = 0; i < h; ++i) {
        this._residual[i][j] = this._matrixTransform2dTxColOut[i];
      }
    }
  }

  /// <summary>7.15.4.1, 2D matrix transform process.</summary>
  private int _GetTransform1dType(int dir, int sz) {
    var useDdt = this._enableInterDdt && !this._useIntrabc && this._isInter;
    var t = Transform1dType[this._planeTxType][dir];
    if (useDdt && (t == Adst || t == Fdst) && sz != 4) {
      return (t == Adst) ? Ddtx : Fddt;
    }
    return t;
  }
}
