using System;
using System.IO;

namespace FileFormat.Codecs.Vc1;

/// <summary>
/// The block layer of the VC-1 decoder: macroblock quantiser and motion vector differential syntax, DC/AC
/// prediction, coefficient decoding of intra and inter blocks, and the delayed output of reconstructed blocks.
/// </summary>
/// <remarks>Converted from FFmpeg's <c>libavcodec/vc1_block.c</c> (LGPL-2.1-or-later).</remarks>
internal sealed partial class Vc1DecoderContext {

  /// <summary>The value the block functions return for corrupt input (FFmpeg's <c>AVERROR_INVALIDDATA</c>).</summary>
  private const int _ERROR_INVALID_DATA = -1;

  /// <summary>The escape index of the DC differential VLC.</summary>
  private const int _DC_ESCAPE_INDEX = 119;

  /// <summary>Offset tables for interlaced picture MVDATA decoding: [extend][index].</summary>
  private static readonly int[][] _mvdataOffsetTable = [
    [0, 1, 2, 4, 8, 16, 32, 64, 128],
    [0, 1, 3, 7, 15, 31, 63, 127, 255],
  ];

  /// <summary>Maps the block number of a macroblock to its slot in the coefficient store.</summary>
  private static readonly int[] _blockMap = [0, 2, 1, 3, 4, 5];

  /// <summary>Bit counts of the progressive MVDATA offsets.</summary>
  private static readonly int[] _mvdataSizeTable = [0, 2, 3, 4, 5, 8];

  /// <summary>The DC predictor used outside the picture for each DC step size (uint16_t, so the -1 is 65535).</summary>
  private static readonly int[] _iPredDcOuter = [
    65535, 1024, 512, 341, 256, 205, 171, 146, 128,
    114, 102, 93, 85, 79, 73, 68, 64,
    60, 57, 54, 51, 49, 47, 45, 43,
    41, 39, 38, 37, 35, 34, 33,
  ];

  /// <summary>
  /// Per-block coded flags of the luma blocks, used to predict the coded block pattern of I pictures
  /// (mpegvideo <c>coded_block</c>), indexed like <see cref="BlockIndex"/>.
  /// </summary>
  internal Vc1OffsetArray<byte> CodedBlock = null!;

  /// <summary>The quantiser stored for macroblock <paramref name="mbPos"/>, read as the signed value FFmpeg keeps.</summary>
  private int _GetQscale(int mbPos) => (sbyte)this.CurPic!.QscaleTable[mbPos];

  /// <summary>Stores the (possibly negative) quantiser of macroblock <paramref name="mbPos"/> as FFmpeg's int8_t does.</summary>
  private void _SetQscale(int mbPos, int mquant) => this.CurPic!.QscaleTable[mbPos] = unchecked((byte)mquant);

  /// <summary>FFmpeg's <c>(int)((unsigned)value * q * dqscale + 0x20000) &gt;&gt; 18</c> predictor rescaling.</summary>
  private static int _RescalePredictor(int value, int q, int dqscale)
    => unchecked((int)(((uint)value * (uint)q * (uint)dqscale) + 0x20000u)) >> 18;

  /// <summary>Adds <paramref name="delta"/> to an int16_t coefficient with FFmpeg's truncation.</summary>
  private static void _AddTo(short[] block, int index, int delta) => block[index] = unchecked((short)(block[index] + delta));

  /// <summary>
  /// Outputs the reconstructed blocks whose overlap smoothing is complete: one macroblock row and column behind the
  /// decoding position (one column for interlaced frame pictures). Converts <c>vc1_put_blocks_clamped</c>.
  /// </summary>
  private void _PutBlocksClamped(int putSigned) {
    const int blockCount = 6;
    var picture = this.CurPic!;
    var fieldtx = 0;

    // The put pixels loop is one MB row and one MB column behind the decoding loop because pixels can only be put
    // once overlap filtering is done. Interlaced frame pictures only need horizontal overlap filtering, so there the
    // loop is only one column behind.
    if (!this.FirstSliceLine && this.Fcm != FcmIlaceFrame) {
      if (this.MbX != 0) {
        for (var i = 0; i < blockCount; ++i) {
          var isIntra = i > 3
            ? this.MbType[this.BlockIndex[i] - this.BlockWrap[i] - 1]
            : this.MbType[this.BlockIndex[i] - (2 * this.BlockWrap[i]) - 2];
          if (isIntra != 0) {
            var dest = this.Dest[0] + (((i & 2) - 4) * 4 * this.Linesize) + (((i & 1) - 2) * 8);
            this._PutBlockClamped(putSigned, this.TopleftBlkIdx, i,
              i > 3 ? picture.Data[i - 3] : picture.Data[0],
              i > 3 ? this.Dest[i - 3] - (8 * this.UvLinesize) - 8 : dest,
              i > 3 ? this.UvLinesize : this.Linesize);
          }
        }
      }
      if (this.MbX == this.EndMbX - 1) {
        for (var i = 0; i < blockCount; ++i) {
          var isIntra = i > 3
            ? this.MbType[this.BlockIndex[i] - this.BlockWrap[i]]
            : this.MbType[this.BlockIndex[i] - (2 * this.BlockWrap[i])];
          if (isIntra != 0) {
            var dest = this.Dest[0] + (((i & 2) - 4) * 4 * this.Linesize) + ((i & 1) * 8);
            this._PutBlockClamped(putSigned, this.TopBlkIdx, i,
              i > 3 ? picture.Data[i - 3] : picture.Data[0],
              i > 3 ? this.Dest[i - 3] - (8 * this.UvLinesize) : dest,
              i > 3 ? this.UvLinesize : this.Linesize);
          }
        }
      }
    }
    if (this.MbY == this.EndMbY - 1 || this.Fcm == FcmIlaceFrame) {
      if (this.MbX != 0) {
        if (this.Fcm == FcmIlaceFrame)
          fieldtx = this.FieldtxPlane[(this.MbY * this.MbStride) + this.MbX - 1];
        for (var i = 0; i < blockCount; ++i) {
          var isIntra = i > 3 ? this.MbType[this.BlockIndex[i] - 1] : this.MbType[this.BlockIndex[i] - 2];
          if (isIntra != 0) {
            int dest;
            if (fieldtx != 0)
              dest = this.Dest[0] + (((i & 2) >> 1) * this.Linesize) + (((i & 1) - 2) * 8);
            else
              dest = this.Dest[0] + ((i & 2) * 4 * this.Linesize) + (((i & 1) - 2) * 8);
            this._PutBlockClamped(putSigned, this.LeftBlkIdx, i,
              i > 3 ? picture.Data[i - 3] : picture.Data[0],
              i > 3 ? this.Dest[i - 3] - 8 : dest,
              i > 3 ? this.UvLinesize : this.Linesize << fieldtx);
          }
        }
      }
      if (this.MbX == this.EndMbX - 1) {
        if (this.Fcm == FcmIlaceFrame)
          fieldtx = this.FieldtxPlane[(this.MbY * this.MbStride) + this.MbX];
        for (var i = 0; i < blockCount; ++i) {
          if (this.MbType[this.BlockIndex[i]] != 0) {
            int dest;
            if (fieldtx != 0)
              dest = this.Dest[0] + (((i & 2) >> 1) * this.Linesize) + ((i & 1) * 8);
            else
              dest = this.Dest[0] + ((i & 2) * 4 * this.Linesize) + ((i & 1) * 8);
            this._PutBlockClamped(putSigned, this.CurBlkIdx, i,
              i > 3 ? picture.Data[i - 3] : picture.Data[0],
              i > 3 ? this.Dest[i - 3] : dest,
              i > 3 ? this.UvLinesize : this.Linesize << fieldtx);
          }
        }
      }
    }
  }

  /// <summary>Writes block <paramref name="n"/> of coefficient slot <paramref name="blockIndex"/> to the picture, signed or unsigned.</summary>
  private void _PutBlockClamped(int putSigned, int blockIndex, int n, byte[] plane, int offset, int stride) {
    var source = BlockOffset(blockIndex, _blockMap[n]);
    if (putSigned != 0)
      Vc1Dsp.PutSignedPixelsClamped(this.Block, source, plane, offset, stride);
    else
      Vc1Dsp.PutPixelsClamped(this.Block, source, plane, offset, stride);
  }

  /// <summary>Steps a coefficient slot index on by one macroblock, wrapping at <see cref="NAllocatedBlks"/> (FFmpeg's <c>inc_blk_idx</c>).</summary>
  private int _IncBlkIdx(int index) {
    ++index;
    if (index >= this.NAllocatedBlks)
      index = 0;
    return index;
  }

  /// <summary>
  /// Reads the macroblock quantiser (MQDIFF/ABSMQ, or the edge rules of DQPROFILE) when the picture uses
  /// macroblock quantisation, otherwise keeps <paramref name="mquant"/> (FFmpeg's <c>GET_MQUANT</c>, SMPTE 421M 7.1.3.6).
  /// </summary>
  private int _GetMquant(int mquant) {
    if (this.Dquantfrm == 0)
      return mquant;

    var gb = this.Gb;
    var edges = 0;
    if (this.Dqprofile == DqProfileAllMbs) {
      if (this.Dqbilevel != 0) {
        mquant = gb.GetBits1() != 0 ? -this.Altpq : this.Pq;
      } else {
        var mqdiff = gb.GetBits(3);
        if (mqdiff != 7)
          mquant = -this.Pq - mqdiff;
        else
          mquant = -gb.GetBits(5);
      }
    }
    if (this.Dqprofile == DqProfileSingleEdge)
      edges = 1 << this.Dqsbedge;
    else if (this.Dqprofile == DqProfileDoubleEdges)
      edges = (3 << this.Dqsbedge) % 15;
    else if (this.Dqprofile == DqProfileFourEdges)
      edges = 15;
    if ((edges & 1) != 0 && this.MbX == 0)
      mquant = -this.Altpq;
    if ((edges & 2) != 0 && this.MbY == 0)
      mquant = -this.Altpq;
    if ((edges & 4) != 0 && this.MbX == this.MbWidth - 1)
      mquant = -this.Altpq;
    if ((edges & 8) != 0 && this.MbY == (this.MbHeight >> this.FieldMode) - 1)
      mquant = -this.Altpq;
    if (mquant == 0 || mquant > 31 || mquant < -31)
      mquant = 1;
    return mquant;
  }

  /// <summary>
  /// Reads a progressive MVDATA element: the motion vector differential, whether the macroblock has coefficients,
  /// and (through <see cref="MbIntra"/>) whether it is intra (FFmpeg's <c>GET_MVDATA</c>, SMPTE 421M 8.3.5.2).
  /// </summary>
  private void _GetMvdata(out int dmvX, out int dmvY, out int mbHasCoeffs) {
    var gb = this.Gb;
    var index = 1 + gb.GetVlc(Vc1Vlcs.MvDiff[this.MvTableIndex]);
    if (index > 36) {
      mbHasCoeffs = 1;
      index -= 37;
    } else
      mbHasCoeffs = 0;
    this.MbIntra = 0;
    if (index == 0) {
      dmvX = dmvY = 0;
    } else if (index == 35) {
      dmvX = gb.GetBits(this.KX - 1 + this.QuarterSample);
      dmvY = gb.GetBits(this.KY - 1 + this.QuarterSample);
    } else if (index == 36) {
      dmvX = 0;
      dmvY = 0;
      this.MbIntra = 1;
    } else {
      var index1 = index % 6;
      dmvX = _mvdataOffsetTable[1][index1];
      var val = _mvdataSizeTable[index1] - (this.QuarterSample == 0 && index1 == 5 ? 1 : 0);
      if (val > 0) {
        val = gb.GetBits(val);
        var sign = 0 - (val & 1);
        dmvX = (sign ^ ((val >> 1) + dmvX)) - sign;
      }

      index1 = index / 6;
      dmvY = _mvdataOffsetTable[1][index1];
      val = _mvdataSizeTable[index1] - (this.QuarterSample == 0 && index1 == 5 ? 1 : 0);
      if (val > 0) {
        val = gb.GetBits(val);
        var sign = 0 - (val & 1);
        dmvY = (sign ^ ((val >> 1) + dmvY)) - sign;
      }
    }
  }

  /// <summary>Reads an interlaced MVDATA element without a prediction flag (<c>get_mvdata_interlaced</c> with a null <c>pred_flag</c>).</summary>
  private void _GetMvdataInterlaced(out int dmvX, out int dmvY) {
    var unused = 0;
    this._GetMvdataInterlaced(out dmvX, out dmvY, ref unused, false);
  }

  /// <summary>
  /// Reads an interlaced MVDATA element: the motion vector differential and, for two-reference field pictures, the
  /// predictor flag (FFmpeg's <c>get_mvdata_interlaced</c>, SMPTE 421M 10.7.3.6).
  /// </summary>
  private void _GetMvdataInterlaced(out int dmvX, out int dmvY, ref int predFlag, bool hasPredFlag) {
    var gb = this.Gb;
    var esc = this.Numref != 0 ? 125 : 71;
    var extendX = this.Dmvrange & 1;
    var extendY = (this.Dmvrange >> 1) & 1;
    var index = gb.GetVlc(this.ImvVlc!);
    if (index == esc) {
      dmvX = gb.GetBits(this.KX);
      dmvY = gb.GetBits(this.KY);
      if (this.Numref != 0) {
        if (hasPredFlag)
          predFlag = dmvY & 1;
        dmvY = (dmvY + (dmvY & 1)) >> 1;
      }
    } else {
      if (index >= esc)
        throw new InvalidDataException("VC-1 interlaced MVDATA index lies beyond the escape code.");
      var index1 = (index + 1) % 9;
      if (index1 != 0) {
        var val = gb.GetBits(index1 + extendX);
        var sign = 0 - (val & 1);
        dmvX = (sign ^ ((val >> 1) + _mvdataOffsetTable[extendX][index1])) - sign;
      } else
        dmvX = 0;
      index1 = (index + 1) / 9;
      if (index1 > this.Numref) {
        var val = gb.GetBits((index1 >> this.Numref) + extendY);
        var sign = 0 - (val & 1);
        dmvY = (sign ^ ((val >> 1) + _mvdataOffsetTable[extendY][index1 >> this.Numref])) - sign;
      } else
        dmvY = 0;
      if (this.Numref != 0 && hasPredFlag)
        predFlag = index1 & 1;
    }
  }

  /// <summary>
  /// Motion compensation of a progressive B macroblock from its already predicted vectors (FFmpeg's <c>vc1_b_mc</c>;
  /// the differentials it is passed there are unused).
  /// </summary>
  private void _BMc(int direct, int mode) {
    if (direct != 0) {
      this.Mc1Mv(0);
      this.InterpMc();
      return;
    }
    if (mode == BmvTypeInterpolated) {
      this.Mc1Mv(0);
      this.InterpMc();
      return;
    }

    this.Mc1Mv(mode == BmvTypeBackward ? 1 : 0);
  }

  /// <summary>
  /// Predicts the DC coefficient of block <paramref name="n"/> in Simple/Main profile I pictures, from the left (dir 1)
  /// or top (dir 0) neighbour (FFmpeg's <c>vc1_i_pred_dc</c>, SMPTE 421M 8.1.1.6).
  /// </summary>
  private int _IPredDc(int overlap, int pq, int n, out int dcValIndex, out int dir) {
    // wmv3_dc_scale is in fact always used here
    var scale = this.YDcScale;

    var wrap = this.BlockWrap[n];
    var dcVal = this.BlockIndex[n];

    // B A
    // C X
    int c = this.DcVal[dcVal - 1];
    int b = this.DcVal[dcVal - 1 - wrap];
    int a = this.DcVal[dcVal - wrap];

    if (pq < 9 || overlap == 0) {
      // Set outer values
      if (this.FirstSliceLine && n != 2 && n != 3)
        b = a = _iPredDcOuter[scale];
      if (this.MbX == 0 && n != 1 && n != 3)
        b = c = _iPredDcOuter[scale];
    } else {
      // Set outer values
      if (this.FirstSliceLine && n != 2 && n != 3)
        b = a = 0;
      if (this.MbX == 0 && n != 1 && n != 3)
        b = c = 0;
    }

    int pred;
    if (Math.Abs(a - b) <= Math.Abs(b - c)) {
      pred = c;
      dir = 1; // left
    } else {
      pred = a;
      dir = 0; // top
    }

    dcValIndex = dcVal;
    return pred;
  }

  /// <summary>
  /// Predicts the DC coefficient of block <paramref name="n"/> with the neighbours' quantisers rescaled to the current
  /// one (FFmpeg's <c>ff_vc1_pred_dc</c>; its unused overlap and pq arguments are left out).
  /// </summary>
  private int _PredDc(int n, int aAvail, int cAvail, out int dcValIndex, out int dir) {
    var mbPos = this.MbX + (this.MbY * this.MbStride);
    int q2;

    // scale predictors if needed
    var q1 = Math.Abs(this._GetQscale(mbPos));
    var dqscaleIndex = Vc1Data.Wmv3DcScaleTable[q1] - 1;
    if (dqscaleIndex < 0)
      throw new InvalidDataException("VC-1 macroblock quantiser is zero, so its DC predictor cannot be scaled.");

    var wrap = this.BlockWrap[n];
    var dcVal = this.BlockIndex[n];

    // B A
    // C X
    int c = this.DcVal[dcVal - 1];
    int b = this.DcVal[dcVal - 1 - wrap];
    int a = this.DcVal[dcVal - wrap];

    if (cAvail != 0 && n != 1 && n != 3) {
      q2 = Math.Abs(this._GetQscale(mbPos - 1));
      if (q2 != 0 && q2 != q1)
        c = _RescalePredictor(c, Vc1Data.Wmv3DcScaleTable[q2], Vc1Data.Dqscale[dqscaleIndex]);
    }
    if (aAvail != 0 && n != 2 && n != 3) {
      q2 = Math.Abs(this._GetQscale(mbPos - this.MbStride));
      if (q2 != 0 && q2 != q1)
        a = _RescalePredictor(a, Vc1Data.Wmv3DcScaleTable[q2], Vc1Data.Dqscale[dqscaleIndex]);
    }
    if (aAvail != 0 && cAvail != 0 && n != 3) {
      var off = mbPos;
      if (n != 1)
        --off;
      if (n != 2)
        off -= this.MbStride;
      q2 = Math.Abs(this._GetQscale(off));
      if (q2 != 0 && q2 != q1)
        b = _RescalePredictor(b, Vc1Data.Wmv3DcScaleTable[q2], Vc1Data.Dqscale[dqscaleIndex]);
    }

    int pred;
    if (cAvail != 0 && (aAvail == 0 || Math.Abs(a - b) <= Math.Abs(b - c))) {
      pred = c;
      dir = 1; // left
    } else if (aAvail != 0) {
      pred = a;
      dir = 0; // top
    } else {
      pred = 0;
      dir = 1; // left
    }

    dcValIndex = dcVal;
    return pred;
  }

  /// <summary>Predicts and stores the coded flag of luma block <paramref name="n"/> of an I picture (FFmpeg's <c>vc1_coded_block_pred</c>).</summary>
  private int _CodedBlockPred(int n, int diff) {
    var xy = this.BlockIndex[n];
    var wrap = this.B8Stride;

    // B C
    // A X
    int a = this.CodedBlock[xy - 1];
    int b = this.CodedBlock[xy - 1 - wrap];
    int c = this.CodedBlock[xy - wrap];

    var pred = b == c ? a : c;

    // store value
    this.CodedBlock[xy] = (byte)(pred ^ diff);

    return pred ^ diff;
  }

  /// <summary>
  /// Decodes one run/level/last triple of the AC coefficient syntax including the three escape modes; returns a
  /// negative value for an invalid code (FFmpeg's <c>vc1_decode_ac_coeff</c>, SMPTE 421M 8.1.3.4).
  /// </summary>
  private int _DecodeAcCoeff(out int last, out int skip, out int value, int codingset) {
    var gb = this.Gb;
    int run, level, lst, sign;
    last = skip = value = 0;

    var index = gb.GetVlc(Vc1Vlcs.AcCoeffTable[codingset]);
    if (index < 0)
      return index;
    if (index != Vc1Data.AcSizes[codingset] - 1) {
      run = Vc1Data.IndexDecodeTable[codingset][index][0];
      level = Vc1Data.IndexDecodeTable[codingset][index][1];
      lst = index >= Vc1Data.LastDecodeTable[codingset] || gb.BitsLeft < 0 ? 1 : 0;
      sign = gb.GetBits1();
    } else {
      var escape = gb.Decode210();
      if (escape != 2) {
        index = gb.GetVlc(Vc1Vlcs.AcCoeffTable[codingset]);
        if ((uint)index >= (uint)(Vc1Data.AcSizes[codingset] - 1))
          return _ERROR_INVALID_DATA;
        run = Vc1Data.IndexDecodeTable[codingset][index][0];
        level = Vc1Data.IndexDecodeTable[codingset][index][1];
        lst = index >= Vc1Data.LastDecodeTable[codingset] ? 1 : 0;
        if (escape == 0) {
          if (lst != 0)
            level += Vc1Data.LastDeltaLevelTable[codingset][run];
          else
            level += Vc1Data.DeltaLevelTable[codingset][run];
        } else {
          if (lst != 0)
            run += Vc1Data.LastDeltaRunTable[codingset][level] + 1;
          else
            run += Vc1Data.DeltaRunTable[codingset][level] + 1;
        }
        sign = gb.GetBits1();
      } else {
        lst = gb.GetBits1();
        if (this.Esc3LevelLength == 0) {
          if (this.Pq < 8 || this.Dquantfrm != 0) { // table 59
            this.Esc3LevelLength = gb.GetBits(3);
            if (this.Esc3LevelLength == 0)
              this.Esc3LevelLength = gb.GetBits(2) + 8;
          } else { // table 60
            this.Esc3LevelLength = gb.GetUnary(1, 6) + 2;
          }
          this.Esc3RunLength = 3 + gb.GetBits(2);
        }
        run = gb.GetBits(this.Esc3RunLength);
        sign = gb.GetBits1();
        level = gb.GetBits(this.Esc3LevelLength);
      }
    }

    last = lst;
    skip = run;
    value = (level ^ -sign) + sign;

    return 0;
  }

  /// <summary>
  /// Decodes an intra block of a Simple/Main profile I picture: DC differential and prediction, AC coefficients,
  /// AC prediction and dequantisation with the picture quantiser (FFmpeg's <c>vc1_decode_i_block</c>).
  /// </summary>
  private int _DecodeIBlock(short[] block, int blockOff, int n, int coded, int codingset) {
    var gb = this.Gb;

    // Get DC differential
    var dcdiff = gb.GetVlc(Vc1Vlcs.Msmp4Dc[this.DcTableIndex][n >= 4 ? 1 : 0]);
    if (dcdiff != 0) {
      var m = this.Pq == 1 || this.Pq == 2 ? 3 - this.Pq : 0;
      if (dcdiff == _DC_ESCAPE_INDEX) {
        dcdiff = gb.GetBits(8 + m);
      } else {
        if (m != 0)
          dcdiff = (dcdiff << m) + gb.GetBits(m) - ((1 << m) - 1);
      }
      if (gb.GetBits1() != 0)
        dcdiff = -dcdiff;
    }

    // Prediction
    dcdiff += this._IPredDc(this.Overlap, this.Pq, n, out var dcVal, out var dcPredDir);
    this.DcVal[dcVal] = unchecked((short)dcdiff);

    // Store the quantized DC coeff, used for prediction
    block[blockOff] = unchecked((short)(dcdiff * this.YDcScale));

    var acVal = this.BlockIndex[n] * 16;
    var acVal2 = acVal;
    if (dcPredDir != 0) // left
      acVal -= 16;
    else // top
      acVal -= 16 * this.BlockWrap[n];

    var scale = (this.Pq * 2) + this.Halfpq;

    // AC Decoding
    if (coded != 0) {
      var last = 0;
      byte[] zzTable;

      if (this.AcPred != 0) {
        if (dcPredDir == 0)
          zzTable = this.Zz8X8[2];
        else
          zzTable = this.Zz8X8[3];
      } else
        zzTable = this.Zz8X8[1];

      for (var i = 1; last == 0; ++i) {
        var ret = this._DecodeAcCoeff(out last, out var skip, out var value, codingset);
        if (ret < 0)
          return ret;
        i += skip;
        if (i > 63)
          break;
        block[blockOff + zzTable[i]] = unchecked((short)value);
      }

      // apply AC prediction if needed
      if (this.AcPred != 0) {
        int sh;
        if (dcPredDir != 0) { // left
          sh = this.LeftBlkSh;
        } else { // top
          sh = this.TopBlkSh;
          acVal += 8;
        }
        for (var k = 1; k < 8; ++k)
          _AddTo(block, blockOff + (k << sh), this.AcVal[acVal + k]);
      }

      // save AC coeffs for further prediction
      for (var k = 1; k < 8; ++k) {
        this.AcVal[acVal2 + k] = block[blockOff + (k << this.LeftBlkSh)];
        this.AcVal[acVal2 + k + 8] = block[blockOff + (k << this.TopBlkSh)];
      }

      // scale AC coeffs
      for (var k = 1; k < 64; ++k)
        if (block[blockOff + k] != 0) {
          block[blockOff + k] = unchecked((short)(block[blockOff + k] * scale));
          if (this.Pquantizer == 0)
            _AddTo(block, blockOff + k, block[blockOff + k] < 0 ? -this.Pq : this.Pq);
        }
    } else {
      for (var k = 0; k < 16; ++k)
        this.AcVal[acVal2 + k] = 0;

      // apply AC prediction if needed
      if (this.AcPred != 0) {
        int sh;
        if (dcPredDir != 0) { // left
          sh = this.LeftBlkSh;
        } else { // top
          sh = this.TopBlkSh;
          acVal += 8;
          acVal2 += 8;
        }
        for (var k = 0; k < 8; ++k)
          this.AcVal[acVal2 + k] = this.AcVal[acVal + k];
        for (var k = 1; k < 8; ++k) {
          var index = blockOff + (k << sh);
          block[index] = unchecked((short)(this.AcVal[acVal + k] * scale));
          if (this.Pquantizer == 0 && block[index] != 0)
            _AddTo(block, index, block[index] < 0 ? -this.Pq : this.Pq);
        }
      }
    }

    return 0;
  }

  /// <summary>
  /// Decodes an intra block of an Advanced profile I picture with the macroblock quantiser
  /// <paramref name="mquant"/> (FFmpeg's <c>vc1_decode_i_block_adv</c>).
  /// </summary>
  private int _DecodeIBlockAdv(short[] block, int blockOff, int n, int coded, int codingset, int mquant) {
    var gb = this.Gb;
    var aAvail = this.AAvail;
    var cAvail = this.CAvail;
    var usePred = this.AcPred;
    var q2 = 0;
    var mbPos = this.MbX + (this.MbY * this.MbStride);
    var quant = Math.Abs(mquant);

    // Get DC differential
    var dcdiff = gb.GetVlc(Vc1Vlcs.Msmp4Dc[this.DcTableIndex][n >= 4 ? 1 : 0]);
    if (dcdiff != 0) {
      var m = quant == 1 || quant == 2 ? 3 - quant : 0;
      if (dcdiff == _DC_ESCAPE_INDEX) {
        dcdiff = gb.GetBits(8 + m);
      } else {
        if (m != 0)
          dcdiff = (dcdiff << m) + gb.GetBits(m) - ((1 << m) - 1);
      }
      if (gb.GetBits1() != 0)
        dcdiff = -dcdiff;
    }

    // Prediction
    dcdiff += this._PredDc(n, this.AAvail, this.CAvail, out var dcVal, out var dcPredDir);
    this.DcVal[dcVal] = unchecked((short)dcdiff);

    // Store the quantized DC coeff, used for prediction
    block[blockOff] = unchecked((short)(dcdiff * this.YDcScale));

    // check if AC is needed at all
    if (aAvail == 0 && cAvail == 0)
      usePred = 0;

    var scale = (quant * 2) + (mquant < 0 ? 0 : this.Halfpq);

    var acVal = this.BlockIndex[n] * 16;
    var acVal2 = acVal;
    if (dcPredDir != 0) // left
      acVal -= 16;
    else // top
      acVal -= 16 * this.BlockWrap[n];

    var q1 = this._GetQscale(mbPos);
    if (n == 3)
      q2 = q1;
    else if (dcPredDir != 0) {
      if (n == 1)
        q2 = q1;
      else if (cAvail != 0 && mbPos != 0)
        q2 = this._GetQscale(mbPos - 1);
    } else {
      if (n == 2)
        q2 = q1;
      else if (aAvail != 0 && mbPos >= this.MbStride)
        q2 = this._GetQscale(mbPos - this.MbStride);
    }

    // AC Decoding
    if (coded != 0) {
      var last = 0;
      byte[] zzTable;

      if (this.AcPred != 0) {
        if (usePred == 0 && this.Fcm == FcmIlaceFrame) {
          zzTable = this.Zzi8X8;
        } else {
          if (dcPredDir == 0) // top
            zzTable = this.Zz8X8[2];
          else // left
            zzTable = this.Zz8X8[3];
        }
      } else {
        if (this.Fcm != FcmIlaceFrame)
          zzTable = this.Zz8X8[1];
        else
          zzTable = this.Zzi8X8;
      }

      for (var i = 1; last == 0; ++i) {
        var ret = this._DecodeAcCoeff(out last, out var skip, out var value, codingset);
        if (ret < 0)
          return ret;
        i += skip;
        if (i > 63)
          break;
        block[blockOff + zzTable[i]] = unchecked((short)value);
      }

      // apply AC prediction if needed
      if (usePred != 0) {
        int sh;
        if (dcPredDir != 0) { // left
          sh = this.LeftBlkSh;
        } else { // top
          sh = this.TopBlkSh;
          acVal += 8;
        }
        // scale predictors if needed
        q1 = (Math.Abs(q1) * 2) + (q1 < 0 ? 0 : this.Halfpq) - 1;
        if (q1 < 1)
          return _ERROR_INVALID_DATA;
        if (q2 != 0)
          q2 = (Math.Abs(q2) * 2) + (q2 < 0 ? 0 : this.Halfpq) - 1;
        if (q2 != 0 && q1 != q2) {
          for (var k = 1; k < 8; ++k)
            _AddTo(block, blockOff + (k << sh), _RescalePredictor(this.AcVal[acVal + k], q2, Vc1Data.Dqscale[q1 - 1]));
        } else {
          for (var k = 1; k < 8; ++k)
            _AddTo(block, blockOff + (k << sh), this.AcVal[acVal + k]);
        }
      }

      // save AC coeffs for further prediction
      for (var k = 1; k < 8; ++k) {
        this.AcVal[acVal2 + k] = block[blockOff + (k << this.LeftBlkSh)];
        this.AcVal[acVal2 + k + 8] = block[blockOff + (k << this.TopBlkSh)];
      }

      // scale AC coeffs
      for (var k = 1; k < 64; ++k)
        if (block[blockOff + k] != 0) {
          block[blockOff + k] = unchecked((short)(block[blockOff + k] * scale));
          if (this.Pquantizer == 0)
            _AddTo(block, blockOff + k, block[blockOff + k] < 0 ? -quant : quant);
        }
    } else { // no AC coeffs
      for (var k = 0; k < 16; ++k)
        this.AcVal[acVal2 + k] = 0;

      // apply AC prediction if needed
      if (usePred != 0) {
        int sh;
        if (dcPredDir != 0) { // left
          sh = this.LeftBlkSh;
        } else { // top
          sh = this.TopBlkSh;
          acVal += 8;
          acVal2 += 8;
        }
        for (var k = 0; k < 8; ++k)
          this.AcVal[acVal2 + k] = this.AcVal[acVal + k];
        q1 = (Math.Abs(q1) * 2) + (q1 < 0 ? 0 : this.Halfpq) - 1;
        if (q1 < 1)
          return _ERROR_INVALID_DATA;
        if (q2 != 0)
          q2 = (Math.Abs(q2) * 2) + (q2 < 0 ? 0 : this.Halfpq) - 1;
        if (q2 != 0 && q1 != q2) {
          for (var k = 1; k < 8; ++k)
            this.AcVal[acVal2 + k] = unchecked((short)_RescalePredictor(this.AcVal[acVal2 + k], q2, Vc1Data.Dqscale[q1 - 1]));
        }
        for (var k = 1; k < 8; ++k) {
          var index = blockOff + (k << sh);
          block[index] = unchecked((short)(this.AcVal[acVal2 + k] * scale));
          if (this.Pquantizer == 0 && block[index] != 0)
            _AddTo(block, index, block[index] < 0 ? -quant : quant);
        }
      }
    }

    return 0;
  }

  /// <summary>
  /// Decodes an intra block inside a P or B picture (or an interlaced I field/frame), the more general form of
  /// <see cref="_DecodeIBlock"/> with availability-dependent prediction (FFmpeg's <c>vc1_decode_intra_block</c>).
  /// </summary>
  private int _DecodeIntraBlock(short[] block, int blockOff, int n, int coded, int mquant, int codingset) {
    var gb = this.Gb;
    var mbPos = this.MbX + (this.MbY * this.MbStride);
    var aAvail = this.AAvail;
    var cAvail = this.CAvail;
    var usePred = this.AcPred;
    var q2 = 0;
    var quant = Math.Abs(mquant);

    Array.Clear(block, blockOff, 64);

    // Guard against dumb values of mquant (av_clip_uintp2(quant, 5))
    if ((quant & ~31) != 0)
      quant = (~quant >> 31) & 31;

    // Set DC scale - y and c use the same so only y is set
    this.YDcScale = Vc1Data.Wmv3DcScaleTable[quant];

    // Get DC differential
    var dcdiff = gb.GetVlc(Vc1Vlcs.Msmp4Dc[this.DcTableIndex][n >= 4 ? 1 : 0]);
    if (dcdiff != 0) {
      var m = quant == 1 || quant == 2 ? 3 - quant : 0;
      if (dcdiff == _DC_ESCAPE_INDEX) {
        dcdiff = gb.GetBits(8 + m);
      } else {
        if (m != 0)
          dcdiff = (dcdiff << m) + gb.GetBits(m) - ((1 << m) - 1);
      }
      if (gb.GetBits1() != 0)
        dcdiff = -dcdiff;
    }

    // Prediction
    dcdiff += this._PredDc(n, aAvail, cAvail, out var dcVal, out var dcPredDir);
    this.DcVal[dcVal] = unchecked((short)dcdiff);

    // Store the quantized DC coeff, used for prediction
    block[blockOff] = unchecked((short)(dcdiff * this.YDcScale));

    // AC Decoding

    // check if AC is needed at all and adjust direction if needed
    if (aAvail == 0)
      dcPredDir = 1;
    if (cAvail == 0)
      dcPredDir = 0;
    if (aAvail == 0 && cAvail == 0)
      usePred = 0;
    var acVal = this.BlockIndex[n] * 16;
    var acVal2 = acVal;

    var scale = (quant * 2) + (mquant < 0 ? 0 : this.Halfpq);

    if (dcPredDir != 0) // left
      acVal -= 16;
    else // top
      acVal -= 16 * this.BlockWrap[n];

    var q1 = this._GetQscale(mbPos);
    if (dcPredDir != 0 && cAvail != 0 && mbPos != 0)
      q2 = this._GetQscale(mbPos - 1);
    if (dcPredDir == 0 && aAvail != 0 && mbPos >= this.MbStride)
      q2 = this._GetQscale(mbPos - this.MbStride);
    if (dcPredDir != 0 && n == 1)
      q2 = q1;
    if (dcPredDir == 0 && n == 2)
      q2 = q1;
    if (n == 3)
      q2 = q1;

    if (coded != 0) {
      var last = 0;

      for (var i = 1; last == 0; ++i) {
        var ret = this._DecodeAcCoeff(out last, out var skip, out var value, codingset);
        if (ret < 0)
          return ret;
        i += skip;
        if (i > 63)
          break;
        if (this.Fcm == FcmProgressive)
          block[blockOff + this.Zz8X8[0][i]] = unchecked((short)value);
        else {
          if (usePred != 0 && this.Fcm == FcmIlaceFrame) {
            if (dcPredDir == 0) // top
              block[blockOff + this.Zz8X8[2][i]] = unchecked((short)value);
            else // left
              block[blockOff + this.Zz8X8[3][i]] = unchecked((short)value);
          } else {
            block[blockOff + this.Zzi8X8[i]] = unchecked((short)value);
          }
        }
      }

      // apply AC prediction if needed
      if (usePred != 0) {
        // scale predictors if needed
        q1 = (Math.Abs(q1) * 2) + (q1 < 0 ? 0 : this.Halfpq) - 1;
        if (q1 < 1)
          return _ERROR_INVALID_DATA;
        if (q2 != 0)
          q2 = (Math.Abs(q2) * 2) + (q2 < 0 ? 0 : this.Halfpq) - 1;
        if (q2 != 0 && q1 != q2) {
          if (dcPredDir != 0) { // left
            for (var k = 1; k < 8; ++k)
              _AddTo(block, blockOff + (k << this.LeftBlkSh), _RescalePredictor(this.AcVal[acVal + k], q2, Vc1Data.Dqscale[q1 - 1]));
          } else { // top
            for (var k = 1; k < 8; ++k)
              _AddTo(block, blockOff + (k << this.TopBlkSh), _RescalePredictor(this.AcVal[acVal + k + 8], q2, Vc1Data.Dqscale[q1 - 1]));
          }
        } else {
          if (dcPredDir != 0) { // left
            for (var k = 1; k < 8; ++k)
              _AddTo(block, blockOff + (k << this.LeftBlkSh), this.AcVal[acVal + k]);
          } else { // top
            for (var k = 1; k < 8; ++k)
              _AddTo(block, blockOff + (k << this.TopBlkSh), this.AcVal[acVal + k + 8]);
          }
        }
      }

      // save AC coeffs for further prediction
      for (var k = 1; k < 8; ++k) {
        this.AcVal[acVal2 + k] = block[blockOff + (k << this.LeftBlkSh)];
        this.AcVal[acVal2 + k + 8] = block[blockOff + (k << this.TopBlkSh)];
      }

      // scale AC coeffs
      for (var k = 1; k < 64; ++k)
        if (block[blockOff + k] != 0) {
          block[blockOff + k] = unchecked((short)(block[blockOff + k] * scale));
          if (this.Pquantizer == 0)
            _AddTo(block, blockOff + k, block[blockOff + k] < 0 ? -quant : quant);
        }
    } else { // no AC coeffs
      for (var k = 0; k < 16; ++k)
        this.AcVal[acVal2 + k] = 0;
      if (dcPredDir != 0) { // left
        if (usePred != 0) {
          for (var k = 0; k < 8; ++k)
            this.AcVal[acVal2 + k] = this.AcVal[acVal + k];
          q1 = (Math.Abs(q1) * 2) + (q1 < 0 ? 0 : this.Halfpq) - 1;
          if (q1 < 1)
            return _ERROR_INVALID_DATA;
          if (q2 != 0)
            q2 = (Math.Abs(q2) * 2) + (q2 < 0 ? 0 : this.Halfpq) - 1;
          if (q2 != 0 && q1 != q2) {
            for (var k = 1; k < 8; ++k)
              this.AcVal[acVal2 + k] = unchecked((short)_RescalePredictor(this.AcVal[acVal2 + k], q2, Vc1Data.Dqscale[q1 - 1]));
          }
        }
      } else { // top
        if (usePred != 0) {
          for (var k = 0; k < 8; ++k)
            this.AcVal[acVal2 + 8 + k] = this.AcVal[acVal + 8 + k];
          q1 = (Math.Abs(q1) * 2) + (q1 < 0 ? 0 : this.Halfpq) - 1;
          if (q1 < 1)
            return _ERROR_INVALID_DATA;
          if (q2 != 0)
            q2 = (Math.Abs(q2) * 2) + (q2 < 0 ? 0 : this.Halfpq) - 1;
          if (q2 != 0 && q1 != q2) {
            for (var k = 1; k < 8; ++k)
              this.AcVal[acVal2 + k + 8] = unchecked((short)_RescalePredictor(this.AcVal[acVal2 + k + 8], q2, Vc1Data.Dqscale[q1 - 1]));
          }
        }
      }

      // apply AC prediction if needed
      if (usePred != 0) {
        if (dcPredDir != 0) { // left
          for (var k = 1; k < 8; ++k) {
            var index = blockOff + (k << this.LeftBlkSh);
            block[index] = unchecked((short)(this.AcVal[acVal2 + k] * scale));
            if (this.Pquantizer == 0 && block[index] != 0)
              _AddTo(block, index, block[index] < 0 ? -quant : quant);
          }
        } else { // top
          for (var k = 1; k < 8; ++k) {
            var index = blockOff + (k << this.TopBlkSh);
            block[index] = unchecked((short)(this.AcVal[acVal2 + k + 8] * scale));
            if (this.Pquantizer == 0 && block[index] != 0)
              _AddTo(block, index, block[index] < 0 ? -quant : quant);
          }
        }
      }
    }

    return 0;
  }

  /// <summary>
  /// Decodes an inter-coded block: transform type and sub-block pattern, coefficients of each sub-block, and adds the
  /// inverse transform to the prediction at <paramref name="dstOff"/>; returns the 4-bit coded sub-block pattern or a
  /// negative value for corrupt data, and ORs the transform type into <paramref name="ttmbOut"/>
  /// (FFmpeg's <c>vc1_decode_p_block</c>, SMPTE 421M 8.3.6; the grey-only <c>skip_block</c> is always off here).
  /// </summary>
  private int _DecodePBlock(short[] block, int blockOff, int n, int mquant, int ttmb, int firstBlock,
    byte[] dst, int dstOff, int linesize, ref int ttmbOut) {
    var gb = this.Gb;
    int i;
    var subblkpat = 0;
    int off, idx, last;
    var ttblk = ttmb & 7;
    var pat = 0;
    var quant = Math.Abs(mquant);

    Array.Clear(block, blockOff, 64);

    if (ttmb == -1) {
      var ttblkIndex = gb.GetVlc(Vc1Vlcs.Ttblk[this.TtIndex]);
      if (ttblkIndex < 0)
        throw new InvalidDataException("Invalid VC-1 TTBLK code.");
      ttblk = Vc1Data.TtblkToTt[this.TtIndex][ttblkIndex];
    }
    if (ttblk == Tt4X4) {
      subblkpat = ~(gb.GetVlc(Vc1Vlcs.Subblkpat[this.TtIndex]) + 1);
    }
    if (ttblk != Tt8X8 && ttblk != Tt4X4
        && ((this.Ttmbf != 0 || (ttmb != -1 && (ttmb & 8) != 0 && firstBlock == 0))
            || (this.ResRtmFlag == 0 && firstBlock == 0))) {
      subblkpat = gb.Decode012();
      if (subblkpat != 0)
        subblkpat ^= 3; // swap decoded pattern bits
      if (ttblk == Tt8X4Top || ttblk == Tt8X4Bottom)
        ttblk = Tt8X4;
      if (ttblk == Tt4X8Right || ttblk == Tt4X8Left)
        ttblk = Tt4X8;
    }
    var scale = (quant * 2) + (mquant < 0 ? 0 : this.Halfpq);

    // convert transforms like 8X4_TOP to generic TT and SUBBLKPAT
    if (ttblk == Tt8X4Top || ttblk == Tt8X4Bottom) {
      subblkpat = 2 - (ttblk == Tt8X4Top ? 1 : 0);
      ttblk = Tt8X4;
    }
    if (ttblk == Tt4X8Right || ttblk == Tt4X8Left) {
      subblkpat = 2 - (ttblk == Tt4X8Left ? 1 : 0);
      ttblk = Tt4X8;
    }
    switch (ttblk) {
      case Tt8X8:
        pat = 0xF;
        i = 0;
        last = 0;
        while (last == 0) {
          var ret = this._DecodeAcCoeff(out last, out var skip, out var value, this.Codingset2);
          if (ret < 0)
            return ret;
          i += skip;
          if (i > 63)
            break;
          if (this.Fcm == 0)
            idx = this.Zz8X8[0][i++];
          else
            idx = this.Zzi8X8[i++];
          block[blockOff + idx] = unchecked((short)(value * scale));
          if (this.Pquantizer == 0)
            _AddTo(block, blockOff + idx, block[blockOff + idx] < 0 ? -quant : quant);
        }
        if (i == 1)
          this.InvTrans8X8Dc(dst, dstOff, linesize, block, blockOff);
        else {
          this.InvTrans8X8(block, blockOff);
          Vc1Dsp.AddPixelsClamped(block, blockOff, dst, dstOff, linesize);
        }
        break;
      case Tt4X4:
        pat = ~subblkpat & 0xF;
        for (var j = 0; j < 4; ++j) {
          last = subblkpat & (1 << (3 - j));
          i = 0;
          off = ((j & 1) * 4) + ((j & 2) * 16);
          while (last == 0) {
            var ret = this._DecodeAcCoeff(out last, out var skip, out var value, this.Codingset2);
            if (ret < 0)
              return ret;
            i += skip;
            if (i > 15)
              break;
            if (this.Fcm == 0)
              idx = Vc1Data.SimpleProgressive4x4Zz[i++];
            else
              idx = Vc1Data.AdvInterlaced4x4Zz[i++];
            block[blockOff + idx + off] = unchecked((short)(value * scale));
            if (this.Pquantizer == 0)
              _AddTo(block, blockOff + idx + off, block[blockOff + idx + off] < 0 ? -quant : quant);
          }
          if ((subblkpat & (1 << (3 - j))) == 0) {
            var destination = dstOff + ((j & 1) * 4) + ((j & 2) * 2 * linesize);
            if (i == 1)
              this.InvTrans4X4Dc(dst, destination, linesize, block, blockOff + off);
            else
              this.InvTrans4X4(dst, destination, linesize, block, blockOff + off);
          }
        }
        break;
      case Tt8X4:
        pat = ~(((subblkpat & 2) * 6) + ((subblkpat & 1) * 3)) & 0xF;
        for (var j = 0; j < 2; ++j) {
          last = subblkpat & (1 << (1 - j));
          i = 0;
          off = j * 32;
          while (last == 0) {
            var ret = this._DecodeAcCoeff(out last, out var skip, out var value, this.Codingset2);
            if (ret < 0)
              return ret;
            i += skip;
            if (i > 31)
              break;
            if (this.Fcm == 0)
              idx = this.Zz8X4[i++] + off;
            else
              idx = Vc1Data.AdvInterlaced8x4Zz[i++] + off;
            block[blockOff + idx] = unchecked((short)(value * scale));
            if (this.Pquantizer == 0)
              _AddTo(block, blockOff + idx, block[blockOff + idx] < 0 ? -quant : quant);
          }
          if ((subblkpat & (1 << (1 - j))) == 0) {
            var destination = dstOff + (j * 4 * linesize);
            if (i == 1)
              this.InvTrans8X4Dc(dst, destination, linesize, block, blockOff + off);
            else
              this.InvTrans8X4(dst, destination, linesize, block, blockOff + off);
          }
        }
        break;
      case Tt4X8:
        pat = ~(subblkpat * 5) & 0xF;
        for (var j = 0; j < 2; ++j) {
          last = subblkpat & (1 << (1 - j));
          i = 0;
          off = j * 4;
          while (last == 0) {
            var ret = this._DecodeAcCoeff(out last, out var skip, out var value, this.Codingset2);
            if (ret < 0)
              return ret;
            i += skip;
            if (i > 31)
              break;
            if (this.Fcm == 0)
              idx = this.Zz4X8[i++] + off;
            else
              idx = Vc1Data.AdvInterlaced4x8Zz[i++] + off;
            block[blockOff + idx] = unchecked((short)(value * scale));
            if (this.Pquantizer == 0)
              _AddTo(block, blockOff + idx, block[blockOff + idx] < 0 ? -quant : quant);
          }
          if ((subblkpat & (1 << (1 - j))) == 0) {
            var destination = dstOff + (j * 4);
            if (i == 1)
              this.InvTrans4X8Dc(dst, destination, linesize, block, blockOff + off);
            else
              this.InvTrans4X8(dst, destination, linesize, block, blockOff + off);
          }
        }
        break;
    }
    ttmbOut |= ttblk << (n * 4);
    return pat;
  }
}
