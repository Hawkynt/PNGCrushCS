using System;
using System.IO;

namespace FileFormat.Codecs.Vc1;

/// <summary>
/// The macroblock layer of the VC-1 decoder: one decoder per picture type and coding mode, and the loops over the
/// macroblocks of a picture or slice.
/// </summary>
/// <remarks>Converted from FFmpeg's <c>libavcodec/vc1_block.c</c> (LGPL-2.1-or-later).</remarks>
internal sealed partial class Vc1DecoderContext {

  /// <summary>
  /// Decodes one macroblock of a progressive P picture: 1MV or 4MV, skipped or coded, with intra blocks among the
  /// inter blocks (FFmpeg's <c>vc1_decode_p_mb</c>, SMPTE 421M 8.3).
  /// </summary>
  private int _DecodePMb() {
    var gb = this.Gb;
    var picture = this.CurPic!;
    var mbPos = this.MbX + (this.MbY * this.MbStride);
    int cbp;
    int mquant;
    var ttmb = this.Ttfrm;

    var mbHasCoeffs = 1;
    int dmvX, dmvY;
    int val;
    var firstBlock = 1;
    int dstIdx, off;
    int skipped, fourmv;
    int blockCbp = 0, pat, blockTt = 0, blockIntra = 0;
    int ret;

    mquant = this.Pq; // lossy initialization

    if (this.MvTypeIsRaw != 0)
      fourmv = gb.GetBits1();
    else
      fourmv = this.MvTypeMbPlane[mbPos];
    if (this.SkipIsRaw != 0)
      skipped = gb.GetBits1();
    else
      skipped = this.MbSkipTable[mbPos];

    if (fourmv == 0) { // 1MV mode
      if (skipped == 0) {
        this._GetMvdata(out dmvX, out dmvY, out mbHasCoeffs);

        if (this.MbIntra != 0) {
          picture.MotionVal[1][this.BlockIndex[0], 0] = 0;
          picture.MotionVal[1][this.BlockIndex[0], 1] = 0;
        }
        picture.MbType[mbPos] = this.MbIntra != 0 ? MbTypeIntra : MbType16X16;
        this.PredMv(0, dmvX, dmvY, 1, this.RangeX, this.RangeY, this.MbType, 0, 0);

        if (this.MbIntra != 0 && mbHasCoeffs == 0) {
          mquant = this._GetMquant(mquant);
          this.AcPred = gb.GetBits1();
          cbp = 0;
        } else if (mbHasCoeffs != 0) {
          if (this.MbIntra != 0)
            this.AcPred = gb.GetBits1();
          cbp = gb.GetVlc(this.CbpcyVlc!);
          mquant = this._GetMquant(mquant);
        } else {
          mquant = this.Pq;
          cbp = 0;
        }
        this._SetQscale(mbPos, mquant);

        if (this.Ttmbf == 0 && this.MbIntra == 0 && mbHasCoeffs != 0)
          ttmb = gb.GetVlc(Vc1Vlcs.Ttmb[this.TtIndex]);
        if (this.MbIntra == 0)
          this.Mc1Mv(0);
        dstIdx = 0;
        for (var i = 0; i < 6; ++i) {
          this.DcVal[this.BlockIndex[i]] = 0;
          dstIdx += i >> 2;
          val = (cbp >> (5 - i)) & 1;
          off = (i & 4) != 0 ? 0 : ((i & 1) * 8) + ((i & 2) * 4 * this.Linesize);
          this.MbType[this.BlockIndex[i]] = (byte)this.MbIntra;
          var blk = BlockOffset(this.CurBlkIdx, _blockMap[i]);
          if (this.MbIntra != 0) {
            // check if prediction blocks A and C are available
            this.AAvail = this.CAvail = 0;
            if (i == 2 || i == 3 || !this.FirstSliceLine)
              this.AAvail = this.MbType[this.BlockIndex[i] - this.BlockWrap[i]];
            if (i == 1 || i == 3 || this.MbX != 0)
              this.CAvail = this.MbType[this.BlockIndex[i] - 1];

            ret = this._DecodeIntraBlock(this.Block, blk, i, val, mquant, (i & 4) != 0 ? this.Codingset2 : this.Codingset);
            if (ret < 0)
              return ret;
            this.InvTrans8X8(this.Block, blk);
            if (this.Rangeredfrm != 0)
              for (var j = 0; j < 64; ++j)
                this.Block[blk + j] = unchecked((short)(this.Block[blk + j] * 2));
            blockCbp |= 0xF << (i << 2);
            blockIntra |= 1 << i;
          } else if (val != 0) {
            pat = this._DecodePBlock(this.Block, blk, i, mquant, ttmb, firstBlock, picture.Data[dstIdx], this.Dest[dstIdx] + off,
              (i & 4) != 0 ? this.UvLinesize : this.Linesize, ref blockTt);
            if (pat < 0)
              return pat;
            blockCbp |= pat << (i << 2);
            if (this.Ttmbf == 0 && ttmb < 8)
              ttmb = -1;
            firstBlock = 0;
          }
        }
      } else { // skipped
        this.MbIntra = 0;
        for (var i = 0; i < 6; ++i) {
          this.MbType[this.BlockIndex[i]] = 0;
          this.DcVal[this.BlockIndex[i]] = 0;
        }
        picture.MbType[mbPos] = MbTypeSkip;
        this._SetQscale(mbPos, 0);
        this.PredMv(0, 0, 0, 1, this.RangeX, this.RangeY, this.MbType, 0, 0);
        this.Mc1Mv(0);
      }
    } else { // 4MV mode
      if (skipped == 0) { // unskipped MB
        int intraCount = 0, codedInter = 0;
        Span<int> isIntra = stackalloc int[6];
        Span<int> isCoded = stackalloc int[6];
        // Get CBPCY
        cbp = gb.GetVlc(this.CbpcyVlc!);
        for (var i = 0; i < 6; ++i) {
          val = (cbp >> (5 - i)) & 1;
          this.DcVal[this.BlockIndex[i]] = 0;
          this.MbIntra = 0;
          if (i < 4) {
            dmvX = dmvY = 0;
            this.MbIntra = 0;
            mbHasCoeffs = 0;
            if (val != 0) {
              this._GetMvdata(out dmvX, out dmvY, out mbHasCoeffs);
            }
            this.PredMv(i, dmvX, dmvY, 0, this.RangeX, this.RangeY, this.MbType, 0, 0);
            if (this.MbIntra == 0)
              this.Mc4MvLuma(i, 0, 0);
            intraCount += this.MbIntra;
            isIntra[i] = this.MbIntra;
            isCoded[i] = mbHasCoeffs;
          }
          if ((i & 4) != 0) {
            isIntra[i] = intraCount >= 3 ? 1 : 0;
            isCoded[i] = val;
          }
          if (i == 4)
            this.Mc4MvChroma(0);
          this.MbType[this.BlockIndex[i]] = (byte)isIntra[i];
          if (codedInter == 0)
            codedInter = (isIntra[i] == 0 ? 1 : 0) & isCoded[i];
        }
        // if there are no coded blocks then don't do anything more
        dstIdx = 0;
        if (intraCount == 0 && codedInter == 0)
          goto End;
        mquant = this._GetMquant(mquant);
        this._SetQscale(mbPos, mquant);
        // test if block is intra and has pred
        {
          var intrapred = 0;
          for (var i = 0; i < 6; ++i)
            if (isIntra[i] != 0) {
              if (((!this.FirstSliceLine || i == 2 || i == 3) && this.MbType[this.BlockIndex[i] - this.BlockWrap[i]] != 0)
                  || ((this.MbX != 0 || i == 1 || i == 3) && this.MbType[this.BlockIndex[i] - 1] != 0)) {
                intrapred = 1;
                break;
              }
            }
          if (intrapred != 0)
            this.AcPred = gb.GetBits1();
          else
            this.AcPred = 0;
        }
        if (this.Ttmbf == 0 && codedInter != 0)
          ttmb = gb.GetVlc(Vc1Vlcs.Ttmb[this.TtIndex]);
        for (var i = 0; i < 6; ++i) {
          dstIdx += i >> 2;
          off = (i & 4) != 0 ? 0 : ((i & 1) * 8) + ((i & 2) * 4 * this.Linesize);
          this.MbIntra = isIntra[i];
          var blk = BlockOffset(this.CurBlkIdx, _blockMap[i]);
          if (isIntra[i] != 0) {
            // check if prediction blocks A and C are available
            this.AAvail = this.CAvail = 0;
            if (i == 2 || i == 3 || !this.FirstSliceLine)
              this.AAvail = this.MbType[this.BlockIndex[i] - this.BlockWrap[i]];
            if (i == 1 || i == 3 || this.MbX != 0)
              this.CAvail = this.MbType[this.BlockIndex[i] - 1];

            ret = this._DecodeIntraBlock(this.Block, blk, i, isCoded[i], mquant, (i & 4) != 0 ? this.Codingset2 : this.Codingset);
            if (ret < 0)
              return ret;
            this.InvTrans8X8(this.Block, blk);
            if (this.Rangeredfrm != 0)
              for (var j = 0; j < 64; ++j)
                this.Block[blk + j] = unchecked((short)(this.Block[blk + j] * 2));
            blockCbp |= 0xF << (i << 2);
            blockIntra |= 1 << i;
          } else if (isCoded[i] != 0) {
            pat = this._DecodePBlock(this.Block, blk, i, mquant, ttmb, firstBlock, picture.Data[dstIdx], this.Dest[dstIdx] + off,
              (i & 4) != 0 ? this.UvLinesize : this.Linesize, ref blockTt);
            if (pat < 0)
              return pat;
            blockCbp |= pat << (i << 2);
            if (this.Ttmbf == 0 && ttmb < 8)
              ttmb = -1;
            firstBlock = 0;
          }
        }
      } else { // skipped MB
        this.MbIntra = 0;
        this._SetQscale(mbPos, 0);
        for (var i = 0; i < 6; ++i) {
          this.MbType[this.BlockIndex[i]] = 0;
          this.DcVal[this.BlockIndex[i]] = 0;
        }
        for (var i = 0; i < 4; ++i) {
          this.PredMv(i, 0, 0, 0, this.RangeX, this.RangeY, this.MbType, 0, 0);
          this.Mc4MvLuma(i, 0, 0);
        }
        this.Mc4MvChroma(0);
        this._SetQscale(mbPos, 0);
      }
    }
  End:
    if (this.Overlap != 0 && this.Pq >= 9)
      this.POverlapFilter();
    this._PutBlocksClamped(1);

    this.Cbp[this.MbX] = (uint)blockCbp;
    this.Ttblk[this.MbX] = blockTt;
    this.IsIntra[this.MbX] = (byte)blockIntra;

    return 0;
  }

  /// <summary>Decodes one macroblock of an interlaced frame P picture (FFmpeg's <c>vc1_decode_p_mb_intfr</c>, SMPTE 421M 10.7).</summary>
  private int _DecodePMbIntfr() {
    var gb = this.Gb;
    var picture = this.CurPic!;
    var mbPos = this.MbX + (this.MbY * this.MbStride);
    var cbp = 0;
    int mquant;
    var ttmb = this.Ttfrm;

    int mbHasCoeffs;
    int dmvX, dmvY;
    int val;
    var firstBlock = 1;
    int dstIdx, off;
    int skipped, fourmv = 0, twomv = 0;
    int blockCbp = 0, pat, blockTt = 0;
    var idxMbmode = 0;
    int mvbp;
    int fieldtx;
    int ret;

    mquant = this.Pq; // Lossy initialization

    if (this.SkipIsRaw != 0)
      skipped = gb.GetBits1();
    else
      skipped = this.MbSkipTable[mbPos];
    if (skipped == 0) {
      idxMbmode = gb.GetVlc(this.MbmodeVlc!);
      if (idxMbmode < 0)
        throw new InvalidDataException("Invalid VC-1 interlaced frame MBMODE code.");
      var mbmode = Vc1Data.MbmodeIntfrp[this.Fourmvswitch][idxMbmode];
      switch (mbmode[0]) {
        // store the motion vector type in a flag (useful later)
        case MvPmodeIntfr4Mv:
          fourmv = 1;
          this.BlkMvType[this.BlockIndex[0]] = 0;
          this.BlkMvType[this.BlockIndex[1]] = 0;
          this.BlkMvType[this.BlockIndex[2]] = 0;
          this.BlkMvType[this.BlockIndex[3]] = 0;
          break;
        case MvPmodeIntfr4MvField:
          fourmv = 1;
          this.BlkMvType[this.BlockIndex[0]] = 1;
          this.BlkMvType[this.BlockIndex[1]] = 1;
          this.BlkMvType[this.BlockIndex[2]] = 1;
          this.BlkMvType[this.BlockIndex[3]] = 1;
          break;
        case MvPmodeIntfr2MvField:
          twomv = 1;
          this.BlkMvType[this.BlockIndex[0]] = 1;
          this.BlkMvType[this.BlockIndex[1]] = 1;
          this.BlkMvType[this.BlockIndex[2]] = 1;
          this.BlkMvType[this.BlockIndex[3]] = 1;
          break;
        case MvPmodeIntfr1Mv:
          this.BlkMvType[this.BlockIndex[0]] = 0;
          this.BlkMvType[this.BlockIndex[1]] = 0;
          this.BlkMvType[this.BlockIndex[2]] = 0;
          this.BlkMvType[this.BlockIndex[3]] = 0;
          break;
      }
      if (mbmode[0] == MvPmodeIntfrIntra) { // intra MB
        for (var i = 0; i < 4; ++i) {
          picture.MotionVal[1][this.BlockIndex[i], 0] = 0;
          picture.MotionVal[1][this.BlockIndex[i], 1] = 0;
        }
        this.IsIntra[this.MbX] = 0x3f; // Set the bitfield to all 1.
        this.MbIntra = 1;
        picture.MbType[mbPos] = MbTypeIntra;
        fieldtx = gb.GetBits1();
        this.FieldtxPlane[mbPos] = (byte)fieldtx;
        mbHasCoeffs = gb.GetBits1();
        if (mbHasCoeffs != 0)
          cbp = 1 + gb.GetVlc(this.CbpcyVlc!);
        this.AcPred = gb.GetBits1();
        this.AcpredPlane[mbPos] = (byte)this.AcPred;
        mquant = this._GetMquant(mquant);
        this._SetQscale(mbPos, mquant);
        // Set DC scale - y and c use the same so only y is set
        this.YDcScale = Vc1Data.Wmv3DcScaleTable[Math.Abs(mquant)];
        dstIdx = 0;
        for (var i = 0; i < 6; ++i) {
          this.AAvail = this.CAvail = 0;
          this.MbType[this.BlockIndex[i]] = 1;
          this.DcVal[this.BlockIndex[i]] = 0;
          dstIdx += i >> 2;
          val = (cbp >> (5 - i)) & 1;
          if (i == 2 || i == 3 || !this.FirstSliceLine)
            this.AAvail = this.MbType[this.BlockIndex[i] - this.BlockWrap[i]];
          if (i == 1 || i == 3 || this.MbX != 0)
            this.CAvail = this.MbType[this.BlockIndex[i] - 1];

          var blk = BlockOffset(this.CurBlkIdx, _blockMap[i]);
          ret = this._DecodeIntraBlock(this.Block, blk, i, val, mquant, (i & 4) != 0 ? this.Codingset2 : this.Codingset);
          if (ret < 0)
            return ret;
          this.InvTrans8X8(this.Block, blk);
          blockCbp |= 0xf << (i << 2);
        }

      } else { // inter MB
        mbHasCoeffs = mbmode[3];
        if (mbHasCoeffs != 0)
          cbp = 1 + gb.GetVlc(this.CbpcyVlc!);
        if (mbmode[0] == MvPmodeIntfr2MvField) {
          this.Twomvbp = gb.GetVlc(this.TwomvbpVlc!);
        } else {
          if (mbmode[0] == MvPmodeIntfr4Mv || mbmode[0] == MvPmodeIntfr4MvField) {
            this.Fourmvbp = gb.GetVlc(this.FourmvbpVlc!);
          }
        }
        this.MbIntra = 0;
        this.IsIntra[this.MbX] = 0;
        for (var i = 0; i < 6; ++i)
          this.MbType[this.BlockIndex[i]] = 0;
        fieldtx = mbmode[1];
        this.FieldtxPlane[mbPos] = (byte)fieldtx;
        // for all motion vector read MVDATA and motion compensate each block
        dstIdx = 0;
        if (fourmv != 0) {
          mvbp = this.Fourmvbp;
          for (var i = 0; i < 4; ++i) {
            dmvX = dmvY = 0;
            if ((mvbp & (8 >> i)) != 0)
              this._GetMvdataInterlaced(out dmvX, out dmvY);
            this.PredMvIntfr(i, dmvX, dmvY, 0, this.RangeX, this.RangeY, 0);
            this.Mc4MvLuma(i, 0, 0);
          }
          this.Mc4MvChroma4(0, 0, 0);
        } else if (twomv != 0) {
          mvbp = this.Twomvbp;
          dmvX = dmvY = 0;
          if ((mvbp & 2) != 0) {
            this._GetMvdataInterlaced(out dmvX, out dmvY);
          }
          this.PredMvIntfr(0, dmvX, dmvY, 2, this.RangeX, this.RangeY, 0);
          this.Mc4MvLuma(0, 0, 0);
          this.Mc4MvLuma(1, 0, 0);
          dmvX = dmvY = 0;
          if ((mvbp & 1) != 0) {
            this._GetMvdataInterlaced(out dmvX, out dmvY);
          }
          this.PredMvIntfr(2, dmvX, dmvY, 2, this.RangeX, this.RangeY, 0);
          this.Mc4MvLuma(2, 0, 0);
          this.Mc4MvLuma(3, 0, 0);
          this.Mc4MvChroma4(0, 0, 0);
        } else {
          mvbp = mbmode[2];
          dmvX = dmvY = 0;
          if (mvbp != 0) {
            this._GetMvdataInterlaced(out dmvX, out dmvY);
          }
          this.PredMvIntfr(0, dmvX, dmvY, 1, this.RangeX, this.RangeY, 0);
          this.Mc1Mv(0);
        }
        if (cbp != 0)
          mquant = this._GetMquant(mquant); // p. 227
        this._SetQscale(mbPos, mquant);
        if (this.Ttmbf == 0 && cbp != 0)
          ttmb = gb.GetVlc(Vc1Vlcs.Ttmb[this.TtIndex]);
        for (var i = 0; i < 6; ++i) {
          this.DcVal[this.BlockIndex[i]] = 0;
          dstIdx += i >> 2;
          val = (cbp >> (5 - i)) & 1;
          if (fieldtx == 0)
            off = (i & 4) != 0 ? 0 : ((i & 1) * 8) + ((i & 2) * 4 * this.Linesize);
          else
            off = (i & 4) != 0 ? 0 : ((i & 1) * 8) + ((i > 1 ? 1 : 0) * this.Linesize);
          if (val != 0) {
            pat = this._DecodePBlock(this.Block, BlockOffset(this.CurBlkIdx, _blockMap[i]), i, mquant, ttmb, firstBlock,
              picture.Data[dstIdx], this.Dest[dstIdx] + off,
              (i & 4) != 0 ? this.UvLinesize : this.Linesize << fieldtx, ref blockTt);
            if (pat < 0)
              return pat;
            blockCbp |= pat << (i << 2);
            if (this.Ttmbf == 0 && ttmb < 8)
              ttmb = -1;
            firstBlock = 0;
          }
        }
      }
    } else { // skipped
      this.MbIntra = 0;
      this.IsIntra[this.MbX] = 0;
      for (var i = 0; i < 6; ++i) {
        this.MbType[this.BlockIndex[i]] = 0;
        this.DcVal[this.BlockIndex[i]] = 0;
      }
      picture.MbType[mbPos] = MbTypeSkip;
      this._SetQscale(mbPos, 0);
      this.BlkMvType[this.BlockIndex[0]] = 0;
      this.BlkMvType[this.BlockIndex[1]] = 0;
      this.BlkMvType[this.BlockIndex[2]] = 0;
      this.BlkMvType[this.BlockIndex[3]] = 0;
      this.PredMvIntfr(0, 0, 0, 1, this.RangeX, this.RangeY, 0);
      this.Mc1Mv(0);
      this.FieldtxPlane[mbPos] = 0;
    }
    if (this.Overlap != 0 && this.Pq >= 9)
      this.POverlapFilter();
    this._PutBlocksClamped(1);

    this.Cbp[this.MbX] = (uint)blockCbp;
    this.Ttblk[this.MbX] = blockTt;

    return 0;
  }

  /// <summary>Decodes one macroblock of an interlaced field P picture (FFmpeg's <c>vc1_decode_p_mb_intfi</c>, SMPTE 421M 10.7).</summary>
  private int _DecodePMbIntfi() {
    var gb = this.Gb;
    var picture = this.CurPic!;
    var mbPos = this.MbX + (this.MbY * this.MbStride);
    var cbp = 0;
    int mquant;
    var ttmb = this.Ttfrm;

    int mbHasCoeffs;
    int dmvX, dmvY;
    int val;
    var firstBlock = 1;
    int dstIdx, off;
    var predFlag = 0;
    int blockCbp = 0, pat, blockTt = 0;
    int idxMbmode;
    int ret;

    mquant = this.Pq; // Lossy initialization

    idxMbmode = gb.GetVlc(this.MbmodeVlc!);
    if (idxMbmode <= 1) { // intra MB
      this.IsIntra[this.MbX] = 0x3f; // Set the bitfield to all 1.
      this.MbIntra = 1;
      picture.MotionVal[1][this.BlockIndex[0] + this.BlocksOff, 0] = 0;
      picture.MotionVal[1][this.BlockIndex[0] + this.BlocksOff, 1] = 0;
      picture.MbType[mbPos + this.MbOff] = MbTypeIntra;
      mquant = this._GetMquant(mquant);
      this._SetQscale(mbPos, mquant);
      // Set DC scale - y and c use the same so only y is set
      this.YDcScale = Vc1Data.Wmv3DcScaleTable[Math.Abs(mquant)];
      this.AcPred = gb.GetBits1();
      this.AcpredPlane[mbPos] = (byte)this.AcPred;
      mbHasCoeffs = idxMbmode & 1;
      if (mbHasCoeffs != 0)
        cbp = 1 + gb.GetVlc(this.CbpcyVlc!);
      dstIdx = 0;
      for (var i = 0; i < 6; ++i) {
        this.AAvail = this.CAvail = 0;
        this.MbType[this.BlockIndex[i]] = 1;
        this.DcVal[this.BlockIndex[i]] = 0;
        dstIdx += i >> 2;
        val = (cbp >> (5 - i)) & 1;
        if (i == 2 || i == 3 || !this.FirstSliceLine)
          this.AAvail = this.MbType[this.BlockIndex[i] - this.BlockWrap[i]];
        if (i == 1 || i == 3 || this.MbX != 0)
          this.CAvail = this.MbType[this.BlockIndex[i] - 1];

        var blk = BlockOffset(this.CurBlkIdx, _blockMap[i]);
        ret = this._DecodeIntraBlock(this.Block, blk, i, val, mquant, (i & 4) != 0 ? this.Codingset2 : this.Codingset);
        if (ret < 0)
          return ret;
        this.InvTrans8X8(this.Block, blk);
        blockCbp |= 0xf << (i << 2);
      }
    } else {
      this.MbIntra = 0;
      this.IsIntra[this.MbX] = 0;
      picture.MbType[mbPos + this.MbOff] = MbType16X16;
      for (var i = 0; i < 6; ++i)
        this.MbType[this.BlockIndex[i]] = 0;
      if (idxMbmode <= 5) { // 1-MV
        dmvX = dmvY = predFlag = 0;
        if ((idxMbmode & 1) != 0) {
          this._GetMvdataInterlaced(out dmvX, out dmvY, ref predFlag, true);
        }
        this.PredMv(0, dmvX, dmvY, 1, this.RangeX, this.RangeY, this.MbType, predFlag, 0);
        this.Mc1Mv(0);
        mbHasCoeffs = (idxMbmode & 2) == 0 ? 1 : 0;
      } else { // 4-MV
        this.Fourmvbp = gb.GetVlc(this.FourmvbpVlc!);
        for (var i = 0; i < 4; ++i) {
          dmvX = dmvY = predFlag = 0;
          if ((this.Fourmvbp & (8 >> i)) != 0)
            this._GetMvdataInterlaced(out dmvX, out dmvY, ref predFlag, true);
          this.PredMv(i, dmvX, dmvY, 0, this.RangeX, this.RangeY, this.MbType, predFlag, 0);
          this.Mc4MvLuma(i, 0, 0);
        }
        this.Mc4MvChroma(0);
        mbHasCoeffs = idxMbmode & 1;
      }
      if (mbHasCoeffs != 0)
        cbp = 1 + gb.GetVlc(this.CbpcyVlc!);
      if (cbp != 0) {
        mquant = this._GetMquant(mquant);
      }
      this._SetQscale(mbPos, mquant);
      if (this.Ttmbf == 0 && cbp != 0) {
        ttmb = gb.GetVlc(Vc1Vlcs.Ttmb[this.TtIndex]);
      }
      dstIdx = 0;
      for (var i = 0; i < 6; ++i) {
        this.DcVal[this.BlockIndex[i]] = 0;
        dstIdx += i >> 2;
        val = (cbp >> (5 - i)) & 1;
        off = (i & 4) != 0 ? 0 : ((i & 1) * 8) + ((i & 2) * 4 * this.Linesize);
        if (val != 0) {
          pat = this._DecodePBlock(this.Block, BlockOffset(this.CurBlkIdx, _blockMap[i]), i, mquant, ttmb, firstBlock,
            picture.Data[dstIdx], this.Dest[dstIdx] + off,
            (i & 4) != 0 ? this.UvLinesize : this.Linesize, ref blockTt);
          if (pat < 0)
            return pat;
          blockCbp |= pat << (i << 2);
          if (this.Ttmbf == 0 && ttmb < 8)
            ttmb = -1;
          firstBlock = 0;
        }
      }
    }
    if (this.Overlap != 0 && this.Pq >= 9)
      this.POverlapFilter();
    this._PutBlocksClamped(1);

    this.Cbp[this.MbX] = (uint)blockCbp;
    this.Ttblk[this.MbX] = blockTt;

    return 0;
  }

  /// <summary>Decodes one macroblock of a progressive B picture (FFmpeg's <c>vc1_decode_b_mb</c>, SMPTE 421M 8.4).</summary>
  private int _DecodeBMb() {
    var gb = this.Gb;
    var picture = this.CurPic!;
    var mbPos = this.MbX + (this.MbY * this.MbStride);
    var cbp = 0;
    int mquant;
    var ttmb = this.Ttfrm;
    var mbHasCoeffs = 0;
    int val;
    var firstBlock = 1;
    int dstIdx, off;
    int skipped, direct;
    var dmvX = new int[2];
    var dmvY = new int[2];
    var bmvtype = BmvTypeBackward;
    int ret;

    mquant = this.Pq; // lossy initialization
    this.MbIntra = 0;

    if (this.DmbIsRaw != 0)
      direct = gb.GetBits1();
    else
      direct = this.DirectMbPlane[mbPos];
    if (this.SkipIsRaw != 0)
      skipped = gb.GetBits1();
    else
      skipped = this.MbSkipTable[mbPos];

    dmvX[0] = dmvX[1] = dmvY[0] = dmvY[1] = 0;
    for (var i = 0; i < 6; ++i) {
      this.MbType[this.BlockIndex[i]] = 0;
      this.DcVal[this.BlockIndex[i]] = 0;
    }
    this._SetQscale(mbPos, 0);

    if (direct == 0) {
      if (skipped == 0) {
        this._GetMvdata(out dmvX[0], out dmvY[0], out mbHasCoeffs);
        dmvX[1] = dmvX[0];
        dmvY[1] = dmvY[0];
      }
      if (skipped != 0 || this.MbIntra == 0) {
        bmvtype = gb.Decode012();
        switch (bmvtype) {
          case 0:
            bmvtype = this.Bfraction >= BFractionDen / 2 ? BmvTypeBackward : BmvTypeForward;
            break;
          case 1:
            bmvtype = this.Bfraction >= BFractionDen / 2 ? BmvTypeForward : BmvTypeBackward;
            break;
          case 2:
            bmvtype = BmvTypeInterpolated;
            dmvX[0] = dmvY[0] = 0;
            break;
        }
      }
    }
    for (var i = 0; i < 6; ++i)
      this.MbType[this.BlockIndex[i]] = (byte)this.MbIntra;

    if (skipped != 0) {
      if (direct != 0)
        bmvtype = BmvTypeInterpolated;
      this.PredBMv(dmvX, dmvY, direct, bmvtype);
      this._BMc(direct, bmvtype);
      return 0;
    }
    if (direct != 0) {
      cbp = gb.GetVlc(this.CbpcyVlc!);
      mquant = this._GetMquant(mquant);
      this.MbIntra = 0;
      this._SetQscale(mbPos, mquant);
      if (this.Ttmbf == 0)
        ttmb = gb.GetVlc(Vc1Vlcs.Ttmb[this.TtIndex]);
      dmvX[0] = dmvY[0] = dmvX[1] = dmvY[1] = 0;
      this.PredBMv(dmvX, dmvY, direct, bmvtype);
      this._BMc(direct, bmvtype);
    } else {
      if (mbHasCoeffs == 0 && this.MbIntra == 0) {
        // no coded blocks - effectively skipped
        this.PredBMv(dmvX, dmvY, direct, bmvtype);
        this._BMc(direct, bmvtype);
        return 0;
      }
      if (this.MbIntra != 0 && mbHasCoeffs == 0) {
        mquant = this._GetMquant(mquant);
        this._SetQscale(mbPos, mquant);
        this.AcPred = gb.GetBits1();
        cbp = 0;
        this.PredBMv(dmvX, dmvY, direct, bmvtype);
      } else {
        if (bmvtype == BmvTypeInterpolated) {
          this._GetMvdata(out dmvX[0], out dmvY[0], out mbHasCoeffs);
          if (mbHasCoeffs == 0) {
            // interpolated skipped block
            this.PredBMv(dmvX, dmvY, direct, bmvtype);
            this._BMc(direct, bmvtype);
            return 0;
          }
        }
        this.PredBMv(dmvX, dmvY, direct, bmvtype);
        if (this.MbIntra == 0) {
          this._BMc(direct, bmvtype);
        }
        if (this.MbIntra != 0)
          this.AcPred = gb.GetBits1();
        cbp = gb.GetVlc(this.CbpcyVlc!);
        mquant = this._GetMquant(mquant);
        this._SetQscale(mbPos, mquant);
        if (this.Ttmbf == 0 && this.MbIntra == 0 && mbHasCoeffs != 0)
          ttmb = gb.GetVlc(Vc1Vlcs.Ttmb[this.TtIndex]);
      }
    }
    dstIdx = 0;
    var unusedTt = 0;
    for (var i = 0; i < 6; ++i) {
      this.DcVal[this.BlockIndex[i]] = 0;
      dstIdx += i >> 2;
      val = (cbp >> (5 - i)) & 1;
      off = (i & 4) != 0 ? 0 : ((i & 1) * 8) + ((i & 2) * 4 * this.Linesize);
      this.MbType[this.BlockIndex[i]] = (byte)this.MbIntra;
      if (this.MbIntra != 0) {
        // check if prediction blocks A and C are available
        this.AAvail = this.CAvail = 0;
        if (i == 2 || i == 3 || !this.FirstSliceLine)
          this.AAvail = this.MbType[this.BlockIndex[i] - this.BlockWrap[i]];
        if (i == 1 || i == 3 || this.MbX != 0)
          this.CAvail = this.MbType[this.BlockIndex[i] - 1];

        ret = this._DecodeIntraBlock(this.Blk, 0, i, val, mquant, (i & 4) != 0 ? this.Codingset2 : this.Codingset);
        if (ret < 0)
          return ret;
        this.InvTrans8X8(this.Blk, 0);
        if (this.Rangeredfrm != 0)
          for (var j = 0; j < 64; ++j)
            this.Blk[j] = unchecked((short)(this.Blk[j] * 2));
        Vc1Dsp.PutSignedPixelsClamped(this.Blk, 0, picture.Data[dstIdx], this.Dest[dstIdx] + off,
          (i & 4) != 0 ? this.UvLinesize : this.Linesize);
      } else if (val != 0) {
        var pat = this._DecodePBlock(this.Blk, 0, i, mquant, ttmb, firstBlock, picture.Data[dstIdx], this.Dest[dstIdx] + off,
          (i & 4) != 0 ? this.UvLinesize : this.Linesize, ref unusedTt);
        if (pat < 0)
          return pat;
        if (this.Ttmbf == 0 && ttmb < 8)
          ttmb = -1;
        firstBlock = 0;
      }
    }
    return 0;
  }

  /// <summary>Decodes one macroblock of an interlaced field B picture (FFmpeg's <c>vc1_decode_b_mb_intfi</c>, SMPTE 421M 10.8).</summary>
  private int _DecodeBMbIntfi() {
    var gb = this.Gb;
    var picture = this.CurPic!;
    var mbPos = this.MbX + (this.MbY * this.MbStride);
    var cbp = 0;
    int mquant;
    var ttmb = this.Ttfrm;
    int mbHasCoeffs;
    int val;
    var firstBlock = 1;
    int dstIdx, off;
    int fwd;
    var dmvX = new int[2];
    var dmvY = new int[2];
    var predFlag = new int[2];
    var bmvtype = BmvTypeBackward;
    int blockCbp = 0, pat, blockTt = 0;
    int idxMbmode;
    int ret;

    mquant = this.Pq; // Lossy initialization
    this.MbIntra = 0;

    idxMbmode = gb.GetVlc(this.MbmodeVlc!);
    if (idxMbmode <= 1) { // intra MB
      this.IsIntra[this.MbX] = 0x3f; // Set the bitfield to all 1.
      this.MbIntra = 1;
      picture.MotionVal[1][this.BlockIndex[0], 0] = 0;
      picture.MotionVal[1][this.BlockIndex[0], 1] = 0;
      picture.MbType[mbPos + this.MbOff] = MbTypeIntra;
      mquant = this._GetMquant(mquant);
      this._SetQscale(mbPos, mquant);
      // Set DC scale - y and c use the same so only y is set
      this.YDcScale = Vc1Data.Wmv3DcScaleTable[Math.Abs(mquant)];
      this.AcPred = gb.GetBits1();
      this.AcpredPlane[mbPos] = (byte)this.AcPred;
      mbHasCoeffs = idxMbmode & 1;
      if (mbHasCoeffs != 0)
        cbp = 1 + gb.GetVlc(this.CbpcyVlc!);
      dstIdx = 0;
      for (var i = 0; i < 6; ++i) {
        this.AAvail = this.CAvail = 0;
        this.MbType[this.BlockIndex[i]] = 1;
        this.DcVal[this.BlockIndex[i]] = 0;
        dstIdx += i >> 2;
        val = (cbp >> (5 - i)) & 1;
        if (i == 2 || i == 3 || !this.FirstSliceLine)
          this.AAvail = this.MbType[this.BlockIndex[i] - this.BlockWrap[i]];
        if (i == 1 || i == 3 || this.MbX != 0)
          this.CAvail = this.MbType[this.BlockIndex[i] - 1];

        ret = this._DecodeIntraBlock(this.Blk, 0, i, val, mquant, (i & 4) != 0 ? this.Codingset2 : this.Codingset);
        if (ret < 0)
          return ret;
        this.InvTrans8X8(this.Blk, 0);
        if (this.Rangeredfrm != 0)
          for (var j = 0; j < 64; ++j)
            this.Blk[j] = unchecked((short)(this.Blk[j] << 1));
        off = (i & 4) != 0 ? 0 : ((i & 1) * 8) + ((i & 2) * 4 * this.Linesize);
        Vc1Dsp.PutSignedPixelsClamped(this.Blk, 0, picture.Data[dstIdx], this.Dest[dstIdx] + off,
          (i & 4) != 0 ? this.UvLinesize : this.Linesize);
      }
    } else {
      this.MbIntra = 0;
      this.IsIntra[this.MbX] = 0;
      picture.MbType[mbPos + this.MbOff] = MbType16X16;
      for (var i = 0; i < 6; ++i)
        this.MbType[this.BlockIndex[i]] = 0;
      if (this.FmbIsRaw != 0) {
        fwd = gb.GetBits1();
        this.ForwardMbPlane[mbPos] = (byte)fwd;
      } else
        fwd = this.ForwardMbPlane[mbPos];
      if (idxMbmode <= 5) { // 1-MV
        var interpmvp = 0;
        dmvX[0] = dmvX[1] = dmvY[0] = dmvY[1] = 0;
        predFlag[0] = predFlag[1] = 0;
        if (fwd != 0)
          bmvtype = BmvTypeForward;
        else {
          bmvtype = gb.Decode012();
          switch (bmvtype) {
            case 0:
              bmvtype = BmvTypeBackward;
              break;
            case 1:
              bmvtype = BmvTypeDirect;
              break;
            case 2:
              bmvtype = BmvTypeInterpolated;
              interpmvp = gb.GetBits1();
              break;
          }
        }
        this.Bmvtype = bmvtype;
        if (bmvtype != BmvTypeDirect && (idxMbmode & 1) != 0) {
          var k = bmvtype == BmvTypeBackward ? 1 : 0;
          this._GetMvdataInterlaced(out dmvX[k], out dmvY[k], ref predFlag[k], true);
        }
        if (interpmvp != 0) {
          this._GetMvdataInterlaced(out dmvX[1], out dmvY[1], ref predFlag[1], true);
        }
        if (bmvtype == BmvTypeDirect) {
          dmvX[0] = dmvY[0] = predFlag[0] = 0;
          dmvX[1] = dmvY[1] = predFlag[0] = 0;
          if (!this.NextPic!.FieldPicture)
            return _ERROR_INVALID_DATA; // mixed field/frame direct mode is not supported
        }
        this.PredBMvIntfi(0, dmvX, dmvY, 1, predFlag);
        this._BMc(bmvtype == BmvTypeDirect ? 1 : 0, bmvtype);
        mbHasCoeffs = (idxMbmode & 2) == 0 ? 1 : 0;
      } else { // 4-MV
        if (fwd != 0)
          bmvtype = BmvTypeForward;
        this.Bmvtype = bmvtype;
        this.Fourmvbp = gb.GetVlc(this.FourmvbpVlc!);
        for (var i = 0; i < 4; ++i) {
          dmvX[0] = dmvY[0] = predFlag[0] = 0;
          dmvX[1] = dmvY[1] = predFlag[1] = 0;
          if ((this.Fourmvbp & (8 >> i)) != 0) {
            var k = bmvtype == BmvTypeBackward ? 1 : 0;
            this._GetMvdataInterlaced(out dmvX[k], out dmvY[k], ref predFlag[k], true);
          }
          this.PredBMvIntfi(i, dmvX, dmvY, 0, predFlag);
          this.Mc4MvLuma(i, bmvtype == BmvTypeBackward ? 1 : 0, 0);
        }
        this.Mc4MvChroma(bmvtype == BmvTypeBackward ? 1 : 0);
        mbHasCoeffs = idxMbmode & 1;
      }
      if (mbHasCoeffs != 0)
        cbp = 1 + gb.GetVlc(this.CbpcyVlc!);
      if (cbp != 0) {
        mquant = this._GetMquant(mquant);
      }
      this._SetQscale(mbPos, mquant);
      if (this.Ttmbf == 0 && cbp != 0) {
        ttmb = gb.GetVlc(Vc1Vlcs.Ttmb[this.TtIndex]);
      }
      dstIdx = 0;
      for (var i = 0; i < 6; ++i) {
        this.DcVal[this.BlockIndex[i]] = 0;
        dstIdx += i >> 2;
        val = (cbp >> (5 - i)) & 1;
        off = (i & 4) != 0 ? 0 : ((i & 1) * 8) + ((i & 2) * 4 * this.Linesize);
        if (val != 0) {
          pat = this._DecodePBlock(this.Blk, 0, i, mquant, ttmb, firstBlock, picture.Data[dstIdx], this.Dest[dstIdx] + off,
            (i & 4) != 0 ? this.UvLinesize : this.Linesize, ref blockTt);
          if (pat < 0)
            return pat;
          blockCbp |= pat << (i << 2);
          if (this.Ttmbf == 0 && ttmb < 8)
            ttmb = -1;
          firstBlock = 0;
        }
      }
    }
    this.Cbp[this.MbX] = (uint)blockCbp;
    this.Ttblk[this.MbX] = blockTt;

    return 0;
  }

  /// <summary>Copies the vectors of blocks 0 and 1 of direction <paramref name="dir"/> to blocks 2 and 3 and to <see cref="Mv"/>.</summary>
  private void _CopyMvDown(Vc1Picture picture, int dir) {
    for (var i = 0; i < 2; ++i) {
      this.Mv[dir, i + 2, 0] = this.Mv[dir, i, 0] = picture.MotionVal[dir][this.BlockIndex[i + 2], 0] = picture.MotionVal[dir][this.BlockIndex[i], 0];
      this.Mv[dir, i + 2, 1] = this.Mv[dir, i, 1] = picture.MotionVal[dir][this.BlockIndex[i + 2], 1] = picture.MotionVal[dir][this.BlockIndex[i], 1];
    }
  }

  /// <summary>
  /// The MVSW exchange of an interlaced frame B macroblock: blocks 0 and 1 of <paramref name="dir"/> are copied down,
  /// blocks 2 and 3 of <paramref name="dir2"/> are copied up, interleaved per block exactly as FFmpeg does.
  /// </summary>
  private void _SwitchMvs(Vc1Picture picture, int dir, int dir2) {
    for (var i = 0; i < 2; ++i) {
      this.Mv[dir, i + 2, 0] = this.Mv[dir, i, 0] = picture.MotionVal[dir][this.BlockIndex[i + 2], 0] = picture.MotionVal[dir][this.BlockIndex[i], 0];
      this.Mv[dir, i + 2, 1] = this.Mv[dir, i, 1] = picture.MotionVal[dir][this.BlockIndex[i + 2], 1] = picture.MotionVal[dir][this.BlockIndex[i], 1];
      this.Mv[dir2, i + 2, 0] = this.Mv[dir2, i, 0] = picture.MotionVal[dir2][this.BlockIndex[i], 0] = picture.MotionVal[dir2][this.BlockIndex[i + 2], 0];
      this.Mv[dir2, i + 2, 1] = this.Mv[dir2, i, 1] = picture.MotionVal[dir2][this.BlockIndex[i], 1] = picture.MotionVal[dir2][this.BlockIndex[i + 2], 1];
    }
  }

  /// <summary>Sets block <paramref name="block"/>'s direct-mode vectors scaled from the co-located backward vector of the next anchor.</summary>
  private void _SetDirectMv(Vc1Picture picture, int block) {
    var next = this.NextPic!.MotionVal[1];
    var bi = this.BlockIndex[block];
    this.Mv[0, block, 0] = picture.MotionVal[0][bi, 0] = unchecked((short)ScaleMv(next[bi, 0], this.Bfraction, 0, this.QuarterSample));
    this.Mv[0, block, 1] = picture.MotionVal[0][bi, 1] = unchecked((short)ScaleMv(next[bi, 1], this.Bfraction, 0, this.QuarterSample));
    this.Mv[1, block, 0] = picture.MotionVal[1][bi, 0] = unchecked((short)ScaleMv(next[bi, 0], this.Bfraction, 1, this.QuarterSample));
    this.Mv[1, block, 1] = picture.MotionVal[1][bi, 1] = unchecked((short)ScaleMv(next[bi, 1], this.Bfraction, 1, this.QuarterSample));
  }

  /// <summary>Decodes one macroblock of an interlaced frame B picture (FFmpeg's <c>vc1_decode_b_mb_intfr</c>, SMPTE 421M 10.8).</summary>
  private int _DecodeBMbIntfr() {
    var gb = this.Gb;
    var picture = this.CurPic!;
    var mbPos = this.MbX + (this.MbY * this.MbStride);
    var cbp = 0;
    int mquant;
    var ttmb = this.Ttfrm;
    var mvsw = 0;
    int mbHasCoeffs;
    int dmvX, dmvY;
    int val;
    var firstBlock = 1;
    int dstIdx, off;
    int skipped, twomv = 0;
    int blockCbp = 0, pat, blockTt = 0;
    var idxMbmode = 0;
    int mvbp;
    int strideY, fieldtx;
    var bmvtype = BmvTypeBackward;
    int dir, dir2;
    int ret;

    mquant = this.Pq; // Lossy initialization
    this.MbIntra = 0;
    if (this.SkipIsRaw != 0)
      skipped = gb.GetBits1();
    else
      skipped = this.MbSkipTable[mbPos];

    if (skipped == 0) {
      idxMbmode = gb.GetVlc(this.MbmodeVlc!);
      if (idxMbmode < 0)
        throw new InvalidDataException("Invalid VC-1 interlaced frame MBMODE code.");
      if (Vc1Data.MbmodeIntfrp[0][idxMbmode][0] == MvPmodeIntfr2MvField) {
        twomv = 1;
        this.BlkMvType[this.BlockIndex[0]] = 1;
        this.BlkMvType[this.BlockIndex[1]] = 1;
        this.BlkMvType[this.BlockIndex[2]] = 1;
        this.BlkMvType[this.BlockIndex[3]] = 1;
      } else {
        this.BlkMvType[this.BlockIndex[0]] = 0;
        this.BlkMvType[this.BlockIndex[1]] = 0;
        this.BlkMvType[this.BlockIndex[2]] = 0;
        this.BlkMvType[this.BlockIndex[3]] = 0;
      }
    }

    var mbmode = Vc1Data.MbmodeIntfrp[0][idxMbmode];
    if (mbmode[0] == MvPmodeIntfrIntra) { // intra MB
      for (var i = 0; i < 4; ++i) {
        this.Mv[0, i, 0] = picture.MotionVal[0][this.BlockIndex[i], 0] = 0;
        this.Mv[0, i, 1] = picture.MotionVal[0][this.BlockIndex[i], 1] = 0;
        this.Mv[1, i, 0] = picture.MotionVal[1][this.BlockIndex[i], 0] = 0;
        this.Mv[1, i, 1] = picture.MotionVal[1][this.BlockIndex[i], 1] = 0;
      }
      this.IsIntra[this.MbX] = 0x3f; // Set the bitfield to all 1.
      this.MbIntra = 1;
      picture.MbType[mbPos] = MbTypeIntra;
      fieldtx = gb.GetBits1();
      this.FieldtxPlane[mbPos] = (byte)fieldtx;
      mbHasCoeffs = gb.GetBits1();
      if (mbHasCoeffs != 0)
        cbp = 1 + gb.GetVlc(this.CbpcyVlc!);
      this.AcPred = gb.GetBits1();
      this.AcpredPlane[mbPos] = (byte)this.AcPred;
      mquant = this._GetMquant(mquant);
      this._SetQscale(mbPos, mquant);
      // Set DC scale - y and c use the same so only y is set
      this.YDcScale = Vc1Data.Wmv3DcScaleTable[Math.Abs(mquant)];
      dstIdx = 0;
      for (var i = 0; i < 6; ++i) {
        this.AAvail = this.CAvail = 0;
        this.MbType[this.BlockIndex[i]] = 1;
        this.DcVal[this.BlockIndex[i]] = 0;
        dstIdx += i >> 2;
        val = (cbp >> (5 - i)) & 1;
        if (i == 2 || i == 3 || !this.FirstSliceLine)
          this.AAvail = this.MbType[this.BlockIndex[i] - this.BlockWrap[i]];
        if (i == 1 || i == 3 || this.MbX != 0)
          this.CAvail = this.MbType[this.BlockIndex[i] - 1];

        ret = this._DecodeIntraBlock(this.Blk, 0, i, val, mquant, (i & 4) != 0 ? this.Codingset2 : this.Codingset);
        if (ret < 0)
          return ret;
        this.InvTrans8X8(this.Blk, 0);
        if (i < 4) {
          strideY = this.Linesize << fieldtx;
          off = fieldtx != 0 ? ((i & 1) * 8) + (((i & 2) >> 1) * this.Linesize) : ((i & 1) * 8) + (4 * (i & 2) * this.Linesize);
        } else {
          strideY = this.UvLinesize;
          off = 0;
        }
        Vc1Dsp.PutSignedPixelsClamped(this.Blk, 0, picture.Data[dstIdx], this.Dest[dstIdx] + off, strideY);
      }
    } else {
      this.MbIntra = 0;
      this.IsIntra[this.MbX] = 0;

      int direct;
      if (this.DmbIsRaw != 0)
        direct = gb.GetBits1();
      else
        direct = this.DirectMbPlane[mbPos];

      if (direct != 0) {
        this._SetDirectMv(picture, 0);

        if (twomv != 0) {
          this._SetDirectMv(picture, 2);

          for (var i = 1; i < 4; i += 2) {
            this.Mv[0, i, 0] = picture.MotionVal[0][this.BlockIndex[i], 0] = (short)this.Mv[0, i - 1, 0];
            this.Mv[0, i, 1] = picture.MotionVal[0][this.BlockIndex[i], 1] = (short)this.Mv[0, i - 1, 1];
            this.Mv[1, i, 0] = picture.MotionVal[1][this.BlockIndex[i], 0] = (short)this.Mv[1, i - 1, 0];
            this.Mv[1, i, 1] = picture.MotionVal[1][this.BlockIndex[i], 1] = (short)this.Mv[1, i - 1, 1];
          }
        } else {
          for (var i = 1; i < 4; ++i) {
            this.Mv[0, i, 0] = picture.MotionVal[0][this.BlockIndex[i], 0] = (short)this.Mv[0, 0, 0];
            this.Mv[0, i, 1] = picture.MotionVal[0][this.BlockIndex[i], 1] = (short)this.Mv[0, 0, 1];
            this.Mv[1, i, 0] = picture.MotionVal[1][this.BlockIndex[i], 0] = (short)this.Mv[1, 0, 0];
            this.Mv[1, i, 1] = picture.MotionVal[1][this.BlockIndex[i], 1] = (short)this.Mv[1, 0, 1];
          }
        }
      }

      if (direct == 0) {
        if (skipped != 0 || this.MbIntra == 0) {
          bmvtype = gb.Decode012();
          switch (bmvtype) {
            case 0:
              bmvtype = this.Bfraction >= BFractionDen / 2 ? BmvTypeBackward : BmvTypeForward;
              break;
            case 1:
              bmvtype = this.Bfraction >= BFractionDen / 2 ? BmvTypeForward : BmvTypeBackward;
              break;
            case 2:
              bmvtype = BmvTypeInterpolated;
              break;
          }
        }

        if (twomv != 0 && bmvtype != BmvTypeInterpolated)
          mvsw = gb.GetBits1();
      }

      if (skipped == 0) { // inter MB
        mbHasCoeffs = mbmode[3];
        if (mbHasCoeffs != 0)
          cbp = 1 + gb.GetVlc(this.CbpcyVlc!);
        if (direct == 0) {
          if (bmvtype == BmvTypeInterpolated && twomv != 0) {
            this.Fourmvbp = gb.GetVlc(this.FourmvbpVlc!);
          } else if (bmvtype == BmvTypeInterpolated || twomv != 0) {
            this.Twomvbp = gb.GetVlc(this.TwomvbpVlc!);
          }
        }

        for (var i = 0; i < 6; ++i)
          this.MbType[this.BlockIndex[i]] = 0;
        fieldtx = mbmode[1];
        this.FieldtxPlane[mbPos] = (byte)fieldtx;
        // for all motion vector read MVDATA and motion compensate each block
        dstIdx = 0;
        if (direct != 0) {
          if (twomv != 0) {
            for (var i = 0; i < 4; ++i) {
              this.Mc4MvLuma(i, 0, 0);
              this.Mc4MvLuma(i, 1, 1);
            }
            this.Mc4MvChroma4(0, 0, 0);
            this.Mc4MvChroma4(1, 1, 1);
          } else {
            this.Mc1Mv(0);
            this.InterpMc();
          }
        } else if (twomv != 0 && bmvtype == BmvTypeInterpolated) {
          mvbp = this.Fourmvbp;
          for (var i = 0; i < 4; ++i) {
            dir = i == 1 || i == 3 ? 1 : 0;
            dmvX = dmvY = 0;
            val = (mvbp >> (3 - i)) & 1;
            if (val != 0)
              this._GetMvdataInterlaced(out dmvX, out dmvY);
            var j = i > 1 ? 2 : 0;
            this.PredMvIntfr(j, dmvX, dmvY, 2, this.RangeX, this.RangeY, dir);
            this.Mc4MvLuma(j, dir, dir);
            this.Mc4MvLuma(j + 1, dir, dir);
          }

          this.Mc4MvChroma4(0, 0, 0);
          this.Mc4MvChroma4(1, 1, 1);
        } else if (bmvtype == BmvTypeInterpolated) {
          mvbp = this.Twomvbp;
          dmvX = dmvY = 0;
          if ((mvbp & 2) != 0)
            this._GetMvdataInterlaced(out dmvX, out dmvY);

          this.PredMvIntfr(0, dmvX, dmvY, 1, this.RangeX, this.RangeY, 0);
          this.Mc1Mv(0);

          dmvX = dmvY = 0;
          if ((mvbp & 1) != 0)
            this._GetMvdataInterlaced(out dmvX, out dmvY);

          this.PredMvIntfr(0, dmvX, dmvY, 1, this.RangeX, this.RangeY, 1);
          this.InterpMc();
        } else if (twomv != 0) {
          dir = bmvtype == BmvTypeBackward ? 1 : 0;
          dir2 = dir;
          if (mvsw != 0)
            dir2 = dir == 0 ? 1 : 0;
          mvbp = this.Twomvbp;
          dmvX = dmvY = 0;
          if ((mvbp & 2) != 0)
            this._GetMvdataInterlaced(out dmvX, out dmvY);
          this.PredMvIntfr(0, dmvX, dmvY, 2, this.RangeX, this.RangeY, dir);

          dmvX = dmvY = 0;
          if ((mvbp & 1) != 0)
            this._GetMvdataInterlaced(out dmvX, out dmvY);
          this.PredMvIntfr(2, dmvX, dmvY, 2, this.RangeX, this.RangeY, dir2);

          if (mvsw != 0) {
            this._SwitchMvs(picture, dir, dir2);
          } else {
            this.PredMvIntfr(0, 0, 0, 2, this.RangeX, this.RangeY, dir == 0 ? 1 : 0);
            this.PredMvIntfr(2, 0, 0, 2, this.RangeX, this.RangeY, dir == 0 ? 1 : 0);
          }

          this.Mc4MvLuma(0, dir, 0);
          this.Mc4MvLuma(1, dir, 0);
          this.Mc4MvLuma(2, dir2, 0);
          this.Mc4MvLuma(3, dir2, 0);
          this.Mc4MvChroma4(dir, dir2, 0);
        } else {
          dir = bmvtype == BmvTypeBackward ? 1 : 0;

          mvbp = mbmode[2];
          dmvX = dmvY = 0;
          if (mvbp != 0)
            this._GetMvdataInterlaced(out dmvX, out dmvY);

          this.PredMvIntfr(0, dmvX, dmvY, 1, this.RangeX, this.RangeY, dir);
          this.BlkMvType[this.BlockIndex[0]] = 1;
          this.BlkMvType[this.BlockIndex[1]] = 1;
          this.BlkMvType[this.BlockIndex[2]] = 1;
          this.BlkMvType[this.BlockIndex[3]] = 1;
          this.PredMvIntfr(0, 0, 0, 2, this.RangeX, this.RangeY, dir == 0 ? 1 : 0);
          this._CopyMvDown(picture, dir == 0 ? 1 : 0);
          this.Mc1Mv(dir);
        }

        if (cbp != 0)
          mquant = this._GetMquant(mquant); // p. 227
        this._SetQscale(mbPos, mquant);
        if (this.Ttmbf == 0 && cbp != 0)
          ttmb = gb.GetVlc(Vc1Vlcs.Ttmb[this.TtIndex]);
        for (var i = 0; i < 6; ++i) {
          this.DcVal[this.BlockIndex[i]] = 0;
          dstIdx += i >> 2;
          val = (cbp >> (5 - i)) & 1;
          if (fieldtx == 0)
            off = (i & 4) != 0 ? 0 : ((i & 1) * 8) + ((i & 2) * 4 * this.Linesize);
          else
            off = (i & 4) != 0 ? 0 : ((i & 1) * 8) + ((i > 1 ? 1 : 0) * this.Linesize);
          if (val != 0) {
            pat = this._DecodePBlock(this.Blk, 0, i, mquant, ttmb, firstBlock, picture.Data[dstIdx], this.Dest[dstIdx] + off,
              (i & 4) != 0 ? this.UvLinesize : this.Linesize << fieldtx, ref blockTt);
            if (pat < 0)
              return pat;
            blockCbp |= pat << (i << 2);
            if (this.Ttmbf == 0 && ttmb < 8)
              ttmb = -1;
            firstBlock = 0;
          }
        }

      } else { // skipped
        dir = 0;
        for (var i = 0; i < 6; ++i) {
          this.MbType[this.BlockIndex[i]] = 0;
          this.DcVal[this.BlockIndex[i]] = 0;
        }
        picture.MbType[mbPos] = MbTypeSkip;
        this._SetQscale(mbPos, 0);
        this.BlkMvType[this.BlockIndex[0]] = 0;
        this.BlkMvType[this.BlockIndex[1]] = 0;
        this.BlkMvType[this.BlockIndex[2]] = 0;
        this.BlkMvType[this.BlockIndex[3]] = 0;

        if (direct == 0) {
          if (bmvtype == BmvTypeInterpolated) {
            this.PredMvIntfr(0, 0, 0, 1, this.RangeX, this.RangeY, 0);
            this.PredMvIntfr(0, 0, 0, 1, this.RangeX, this.RangeY, 1);
          } else {
            dir = bmvtype == BmvTypeBackward ? 1 : 0;
            this.PredMvIntfr(0, 0, 0, 1, this.RangeX, this.RangeY, dir);
            if (mvsw != 0) {
              var skipDir2 = dir;
              if (mvsw != 0)
                skipDir2 = dir == 0 ? 1 : 0;
              this._SwitchMvs(picture, dir, skipDir2);
            } else {
              this.BlkMvType[this.BlockIndex[0]] = 1;
              this.BlkMvType[this.BlockIndex[1]] = 1;
              this.BlkMvType[this.BlockIndex[2]] = 1;
              this.BlkMvType[this.BlockIndex[3]] = 1;
              this.PredMvIntfr(0, 0, 0, 2, this.RangeX, this.RangeY, dir == 0 ? 1 : 0);
              this._CopyMvDown(picture, dir == 0 ? 1 : 0);
            }
          }
        }

        this.Mc1Mv(dir);
        if (direct != 0 || bmvtype == BmvTypeInterpolated) {
          this.InterpMc();
        }
        this.FieldtxPlane[mbPos] = 0;
      }
    }
    this.Cbp[this.MbX] = (uint)blockCbp;
    this.Ttblk[this.MbX] = blockTt;

    return 0;
  }

  /// <summary>Selects the intra and inter AC coding sets of a picture from its table indices and PQINDEX.</summary>
  private void _SelectCodingsets(int intraTableIndex, int interTableIndex) {
    switch (intraTableIndex) {
      case 0:
        this.Codingset = this.Pqindex <= 8 ? CsHighRateIntra : CsLowMotIntra;
        break;
      case 1:
        this.Codingset = CsHighMotIntra;
        break;
      case 2:
        this.Codingset = CsMidRateIntra;
        break;
    }

    switch (interTableIndex) {
      case 0:
        this.Codingset2 = this.Pqindex <= 8 ? CsHighRateInter : CsLowMotInter;
        break;
      case 1:
        this.Codingset2 = CsHighMotInter;
        break;
      case 2:
        this.Codingset2 = CsMidRateInter;
        break;
    }
  }

  /// <summary>Decodes the macroblocks of a Simple/Main profile I or BI picture (FFmpeg's <c>vc1_decode_i_blocks</c>, SMPTE 421M 7.1).</summary>
  private void _DecodeIBlocks() {
    var picture = this.CurPic!;

    // select coding mode used for VLC tables selection
    this._SelectCodingsets(this.YAcTableIndex, this.CAcTableIndex);

    // Set DC scale - y and c use the same so only y is set
    this.YDcScale = Vc1Data.Wmv3DcScaleTable[this.Pq];

    // do frame decode
    this.MbX = this.MbY = 0;
    this.MbIntra = 1;
    this.FirstSliceLine = true;
    for (this.MbY = this.StartMbY; this.MbY < this.EndMbY; ++this.MbY) {
      this.MbX = 0;
      this.InitBlockIndex();
      for (; this.MbX < this.EndMbX; ++this.MbX) {
        this.UpdateBlockIndex();
        Array.Clear(this.Block, BlockOffset(this.CurBlkIdx, 0), 6 * 64);
        // FFmpeg indexes with mb_width here, not mb_stride.
        var mbPos = this.MbX + (this.MbY * this.MbWidth);
        picture.MbType[mbPos] = MbTypeIntra;
        this._SetQscale(mbPos, this.Pq);
        for (var i = 0; i < 4; ++i) {
          picture.MotionVal[1][this.BlockIndex[i], 0] = 0;
          picture.MotionVal[1][this.BlockIndex[i], 1] = 0;
        }

        // do actual MB decoding and displaying
        var cbp = this.Gb.GetVlc(Vc1Vlcs.Msmp4MbI);
        this.AcPred = this.Gb.GetBits1();

        for (var k = 0; k < 6; ++k) {
          this.MbType[this.BlockIndex[k]] = 1;

          var val = (cbp >> (5 - k)) & 1;

          if (k < 4)
            val = this._CodedBlockPred(k, val);
          cbp |= val << (5 - k);

          var blk = BlockOffset(this.CurBlkIdx, _blockMap[k]);
          this._DecodeIBlock(this.Block, blk, k, val, k < 4 ? this.Codingset : this.Codingset2);

          this.InvTrans8X8(this.Block, blk);
        }

        if (this.Overlap != 0 && this.Pq >= 9) {
          this.IOverlapFilter();
          if (this.Rangeredfrm != 0)
            for (var k = 0; k < 6; ++k) {
              var blk = BlockOffset(this.CurBlkIdx, k);
              for (var j = 0; j < 64; ++j)
                this.Block[blk + j] = unchecked((short)(this.Block[blk + j] * 2));
            }
          this._PutBlocksClamped(1);
        } else {
          if (this.Rangeredfrm != 0)
            for (var k = 0; k < 6; ++k) {
              var blk = BlockOffset(this.CurBlkIdx, k);
              for (var j = 0; j < 64; ++j)
                this.Block[blk + j] = unchecked((short)((this.Block[blk + j] - 64) * 2));
            }
          this._PutBlocksClamped(0);
        }

        if (this.LoopFilter != 0)
          this.ILoopFilter();

        if (this.Gb.BitsLeft < 0)
          throw new InvalidDataException($"VC-1 I picture bits overconsumption at macroblock {this.MbX}x{this.MbY}: {this.Gb.BitsCount} > {this.Gb.SizeInBits}.");

        this.TopleftBlkIdx = (this.TopleftBlkIdx + 1) % (this.EndMbX + 2);
        this.TopBlkIdx = (this.TopBlkIdx + 1) % (this.EndMbX + 2);
        this.LeftBlkIdx = (this.LeftBlkIdx + 1) % (this.EndMbX + 2);
        this.CurBlkIdx = (this.CurBlkIdx + 1) % (this.EndMbX + 2);
      }

      this.FirstSliceLine = false;
    }
  }

  /// <summary>Decodes the macroblocks of an Advanced profile I or BI picture or field (FFmpeg's <c>vc1_decode_i_blocks_adv</c>).</summary>
  private int _DecodeIBlocksAdv() {
    var gb = this.Gb;
    var picture = this.CurPic!;

    if (gb.BitsLeft <= 1)
      return _ERROR_INVALID_DATA;

    // select coding mode used for VLC tables selection
    this._SelectCodingsets(this.YAcTableIndex, this.CAcTableIndex);

    // do frame decode
    this.MbIntra = 1;
    this.FirstSliceLine = true;
    this.MbX = 0;
    this.MbY = this.StartMbY;
    if (this.StartMbY != 0) {
      var start = (((2 * this.MbY) - 1) * this.B8Stride) - 2;
      for (var i = 0; i < 1 + this.B8Stride; ++i)
        this.CodedBlock[start + i] = 0;
    }
    for (; this.MbY < this.EndMbY; ++this.MbY) {
      this.MbX = 0;
      this.InitBlockIndex();
      for (; this.MbX < this.MbWidth; ++this.MbX) {
        var mquant = this.Pq;
        this.UpdateBlockIndex();
        Array.Clear(this.Block, BlockOffset(this.CurBlkIdx, 0), 6 * 64);
        var mbPos = this.MbX + (this.MbY * this.MbStride);
        picture.MbType[mbPos + this.MbOff] = MbTypeIntra;
        for (var i = 0; i < 4; ++i) {
          picture.MotionVal[1][this.BlockIndex[i] + this.BlocksOff, 0] = 0;
          picture.MotionVal[1][this.BlockIndex[i] + this.BlocksOff, 1] = 0;
        }

        // do actual MB decoding and displaying
        if (this.FieldtxIsRaw != 0)
          this.FieldtxPlane[mbPos] = (byte)gb.GetBits1();
        if (gb.BitsLeft <= 1)
          throw new InvalidDataException($"VC-1 I picture data ends before macroblock {this.MbX}x{this.MbY}.");

        var cbp = gb.GetVlc(Vc1Vlcs.Msmp4MbI);
        if (this.AcpredIsRaw != 0)
          this.AcPred = gb.GetBits1();
        else
          this.AcPred = this.AcpredPlane[mbPos];

        if (this.Condover == CondoverSelect && this.OverflgIsRaw != 0)
          this.OverFlagsPlane[mbPos] = (byte)gb.GetBits1();

        mquant = this._GetMquant(mquant);

        this._SetQscale(mbPos, mquant);
        // Set DC scale - y and c use the same so only y is set
        this.YDcScale = Vc1Data.Wmv3DcScaleTable[Math.Abs(mquant)];

        for (var k = 0; k < 6; ++k) {
          this.MbType[this.BlockIndex[k]] = 1;

          var val = (cbp >> (5 - k)) & 1;

          if (k < 4)
            val = this._CodedBlockPred(k, val);
          cbp |= val << (5 - k);

          this.AAvail = !this.FirstSliceLine || k == 2 || k == 3 ? 1 : 0;
          this.CAvail = this.MbX != 0 || k == 1 || k == 3 ? 1 : 0;

          var blk = BlockOffset(this.CurBlkIdx, _blockMap[k]);
          this._DecodeIBlockAdv(this.Block, blk, k, val, k < 4 ? this.Codingset : this.Codingset2, mquant);

          this.InvTrans8X8(this.Block, blk);
        }

        if (this.Overlap != 0 && (this.Pq >= 9 || this.Condover != CondoverNone))
          this.IOverlapFilter();
        this._PutBlocksClamped(1);
        if (this.LoopFilter != 0)
          this.ILoopFilter();

        if (gb.BitsLeft < 0)
          throw new InvalidDataException($"VC-1 I picture bits overconsumption at macroblock {this.MbX}x{this.MbY}: {gb.BitsCount} > {gb.SizeInBits}.");
        this.TopleftBlkIdx = this._IncBlkIdx(this.TopleftBlkIdx);
        this.TopBlkIdx = this._IncBlkIdx(this.TopBlkIdx);
        this.LeftBlkIdx = this._IncBlkIdx(this.LeftBlkIdx);
        this.CurBlkIdx = this._IncBlkIdx(this.CurBlkIdx);
      }
      this.FirstSliceLine = false;
    }

    return 0;
  }

  /// <summary>Moves the last two rows of the per-row macroblock tables up by one row (FFmpeg's memmove of the <c>*_base</c> arrays).</summary>
  private void _ShiftRowTables(bool includeLumaMv) {
    var stride = this.MbStride;
    Array.Copy(this.Cbp.Data, stride, this.Cbp.Data, 0, 2 * stride);
    Array.Copy(this.Ttblk.Data, stride, this.Ttblk.Data, 0, 2 * stride);
    Array.Copy(this.IsIntra.Data, stride, this.IsIntra.Data, 0, 2 * stride);
    if (includeLumaMv)
      Array.Copy(this.LumaMv.Data, 2 * stride, this.LumaMv.Data, 0, 4 * stride);
  }

  /// <summary>Decodes the macroblocks of a P picture or field (FFmpeg's <c>vc1_decode_p_blocks</c>).</summary>
  private void _DecodePBlocks() {
    // select coding mode used for VLC tables selection (FFmpeg uses the chroma table index for both)
    this._SelectCodingsets(this.CAcTableIndex, this.CAcTableIndex);

    var applyLoopFilter = this.LoopFilter != 0;
    this.FirstSliceLine = true;
    Array.Clear(this.Cbp.Data, 0, 3 * this.MbStride);
    for (this.MbY = this.StartMbY; this.MbY < this.EndMbY; ++this.MbY) {
      this.MbX = 0;
      this.InitBlockIndex();
      for (; this.MbX < this.MbWidth; ++this.MbX) {
        this.UpdateBlockIndex();

        if (this.Fcm == FcmIlaceField || (this.Fcm == FcmProgressive && this.MvTypeIsRaw != 0) || this.SkipIsRaw != 0)
          if (this.Gb.BitsLeft < 1)
            throw new InvalidDataException($"VC-1 P picture data ends before macroblock {this.MbX}x{this.MbY}.");

        int ret;
        if (this.Fcm == FcmIlaceField) {
          ret = this._DecodePMbIntfi();
          if (applyLoopFilter)
            this.PLoopFilter();
        } else if (this.Fcm == FcmIlaceFrame) {
          ret = this._DecodePMbIntfr();
          if (applyLoopFilter)
            this.PIntfrLoopFilter();
        } else {
          ret = this._DecodePMb();
          if (applyLoopFilter)
            this.PLoopFilter();
        }
        if (ret < 0 || this.Gb.BitsLeft < 0 || this.Gb.BitsCount < 0)
          throw new InvalidDataException($"VC-1 P picture error or bits overconsumption at macroblock {this.MbX}x{this.MbY}: {this.Gb.BitsCount} > {this.Gb.SizeInBits}.");
        this.TopleftBlkIdx = this._IncBlkIdx(this.TopleftBlkIdx);
        this.TopBlkIdx = this._IncBlkIdx(this.TopBlkIdx);
        this.LeftBlkIdx = this._IncBlkIdx(this.LeftBlkIdx);
        this.CurBlkIdx = this._IncBlkIdx(this.CurBlkIdx);
      }
      this._ShiftRowTables(true);
      this.FirstSliceLine = false;
    }
  }

  /// <summary>Decodes the macroblocks of a B picture or field (FFmpeg's <c>vc1_decode_b_blocks</c>).</summary>
  private void _DecodeBBlocks() {
    // select coding mode used for VLC tables selection (FFmpeg uses the chroma table index for both)
    this._SelectCodingsets(this.CAcTableIndex, this.CAcTableIndex);

    this.FirstSliceLine = true;
    for (this.MbY = this.StartMbY; this.MbY < this.EndMbY; ++this.MbY) {
      this.MbX = 0;
      this.InitBlockIndex();
      for (; this.MbX < this.MbWidth; ++this.MbX) {
        this.UpdateBlockIndex();

        if (this.Fcm == FcmIlaceField || this.SkipIsRaw != 0 || this.DmbIsRaw != 0)
          if (this.Gb.BitsLeft < 1)
            throw new InvalidDataException($"VC-1 B picture data ends before macroblock {this.MbX}x{this.MbY}.");

        // FFmpeg ignores the result of the macroblock decoders here.
        if (this.Fcm == FcmIlaceField) {
          this._DecodeBMbIntfi();
          if (this.LoopFilter != 0)
            this.BIntfiLoopFilter();
        } else if (this.Fcm == FcmIlaceFrame) {
          this._DecodeBMbIntfr();
          if (this.LoopFilter != 0)
            this.PIntfrLoopFilter();
        } else {
          this._DecodeBMb();
          if (this.LoopFilter != 0)
            this.ILoopFilter();
        }
        if (this.Gb.BitsLeft < 0 || this.Gb.BitsCount < 0)
          throw new InvalidDataException($"VC-1 B picture bits overconsumption at macroblock {this.MbX}x{this.MbY}: {this.Gb.BitsCount} > {this.Gb.SizeInBits}.");
      }
      this._ShiftRowTables(false);
      this.FirstSliceLine = false;
    }
  }

  /// <summary>Reconstructs a skipped P picture as a copy of the previous anchor (FFmpeg's <c>vc1_decode_skip_blocks</c>).</summary>
  private void _DecodeSkipBlocks() {
    var last = this.LastPic;
    if (last == null)
      return;

    var picture = this.CurPic!;
    this.FirstSliceLine = true;
    for (this.MbY = this.StartMbY; this.MbY < this.EndMbY; ++this.MbY) {
      this.MbX = 0;
      this.InitBlockIndex();
      this.UpdateBlockIndex();
      Array.Copy(last.Data[0], this.MbY * 16 * this.Linesize, picture.Data[0], this.Dest[0], this.Linesize * 16);
      Array.Copy(last.Data[1], this.MbY * 8 * this.UvLinesize, picture.Data[1], this.Dest[1], this.UvLinesize * 8);
      Array.Copy(last.Data[2], this.MbY * 8 * this.UvLinesize, picture.Data[2], this.Dest[2], this.UvLinesize * 8);
      this.FirstSliceLine = false;
    }
  }

  /// <summary>
  /// Decodes the macroblock layer of the current picture, field or slice (rows <see cref="StartMbY"/> to
  /// <see cref="EndMbY"/>) into <see cref="CurPic"/> (FFmpeg's <c>ff_vc1_decode_blocks</c>).
  /// </summary>
  internal void DecodeBlocks() {
    this.Esc3LevelLength = 0;
    if (this.X8Type != 0) {
      this.DecodeIntraX8Picture();
    } else {
      this.CurBlkIdx = 0;
      this.LeftBlkIdx = -1;
      this.TopleftBlkIdx = 1;
      this.TopBlkIdx = 2;
      switch (this.PictType) {
        case PictureTypeI:
          if (this.Profile == ProfileAdvanced)
            this._DecodeIBlocksAdv();
          else
            this._DecodeIBlocks();
          break;
        case PictureTypeP:
          if (this.PFrameSkipped != 0)
            this._DecodeSkipBlocks();
          else
            this._DecodePBlocks();
          break;
        case PictureTypeB:
          if (this.BiType != 0) {
            if (this.Profile == ProfileAdvanced)
              this._DecodeIBlocksAdv();
            else
              this._DecodeIBlocks();
          } else
            this._DecodeBBlocks();
          break;
      }
    }
  }
}
