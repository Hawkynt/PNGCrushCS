namespace FileFormat.Codecs.Vc1;

/// <summary>
/// The overlap smoothing (SMPTE 421M 8.5) and in-loop deblocking (SMPTE 421M 8.6) of the VC-1 decoder, run
/// macroblock by macroblock behind the decoding loop.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/vc1_loopfilter.c</c> (LGPL-2.1-or-later). The overlap filter works on the
/// coefficient slots of <see cref="Block"/> before they are put into the picture, the loop filter on the
/// reconstructed samples of <see cref="CurPic"/>; both trail the decoder by one or two macroblock rows and columns
/// so that every edge is filtered in the order the standard prescribes.
/// </remarks>
internal sealed partial class Vc1DecoderContext {

  private const uint _LEFT_EDGE = 1u << 0;
  private const uint _RIGHT_EDGE = 1u << 1;
  private const uint _TOP_EDGE = 1u << 2;
  private const uint _BOTTOM_EDGE = 1u << 3;

  // FFmpeg filters four blocks instead of six only for AV_CODEC_FLAG_GRAY, which this decoder does not offer.
  private const int _LOOP_FILTER_BLOCK_COUNT = 6;

  #region overlap smoothing

  /// <summary>Smooths one vertical block edge of the coefficient slots (FFmpeg's <c>vc1_h_overlap_filter</c>).</summary>
  private void _HOverlapFilter(int leftSlot, int rightSlot, int leftFieldtx, int rightFieldtx, int blockNum) {
    var block = this.Block;
    switch (blockNum) {
      case 0:
        Vc1Dsp.HSOverlap(
          block, BlockOffset(leftSlot, 2),
          block, BlockOffset(rightSlot, 0),
          (leftFieldtx ^ rightFieldtx) != 0 ? 16 - 8 * leftFieldtx : 8,
          (leftFieldtx ^ rightFieldtx) != 0 ? 16 - 8 * rightFieldtx : 8,
          leftFieldtx != 0 || rightFieldtx != 0 ? 0 : 1);
        break;

      case 1:
        Vc1Dsp.HSOverlap(
          block, BlockOffset(rightSlot, 0),
          block, BlockOffset(rightSlot, 2),
          8,
          8,
          rightFieldtx != 0 ? 0 : 1);
        break;

      case 2:
        Vc1Dsp.HSOverlap(
          block, leftFieldtx == 0 && rightFieldtx != 0 ? BlockOffset(leftSlot, 2) + 8 : BlockOffset(leftSlot, 3),
          block, leftFieldtx != 0 && rightFieldtx == 0 ? BlockOffset(rightSlot, 0) + 8 : BlockOffset(rightSlot, 1),
          (leftFieldtx ^ rightFieldtx) != 0 ? 16 - 8 * leftFieldtx : 8,
          (leftFieldtx ^ rightFieldtx) != 0 ? 16 - 8 * rightFieldtx : 8,
          leftFieldtx != 0 || rightFieldtx != 0 ? 2 : 1);
        break;

      case 3:
        Vc1Dsp.HSOverlap(
          block, BlockOffset(rightSlot, 1),
          block, BlockOffset(rightSlot, 3),
          8,
          8,
          rightFieldtx != 0 ? 2 : 1);
        break;

      case 4:
      case 5:
        Vc1Dsp.HSOverlap(block, BlockOffset(leftSlot, blockNum), block, BlockOffset(rightSlot, blockNum), 8, 8, 1);
        break;
    }
  }

  /// <summary>Smooths one horizontal block edge of the coefficient slots (FFmpeg's <c>vc1_v_overlap_filter</c>).</summary>
  private void _VOverlapFilter(int topSlot, int bottomSlot, int blockNum) {
    var block = this.Block;
    switch (blockNum) {
      case 0:
        Vc1Dsp.VSOverlap(block, BlockOffset(topSlot, 1), block, BlockOffset(bottomSlot, 0));
        break;

      case 1:
        Vc1Dsp.VSOverlap(block, BlockOffset(topSlot, 3), block, BlockOffset(bottomSlot, 2));
        break;

      case 2:
        Vc1Dsp.VSOverlap(block, BlockOffset(bottomSlot, 0), block, BlockOffset(bottomSlot, 1));
        break;

      case 3:
        Vc1Dsp.VSOverlap(block, BlockOffset(bottomSlot, 2), block, BlockOffset(bottomSlot, 3));
        break;

      case 4:
      case 5:
        Vc1Dsp.VSOverlap(block, BlockOffset(topSlot, blockNum), block, BlockOffset(bottomSlot, blockNum));
        break;
    }
  }

  /// <summary>
  /// Overlap smoothing of an intra picture: the vertical edges of the current macroblock and the horizontal edges
  /// of the one before it (FFmpeg's <c>ff_vc1_i_overlap_filter</c>, SMPTE 421M 8.5).
  /// </summary>
  internal void IOverlapFilter() {
    var blockCount = _LOOP_FILTER_BLOCK_COUNT;
    var mbPos = this.MbX + this.MbY * this.MbStride;

    var topleftBlk = this.TopleftBlkIdx;
    var topBlk = this.TopBlkIdx;
    var leftBlk = this.LeftBlkIdx;
    var curBlk = this.CurBlkIdx;

    // Within a macroblock the horizontal overlap runs before the vertical one: the horizontal filter handles the
    // left and inner vertical edges of the current macroblock, the vertical filter trails by one column and row.
    for (var i = 0; i < blockCount; ++i) {
      if (this.MbX == 0 && (i & 5) != 1)
        continue;

      if (this.Pq >= 9 || (this.Profile == ProfileAdvanced &&
                           (this.Condover == CondoverAll ||
                            (this.OverFlagsPlane[mbPos] != 0 &&
                             ((i & 5) == 1 || this.OverFlagsPlane[mbPos - 1] != 0)))))
        this._HOverlapFilter(
          this.MbX != 0 ? leftBlk : curBlk, curBlk,
          this.Fcm == FcmIlaceFrame && this.MbX != 0 && this.FieldtxPlane[mbPos - 1] != 0 ? 1 : 0,
          this.Fcm == FcmIlaceFrame && this.FieldtxPlane[mbPos] != 0 ? 1 : 0,
          i);
    }

    if (this.Fcm != FcmIlaceFrame)
      for (var i = 0; i < blockCount; ++i) {
        if (this.FirstSliceLine && (i & 2) == 0)
          continue;

        if (this.MbX != 0 &&
            (this.Pq >= 9 || (this.Profile == ProfileAdvanced &&
                              (this.Condover == CondoverAll ||
                               (this.OverFlagsPlane[mbPos - 1] != 0 &&
                                ((i & 2) != 0 || this.OverFlagsPlane[mbPos - 1 - this.MbStride] != 0))))))
          this._VOverlapFilter(this.FirstSliceLine ? leftBlk : topleftBlk, leftBlk, i);
        if (this.MbX == this.MbWidth - 1 &&
            (this.Pq >= 9 || (this.Profile == ProfileAdvanced &&
                              (this.Condover == CondoverAll ||
                               (this.OverFlagsPlane[mbPos] != 0 &&
                                ((i & 2) != 0 || this.OverFlagsPlane[mbPos - this.MbStride] != 0))))))
          this._VOverlapFilter(this.FirstSliceLine ? curBlk : topBlk, curBlk, i);
      }
  }

  /// <summary>
  /// Overlap smoothing of a predicted picture, applied between intra blocks only (FFmpeg's
  /// <c>ff_vc1_p_overlap_filter</c>, SMPTE 421M 8.5).
  /// </summary>
  internal void POverlapFilter() {
    var blockCount = _LOOP_FILTER_BLOCK_COUNT;
    var mbPos = this.MbX + this.MbY * this.MbStride;

    var topleftBlk = this.TopleftBlkIdx;
    var topBlk = this.TopBlkIdx;
    var leftBlk = this.LeftBlkIdx;
    var curBlk = this.CurBlkIdx;

    for (var i = 0; i < blockCount; ++i) {
      if (this.MbX == 0 && (i & 5) != 1)
        continue;

      if (this.MbType[this.BlockIndex[i]] != 0 && this.MbType[this.BlockIndex[i] - 1] != 0)
        this._HOverlapFilter(
          this.MbX != 0 ? leftBlk : curBlk, curBlk,
          this.Fcm == FcmIlaceFrame && this.MbX != 0 && this.FieldtxPlane[mbPos - 1] != 0 ? 1 : 0,
          this.Fcm == FcmIlaceFrame && this.FieldtxPlane[mbPos] != 0 ? 1 : 0,
          i);
    }

    if (this.Fcm != FcmIlaceFrame)
      for (var i = 0; i < blockCount; ++i) {
        if (this.FirstSliceLine && (i & 2) == 0)
          continue;

        var chroma = i > 3 ? 1 : 0;
        if (this.MbX != 0 && this.MbType[this.BlockIndex[i] - 2 + chroma] != 0 &&
            this.MbType[this.BlockIndex[i] - this.BlockWrap[i] - 2 + chroma] != 0)
          this._VOverlapFilter(this.FirstSliceLine ? leftBlk : topleftBlk, leftBlk, i);
        if (this.MbX == this.MbWidth - 1)
          if (this.MbType[this.BlockIndex[i]] != 0 &&
              this.MbType[this.BlockIndex[i] - this.BlockWrap[i]] != 0)
            this._VOverlapFilter(this.FirstSliceLine ? curBlk : topBlk, curBlk, i);
      }
  }

  #endregion

  #region intra loop filter

  /// <summary>Deblocks the vertical edges of one block of an intra macroblock (FFmpeg's <c>vc1_i_h_loop_filter</c>).</summary>
  private void _IHLoopFilter(byte[] plane, int dest, uint flags, int blockNum) {
    var pq = this.Pq;

    if ((blockNum & 2) != 0)
      return;

    if ((flags & _LEFT_EDGE) == 0 || (blockNum & 5) == 1) {
      int dst;
      if (blockNum > 3)
        dst = dest;
      else
        dst = dest + (blockNum & 2) * 4 * this.Linesize + (blockNum & 1) * 8;

      if (this.Fcm == FcmIlaceFrame)
        if (blockNum > 3) {
          Vc1Dsp.HLoopFilter4(plane, dst, 2 * this.UvLinesize, pq);
          Vc1Dsp.HLoopFilter4(plane, dst + this.UvLinesize, 2 * this.UvLinesize, pq);
        } else {
          Vc1Dsp.HLoopFilter8(plane, dst, 2 * this.Linesize, pq);
          Vc1Dsp.HLoopFilter8(plane, dst + this.Linesize, 2 * this.Linesize, pq);
        }
      else if (blockNum > 3)
        Vc1Dsp.HLoopFilter8(plane, dst, this.UvLinesize, pq);
      else
        Vc1Dsp.HLoopFilter16(plane, dst, this.Linesize, pq);
    }
  }

  /// <summary>Deblocks the horizontal edges of one block of an intra macroblock (FFmpeg's <c>vc1_i_v_loop_filter</c>).</summary>
  private void _IVLoopFilter(byte[] plane, int dest, uint flags, byte fieldtx, int blockNum) {
    var pq = this.Pq;

    if ((blockNum & 5) == 1)
      return;

    if ((flags & _TOP_EDGE) == 0 || (blockNum & 2) != 0) {
      int dst;
      if (blockNum > 3)
        dst = dest;
      else
        dst = dest + (blockNum & 2) * 4 * this.Linesize + (blockNum & 1) * 8;

      if (this.Fcm == FcmIlaceFrame) {
        if (blockNum > 3) {
          Vc1Dsp.VLoopFilter8(plane, dst, 2 * this.UvLinesize, pq);
          Vc1Dsp.VLoopFilter8(plane, dst + this.UvLinesize, 2 * this.UvLinesize, pq);
        } else if (blockNum < 2 || fieldtx == 0) {
          Vc1Dsp.VLoopFilter16(plane, dst, 2 * this.Linesize, pq);
          Vc1Dsp.VLoopFilter16(plane, dst + this.Linesize, 2 * this.Linesize, pq);
        }
      } else if (blockNum > 3)
        Vc1Dsp.VLoopFilter8(plane, dst, this.UvLinesize, pq);
      else
        Vc1Dsp.VLoopFilter16(plane, dst, this.Linesize, pq);
    }
  }

  /// <summary>
  /// Deblocks an intra picture, trailing the overlap filter by one macroblock row and column (FFmpeg's
  /// <c>ff_vc1_i_loop_filter</c>, SMPTE 421M 8.6).
  /// </summary>
  internal void ILoopFilter() {
    var blockCount = _LOOP_FILTER_BLOCK_COUNT;
    var mbPos = this.MbX + this.MbY * this.MbStride;
    var data = this.CurPic!.Data;
    int dest;
    byte fieldtx;
    uint flags;

    // Within a macroblock the vertical loop filter runs before the horizontal one: the vertical filter handles
    // the top and inner horizontal edges of the last overlap-filtered macroblock, the bottom edge waits for the
    // next row, and the horizontal filter trails by one more row and column.
    if (!this.FirstSliceLine) {
      dest = this.Dest[0] - 16 * this.Linesize - 16;
      flags = this.MbY == this.StartMbY + 1 ? _TOP_EDGE : 0;
      if (this.MbX != 0) {
        fieldtx = this.FieldtxPlane[mbPos - this.MbStride - 1];
        for (var i = 0; i < blockCount; ++i)
          this._IVLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] - 8 * this.UvLinesize - 8 : dest, flags, fieldtx, i);
      }
      if (this.MbX == this.EndMbX - 1) {
        dest += 16;
        fieldtx = this.FieldtxPlane[mbPos - this.MbStride];
        for (var i = 0; i < blockCount; ++i)
          this._IVLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] - 8 * this.UvLinesize : dest, flags, fieldtx, i);
      }
    }
    if (this.MbY == this.EndMbY - 1) {
      dest = this.Dest[0] - 16;
      flags = this.FirstSliceLine ? _TOP_EDGE | _BOTTOM_EDGE : _BOTTOM_EDGE;
      if (this.MbX != 0) {
        fieldtx = this.FieldtxPlane[mbPos - 1];
        for (var i = 0; i < blockCount; ++i)
          this._IVLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] - 8 : dest, flags, fieldtx, i);
      }
      if (this.MbX == this.EndMbX - 1) {
        dest += 16;
        fieldtx = this.FieldtxPlane[mbPos];
        for (var i = 0; i < blockCount; ++i)
          this._IVLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] : dest, flags, fieldtx, i);
      }
    }

    if (this.MbY >= this.StartMbY + 2) {
      dest = this.Dest[0] - 32 * this.Linesize - 16;
      if (this.MbX != 0) {
        flags = this.MbX == 1 ? _LEFT_EDGE : 0;
        for (var i = 0; i < blockCount; ++i)
          this._IHLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] - 16 * this.UvLinesize - 8 : dest, flags, i);
      }
      if (this.MbX == this.EndMbX - 1) {
        dest += 16;
        flags = this.MbX == 0 ? _LEFT_EDGE | _RIGHT_EDGE : _RIGHT_EDGE;
        for (var i = 0; i < blockCount; ++i)
          this._IHLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] - 16 * this.UvLinesize : dest, flags, i);
      }
    }
    if (this.MbY == this.EndMbY - 1) {
      if (this.MbY >= this.StartMbY + 1) {
        dest = this.Dest[0] - 16 * this.Linesize - 16;
        if (this.MbX != 0) {
          flags = this.MbX == 1 ? _LEFT_EDGE : 0;
          for (var i = 0; i < blockCount; ++i)
            this._IHLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] - 8 * this.UvLinesize - 8 : dest, flags, i);
        }
        if (this.MbX == this.EndMbX - 1) {
          flags = this.MbX == 0 ? _LEFT_EDGE | _RIGHT_EDGE : _RIGHT_EDGE;
          dest += 16;
          for (var i = 0; i < blockCount; ++i)
            this._IHLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] - 8 * this.UvLinesize : dest, flags, i);
        }
      }
      dest = this.Dest[0] - 16;
      if (this.MbX != 0) {
        flags = this.MbX == 1 ? _LEFT_EDGE : 0;
        for (var i = 0; i < blockCount; ++i)
          this._IHLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] - 8 : dest, flags, i);
      }
      if (this.MbX == this.EndMbX - 1) {
        dest += 16;
        flags = this.MbX == 0 ? _LEFT_EDGE | _RIGHT_EDGE : _RIGHT_EDGE;
        for (var i = 0; i < blockCount; ++i)
          this._IHLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] : dest, flags, i);
      }
    }
  }

  #endregion

  #region progressive and field P picture loop filter

  /// <summary>
  /// Component <paramref name="component"/> of the motion vector <paramref name="step"/> entries after
  /// <paramref name="mvBase"/>: the luma blocks read the picture's motion field (in 8x8 block units), the chroma
  /// blocks the per-macroblock luma vector (FFmpeg passes either as the <c>int16_t (*mv)[2]</c> argument).
  /// </summary>
  private int _LoopFilterMv(int blockNum, int mvBase, int step, int component)
    => blockNum > 3
      ? this.LumaMv[2 * (mvBase + step) + component]
      : this.CurPic!.MotionVal[0][mvBase + step, component];

  /// <summary>Deblocks the vertical edges of one block of a P macroblock (FFmpeg's <c>vc1_p_h_loop_filter</c>).</summary>
  /// <param name="plane">The plane <paramref name="dest"/> points into.</param>
  /// <param name="dest">The top-left sample of the macroblock in <paramref name="plane"/>.</param>
  /// <param name="mbIdx">Index of the macroblock into <see cref="Cbp"/>, <see cref="IsIntra"/> and <see cref="Ttblk"/>.</param>
  /// <param name="mvBase">Index into the motion field (luma) or into <see cref="LumaMv"/> (chroma).</param>
  /// <param name="mvFBase">Index into <see cref="MvF"/>[0].</param>
  /// <param name="flags">The <c>*_EDGE</c> flags.</param>
  /// <param name="blockNum">The block, 0..5.</param>
  private void _PHLoopFilter(byte[] plane, int dest, int mbIdx, int mvBase, int mvFBase, uint flags, int blockNum) {
    var pq = this.Pq;
    var leftCbp = this.Cbp[mbIdx] >> (blockNum * 4);
    uint rightCbp;
    int leftIsIntra, rightIsIntra;
    int tt;
    int idx;
    var linesize = blockNum > 3 ? this.UvLinesize : this.Linesize;
    int dst;

    if (blockNum > 3)
      dst = dest;
    else
      dst = dest + (blockNum & 2) * 4 * this.Linesize + (blockNum & 1) * 8;

    if ((flags & _RIGHT_EDGE) == 0 || (blockNum & 5) == 0) {
      leftIsIntra = this.IsIntra[mbIdx] & (1 << blockNum);

      if (blockNum > 3) {
        rightIsIntra = this.IsIntra[mbIdx + 1] & (1 << blockNum);
        rightCbp = this.Cbp[mbIdx + 1] >> (blockNum * 4);
      } else if ((blockNum & 1) != 0) {
        rightIsIntra = this.IsIntra[mbIdx + 1] & (1 << (blockNum - 1));
        rightCbp = this.Cbp[mbIdx + 1] >> ((blockNum - 1) * 4);
      } else {
        rightIsIntra = this.IsIntra[mbIdx] & (1 << (blockNum + 1));
        rightCbp = this.Cbp[mbIdx] >> ((blockNum + 1) * 4);
      }

      var mvF = this.MvF[0];
      if (leftIsIntra != 0 || rightIsIntra != 0 ||
          this._LoopFilterMv(blockNum, mvBase, 0, 0) != this._LoopFilterMv(blockNum, mvBase, 1, 0) ||
          this._LoopFilterMv(blockNum, mvBase, 0, 1) != this._LoopFilterMv(blockNum, mvBase, 1, 1) ||
          (this.Fcm == FcmIlaceField && mvF[mvFBase] != mvF[mvFBase + 1]))
        Vc1Dsp.HLoopFilter8(plane, dst + 8, linesize, pq);
      else {
        idx = (int)((leftCbp | (rightCbp >> 1)) & 5);
        if ((idx & 1) != 0)
          Vc1Dsp.HLoopFilter4(plane, dst + 4 * linesize + 8, linesize, pq);
        if ((idx & 4) != 0)
          Vc1Dsp.HLoopFilter4(plane, dst + 8, linesize, pq);
      }
    }

    tt = this.Ttblk[mbIdx] >> (blockNum * 4) & 0xf;
    if (tt == Tt4X4 || tt == Tt4X8) {
      if ((leftCbp & 3) != 0)
        Vc1Dsp.HLoopFilter4(plane, dst + 4 * linesize + 4, linesize, pq);
      if ((leftCbp & 12) != 0)
        Vc1Dsp.HLoopFilter4(plane, dst + 4, linesize, pq);
    }
  }

  /// <summary>Deblocks the horizontal edges of one block of a P macroblock (FFmpeg's <c>vc1_p_v_loop_filter</c>).</summary>
  /// <param name="plane">The plane <paramref name="dest"/> points into.</param>
  /// <param name="dest">The top-left sample of the macroblock in <paramref name="plane"/>.</param>
  /// <param name="mbIdx">Index of the macroblock into <see cref="Cbp"/>, <see cref="IsIntra"/> and <see cref="Ttblk"/>.</param>
  /// <param name="mvBase">Index into the motion field (luma) or into <see cref="LumaMv"/> (chroma).</param>
  /// <param name="mvFBase">Index into <see cref="MvF"/>[0].</param>
  /// <param name="flags">The <c>*_EDGE</c> flags.</param>
  /// <param name="blockNum">The block, 0..5.</param>
  private void _PVLoopFilter(byte[] plane, int dest, int mbIdx, int mvBase, int mvFBase, uint flags, int blockNum) {
    var pq = this.Pq;
    var topCbp = this.Cbp[mbIdx] >> (blockNum * 4);
    uint bottomCbp;
    int topIsIntra, bottomIsIntra;
    int tt;
    int idx;
    var linesize = blockNum > 3 ? this.UvLinesize : this.Linesize;
    int dst;

    if (blockNum > 3)
      dst = dest;
    else
      dst = dest + (blockNum & 2) * 4 * this.Linesize + (blockNum & 1) * 8;

    if ((flags & _BOTTOM_EDGE) == 0 || blockNum < 2) {
      topIsIntra = this.IsIntra[mbIdx] & (1 << blockNum);

      if (blockNum > 3) {
        bottomIsIntra = this.IsIntra[mbIdx + this.MbStride] & (1 << blockNum);
        bottomCbp = this.Cbp[mbIdx + this.MbStride] >> (blockNum * 4);
      } else if (blockNum < 2) {
        bottomIsIntra = this.IsIntra[mbIdx] & (1 << (blockNum + 2));
        bottomCbp = this.Cbp[mbIdx] >> ((blockNum + 2) * 4);
      } else {
        bottomIsIntra = this.IsIntra[mbIdx + this.MbStride] & (1 << (blockNum - 2));
        bottomCbp = this.Cbp[mbIdx + this.MbStride] >> ((blockNum - 2) * 4);
      }

      var below = blockNum > 3 ? this.MbStride : this.B8Stride;
      var mvF = this.MvF[0];
      if (topIsIntra != 0 || bottomIsIntra != 0 ||
          this._LoopFilterMv(blockNum, mvBase, 0, 0) != this._LoopFilterMv(blockNum, mvBase, below, 0) ||
          this._LoopFilterMv(blockNum, mvBase, 0, 1) != this._LoopFilterMv(blockNum, mvBase, below, 1) ||
          (this.Fcm == FcmIlaceField && mvF[mvFBase] != mvF[mvFBase + below]))
        Vc1Dsp.VLoopFilter8(plane, dst + 8 * linesize, linesize, pq);
      else {
        idx = (int)((topCbp | (bottomCbp >> 2)) & 3);
        if ((idx & 1) != 0)
          Vc1Dsp.VLoopFilter4(plane, dst + 8 * linesize + 4, linesize, pq);
        if ((idx & 2) != 0)
          Vc1Dsp.VLoopFilter4(plane, dst + 8 * linesize, linesize, pq);
      }
    }

    tt = this.Ttblk[mbIdx] >> (blockNum * 4) & 0xf;
    if (tt == Tt4X4 || tt == Tt8X4) {
      if ((topCbp & 5) != 0)
        Vc1Dsp.VLoopFilter4(plane, dst + 4 * linesize + 4, linesize, pq);
      if ((topCbp & 10) != 0)
        Vc1Dsp.VLoopFilter4(plane, dst + 4 * linesize, linesize, pq);
    }
  }

  /// <summary>
  /// Runs <see cref="_PVLoopFilter"/> or <see cref="_PHLoopFilter"/> over the six blocks of the macroblock
  /// <paramref name="rowsUp"/> rows above and <paramref name="colsLeft"/> columns left of the current one — the
  /// pointer set-up FFmpeg's <c>ff_vc1_p_loop_filter</c> repeats for every macroblock it filters.
  /// </summary>
  private void _PLoopFilterMb(bool vertical, int rowsUp, int colsLeft, uint flags) {
    var data = this.CurPic!.Data;
    var dest = this.Dest[0] - 16 * rowsUp * this.Linesize - 16 * colsLeft;
    var mbIdx = this.MbX - rowsUp * this.MbStride - colsLeft;
    for (var i = 0; i < _LOOP_FILTER_BLOCK_COUNT; ++i) {
      int plane, dst, mvBase, mvFBase;
      if (i > 3) {
        plane = i - 3;
        dst = this.Dest[i - 3] - 8 * rowsUp * this.UvLinesize - 8 * colsLeft;
        mvBase = mbIdx;
        mvFBase = this.BlockIndex[i] - rowsUp * this.MbStride - colsLeft + this.MbOff;
      } else {
        plane = 0;
        dst = dest;
        mvBase = this.BlockIndex[i] - 2 * rowsUp * this.B8Stride - 2 * colsLeft + this.BlocksOff;
        mvFBase = mvBase;
      }

      if (vertical)
        this._PVLoopFilter(data[plane], dst, mbIdx, mvBase, mvFBase, flags, i);
      else
        this._PHLoopFilter(data[plane], dst, mbIdx, mvBase, mvFBase, flags, i);
    }
  }

  /// <summary>
  /// Deblocks a progressive or field-interlaced P picture, two macroblock rows and columns behind the decoder
  /// (FFmpeg's <c>ff_vc1_p_loop_filter</c>, SMPTE 421M 8.6).
  /// </summary>
  internal void PLoopFilter() {
    // Within a macroblock the vertical loop filter runs before the horizontal one: the vertical filter handles all
    // horizontal edges of the macroblock above the last overlap-filtered one, the horizontal filter follows one
    // iteration later.
    if (this.MbY >= this.StartMbY + 2) {
      if (this.MbX != 0)
        this._PLoopFilterMb(true, 2, 1, this.MbY == this.StartMbY + 2 ? _TOP_EDGE : 0);
      if (this.MbX == this.MbWidth - 1)
        this._PLoopFilterMb(true, 2, 0, this.MbY == this.StartMbY + 2 ? _TOP_EDGE : 0);
    }
    if (this.MbY == this.EndMbY - 1) {
      if (this.MbX != 0) {
        if (this.MbY >= this.StartMbY + 1)
          this._PLoopFilterMb(true, 1, 1, this.MbY == this.StartMbY + 1 ? _TOP_EDGE : 0);
        this._PLoopFilterMb(true, 0, 1, this.MbY == this.StartMbY ? _TOP_EDGE | _BOTTOM_EDGE : _BOTTOM_EDGE);
      }
      if (this.MbX == this.MbWidth - 1) {
        if (this.MbY >= this.StartMbY + 1)
          this._PLoopFilterMb(true, 1, 0, this.MbY == this.StartMbY + 1 ? _TOP_EDGE : 0);
        this._PLoopFilterMb(true, 0, 0, this.MbY == this.StartMbY ? _TOP_EDGE | _BOTTOM_EDGE : _BOTTOM_EDGE);
      }
    }

    if (this.MbY >= this.StartMbY + 2) {
      if (this.MbX >= 2)
        this._PLoopFilterMb(false, 2, 2, this.MbX == 2 ? _LEFT_EDGE : 0);
      if (this.MbX == this.MbWidth - 1) {
        if (this.MbX >= 1)
          this._PLoopFilterMb(false, 2, 1, this.MbX == 1 ? _LEFT_EDGE : 0);
        this._PLoopFilterMb(false, 2, 0, this.MbX != 0 ? _RIGHT_EDGE : _LEFT_EDGE | _RIGHT_EDGE);
      }
    }
    if (this.MbY == this.EndMbY - 1) {
      if (this.MbY >= this.StartMbY + 1) {
        if (this.MbX >= 2)
          this._PLoopFilterMb(false, 1, 2, this.MbX == 2 ? _LEFT_EDGE : 0);
        if (this.MbX == this.MbWidth - 1) {
          if (this.MbX >= 1)
            this._PLoopFilterMb(false, 1, 1, this.MbX == 1 ? _LEFT_EDGE : 0);
          this._PLoopFilterMb(false, 1, 0, this.MbX != 0 ? _RIGHT_EDGE : _LEFT_EDGE | _RIGHT_EDGE);
        }
      }
      if (this.MbX >= 2)
        this._PLoopFilterMb(false, 0, 2, this.MbX == 2 ? _LEFT_EDGE : 0);
      if (this.MbX == this.MbWidth - 1) {
        if (this.MbX >= 1)
          this._PLoopFilterMb(false, 0, 1, this.MbX == 1 ? _LEFT_EDGE : 0);
        this._PLoopFilterMb(false, 0, 0, this.MbX != 0 ? _RIGHT_EDGE : _LEFT_EDGE | _RIGHT_EDGE);
      }
    }
  }

  #endregion

  #region interlaced frame P picture loop filter

  /// <summary>Deblocks the vertical edges of one block of an interlaced-frame P macroblock (FFmpeg's <c>vc1_p_h_intfr_loop_filter</c>).</summary>
  private void _PHIntfrLoopFilter(byte[] plane, int dest, int mbIdx, uint flags, byte fieldtx, int blockNum) {
    var pq = this.Pq;
    int tt;
    var linesize = blockNum > 3 ? this.UvLinesize : this.Linesize;
    int dst;

    if (blockNum > 3)
      dst = dest;
    else
      dst = dest + (blockNum & 2) * 4 * this.Linesize + (blockNum & 1) * 8;

    tt = this.Ttblk[mbIdx] >> (blockNum * 4) & 0xf;
    if (blockNum < 4) {
      if (fieldtx != 0) {
        if (blockNum < 2) {
          if (tt == Tt4X4 || tt == Tt4X8)
            Vc1Dsp.HLoopFilter8(plane, dst + 4, 2 * linesize, pq);
          if ((flags & _RIGHT_EDGE) == 0 || blockNum == 0)
            Vc1Dsp.HLoopFilter8(plane, dst + 8, 2 * linesize, pq);
        } else {
          if (tt == Tt4X4 || tt == Tt4X8)
            Vc1Dsp.HLoopFilter8(plane, dst - 7 * linesize + 4, 2 * linesize, pq);
          if ((flags & _RIGHT_EDGE) == 0 || blockNum == 2)
            Vc1Dsp.HLoopFilter8(plane, dst - 7 * linesize + 8, 2 * linesize, pq);
        }
      } else {
        if (tt == Tt4X4 || tt == Tt4X8) {
          Vc1Dsp.HLoopFilter4(plane, dst + 4, 2 * linesize, pq);
          Vc1Dsp.HLoopFilter4(plane, dst + linesize + 4, 2 * linesize, pq);
        }
        if ((flags & _RIGHT_EDGE) == 0 || (blockNum & 5) == 0) {
          Vc1Dsp.HLoopFilter4(plane, dst + 8, 2 * linesize, pq);
          Vc1Dsp.HLoopFilter4(plane, dst + linesize + 8, 2 * linesize, pq);
        }
      }
    } else {
      if (tt == Tt4X4 || tt == Tt4X8) {
        Vc1Dsp.HLoopFilter4(plane, dst + 4, 2 * linesize, pq);
        Vc1Dsp.HLoopFilter4(plane, dst + linesize + 4, 2 * linesize, pq);
      }
      if ((flags & _RIGHT_EDGE) == 0) {
        Vc1Dsp.HLoopFilter4(plane, dst + 8, 2 * linesize, pq);
        Vc1Dsp.HLoopFilter4(plane, dst + linesize + 8, 2 * linesize, pq);
      }
    }
  }

  /// <summary>Deblocks the horizontal edges of one block of an interlaced-frame P macroblock (FFmpeg's <c>vc1_p_v_intfr_loop_filter</c>).</summary>
  private void _PVIntfrLoopFilter(byte[] plane, int dest, int mbIdx, uint flags, byte fieldtx, int blockNum) {
    var pq = this.Pq;
    int tt;
    var linesize = blockNum > 3 ? this.UvLinesize : this.Linesize;
    int dst;

    if (blockNum > 3)
      dst = dest;
    else
      dst = dest + (blockNum & 2) * 4 * this.Linesize + (blockNum & 1) * 8;

    tt = this.Ttblk[mbIdx] >> (blockNum * 4) & 0xf;
    if (blockNum < 4) {
      if (fieldtx != 0) {
        if (blockNum < 2) {
          if (tt == Tt4X4 || tt == Tt8X4)
            Vc1Dsp.VLoopFilter8(plane, dst + 8 * linesize, 2 * linesize, pq);
          if ((flags & _BOTTOM_EDGE) == 0)
            Vc1Dsp.VLoopFilter8(plane, dst + 16 * linesize, 2 * linesize, pq);
        } else {
          if (tt == Tt4X4 || tt == Tt8X4)
            Vc1Dsp.VLoopFilter8(plane, dst + linesize, 2 * linesize, pq);
          if ((flags & _BOTTOM_EDGE) == 0)
            Vc1Dsp.VLoopFilter8(plane, dst + 9 * linesize, 2 * linesize, pq);
        }
      } else {
        if (blockNum < 2) {
          if ((flags & _TOP_EDGE) == 0 && (tt == Tt4X4 || tt == Tt8X4)) {
            Vc1Dsp.VLoopFilter8(plane, dst + 4 * linesize, 2 * linesize, pq);
            Vc1Dsp.VLoopFilter8(plane, dst + 5 * linesize, 2 * linesize, pq);
          }
          Vc1Dsp.VLoopFilter8(plane, dst + 8 * linesize, 2 * linesize, pq);
          Vc1Dsp.VLoopFilter8(plane, dst + 9 * linesize, 2 * linesize, pq);
        } else if ((flags & _BOTTOM_EDGE) == 0) {
          if (tt == Tt4X4 || tt == Tt8X4) {
            Vc1Dsp.VLoopFilter8(plane, dst + 4 * linesize, 2 * linesize, pq);
            Vc1Dsp.VLoopFilter8(plane, dst + 5 * linesize, 2 * linesize, pq);
          }
          Vc1Dsp.VLoopFilter8(plane, dst + 8 * linesize, 2 * linesize, pq);
          Vc1Dsp.VLoopFilter8(plane, dst + 9 * linesize, 2 * linesize, pq);
        }
      }
    } else {
      if ((flags & _BOTTOM_EDGE) == 0) {
        if ((flags & _TOP_EDGE) == 0 && (tt == Tt4X4 || tt == Tt8X4)) {
          Vc1Dsp.VLoopFilter8(plane, dst + 4 * linesize, 2 * linesize, pq);
          Vc1Dsp.VLoopFilter8(plane, dst + 5 * linesize, 2 * linesize, pq);
        }
        Vc1Dsp.VLoopFilter8(plane, dst + 8 * linesize, 2 * linesize, pq);
        Vc1Dsp.VLoopFilter8(plane, dst + 9 * linesize, 2 * linesize, pq);
      }
    }
  }

  /// <summary>
  /// Runs <see cref="_PVIntfrLoopFilter"/> or <see cref="_PHIntfrLoopFilter"/> over the six blocks of the
  /// macroblock <paramref name="rowsUp"/> rows above and <paramref name="colsLeft"/> columns left of the current one,
  /// as every call site of FFmpeg's <c>ff_vc1_p_intfr_loop_filter</c> does.
  /// </summary>
  private void _PIntfrLoopFilterMb(bool vertical, int rowsUp, int colsLeft, uint flags) {
    var data = this.CurPic!.Data;
    var mbPos = this.MbX + this.MbY * this.MbStride;
    var dest = this.Dest[0] - 16 * rowsUp * this.Linesize - 16 * colsLeft;
    var mbIdx = this.MbX - rowsUp * this.MbStride - colsLeft;
    var fieldtx = this.FieldtxPlane[mbPos - rowsUp * this.MbStride - colsLeft];
    for (var i = 0; i < _LOOP_FILTER_BLOCK_COUNT; ++i) {
      var plane = i > 3 ? i - 3 : 0;
      var dst = i > 3 ? this.Dest[i - 3] - 8 * rowsUp * this.UvLinesize - 8 * colsLeft : dest;
      if (vertical)
        this._PVIntfrLoopFilter(data[plane], dst, mbIdx, flags, fieldtx, i);
      else
        this._PHIntfrLoopFilter(data[plane], dst, mbIdx, flags, fieldtx, i);
    }
  }

  /// <summary>
  /// Deblocks an interlaced-frame P picture, two macroblock rows and columns behind the decoder (FFmpeg's
  /// <c>ff_vc1_p_intfr_loop_filter</c>, SMPTE 421M 8.6).
  /// </summary>
  internal void PIntfrLoopFilter() {
    // Within a macroblock the vertical loop filter runs before the horizontal one: the vertical filter handles all
    // horizontal edges of the macroblock above the last overlap-filtered one, the horizontal filter waits for the
    // next row and column.
    if (this.MbX != 0)
      if (this.MbY >= this.StartMbY + 1)
        this._PIntfrLoopFilterMb(true, 1, 1, this.MbY == this.StartMbY + 1 ? _TOP_EDGE : 0);
    if (this.MbX == this.MbWidth - 1)
      if (this.MbY >= this.StartMbY + 1)
        this._PIntfrLoopFilterMb(true, 1, 0, this.MbY == this.StartMbY + 1 ? _TOP_EDGE : 0);
    if (this.MbY == this.EndMbY - 1) {
      if (this.MbX != 0)
        this._PIntfrLoopFilterMb(true, 0, 1, this.MbY == this.StartMbY ? _TOP_EDGE | _BOTTOM_EDGE : _BOTTOM_EDGE);
      if (this.MbX == this.MbWidth - 1)
        this._PIntfrLoopFilterMb(true, 0, 0, this.MbY == this.StartMbY ? _TOP_EDGE | _BOTTOM_EDGE : _BOTTOM_EDGE);
    }

    if (this.MbY >= this.StartMbY + 2) {
      if (this.MbX >= 2)
        this._PIntfrLoopFilterMb(false, 2, 2, this.MbX == 2 ? _LEFT_EDGE : 0);
      if (this.MbX == this.MbWidth - 1) {
        if (this.MbX >= 1)
          this._PIntfrLoopFilterMb(false, 2, 1, this.MbX == 1 ? _LEFT_EDGE : 0);
        this._PIntfrLoopFilterMb(false, 2, 0, this.MbX != 0 ? _RIGHT_EDGE : _LEFT_EDGE | _RIGHT_EDGE);
      }
    }
    if (this.MbY == this.EndMbY - 1) {
      if (this.MbY >= this.StartMbY + 1) {
        if (this.MbX >= 2)
          this._PIntfrLoopFilterMb(false, 1, 2, this.MbX == 2 ? _LEFT_EDGE : 0);
        if (this.MbX == this.MbWidth - 1) {
          if (this.MbX >= 1)
            this._PIntfrLoopFilterMb(false, 1, 1, this.MbX == 1 ? _LEFT_EDGE : 0);
          this._PIntfrLoopFilterMb(false, 1, 0, this.MbX != 0 ? _RIGHT_EDGE : _LEFT_EDGE | _RIGHT_EDGE);
        }
      }
      if (this.MbX >= 2)
        this._PIntfrLoopFilterMb(false, 0, 2, this.MbX == 2 ? _LEFT_EDGE : 0);
      if (this.MbX == this.MbWidth - 1) {
        if (this.MbX >= 1)
          this._PIntfrLoopFilterMb(false, 0, 1, this.MbX == 1 ? _LEFT_EDGE : 0);
        this._PIntfrLoopFilterMb(false, 0, 0, this.MbX != 0 ? _RIGHT_EDGE : _LEFT_EDGE | _RIGHT_EDGE);
      }
    }
  }

  #endregion

  #region interlaced field B picture loop filter

  /// <summary>Deblocks the vertical edges of one block of a field B macroblock (FFmpeg's <c>vc1_b_h_intfi_loop_filter</c>).</summary>
  private void _BHIntfiLoopFilter(byte[] plane, int dest, int mbIdx, uint flags, int blockNum) {
    var pq = this.Pq;
    int dst;
    var blockCbp = this.Cbp[mbIdx] >> (blockNum * 4);
    int tt;
    int idx;
    var linesize = blockNum > 3 ? this.UvLinesize : this.Linesize;

    if (blockNum > 3)
      dst = dest;
    else
      dst = dest + (blockNum & 2) * 4 * this.Linesize + (blockNum & 1) * 8;

    if ((flags & _RIGHT_EDGE) == 0 || (blockNum & 5) == 0)
      Vc1Dsp.HLoopFilter8(plane, dst + 8, linesize, pq);

    tt = this.Ttblk[mbIdx] >> (blockNum * 4) & 0xf;
    if (tt == Tt4X4 || tt == Tt4X8) {
      idx = (int)((blockCbp | (blockCbp >> 1)) & 5);
      if ((idx & 1) != 0)
        Vc1Dsp.HLoopFilter4(plane, dst + 4 * linesize + 4, linesize, pq);
      if ((idx & 4) != 0)
        Vc1Dsp.HLoopFilter4(plane, dst + 4, linesize, pq);
    }
  }

  /// <summary>Deblocks the horizontal edges of one block of a field B macroblock (FFmpeg's <c>vc1_b_v_intfi_loop_filter</c>).</summary>
  private void _BVIntfiLoopFilter(byte[] plane, int dest, int mbIdx, uint flags, int blockNum) {
    var pq = this.Pq;
    int dst;
    var blockCbp = this.Cbp[mbIdx] >> (blockNum * 4);
    int tt;
    int idx;
    var linesize = blockNum > 3 ? this.UvLinesize : this.Linesize;

    if (blockNum > 3)
      dst = dest;
    else
      dst = dest + (blockNum & 2) * 4 * this.Linesize + (blockNum & 1) * 8;

    if ((flags & _BOTTOM_EDGE) == 0 || blockNum < 2)
      Vc1Dsp.VLoopFilter8(plane, dst + 8 * linesize, linesize, pq);

    tt = this.Ttblk[mbIdx] >> (blockNum * 4) & 0xf;
    if (tt == Tt4X4 || tt == Tt8X4) {
      idx = (int)((blockCbp | (blockCbp >> 2)) & 3);
      if ((idx & 1) != 0)
        Vc1Dsp.VLoopFilter4(plane, dst + 4 * linesize + 4, linesize, pq);
      if ((idx & 2) != 0)
        Vc1Dsp.VLoopFilter4(plane, dst + 4 * linesize, linesize, pq);
    }
  }

  /// <summary>
  /// Deblocks an interlaced-field B picture, one macroblock row and column behind the decoder (FFmpeg's
  /// <c>ff_vc1_b_intfi_loop_filter</c>, SMPTE 421M 8.6).
  /// </summary>
  internal void BIntfiLoopFilter() {
    var blockCount = _LOOP_FILTER_BLOCK_COUNT;
    var data = this.CurPic!.Data;
    int dest;
    int mbIdx;
    uint flags;

    // Within a macroblock the vertical loop filter runs before the horizontal one: the vertical filter handles all
    // horizontal edges of the macroblock above the current one, the horizontal filter follows one iteration later.
    if (!this.FirstSliceLine) {
      dest = this.Dest[0] - 16 * this.Linesize;
      mbIdx = this.MbX - this.MbStride;
      flags = this.MbY == this.StartMbY + 1 ? _TOP_EDGE : 0;
      for (var i = 0; i < blockCount; ++i)
        this._BVIntfiLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] - 8 * this.UvLinesize : dest, mbIdx, flags, i);
    }
    if (this.MbY == this.EndMbY - 1) {
      dest = this.Dest[0];
      mbIdx = this.MbX;
      flags = this.FirstSliceLine ? _TOP_EDGE | _BOTTOM_EDGE : _BOTTOM_EDGE;
      for (var i = 0; i < blockCount; ++i)
        this._BVIntfiLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] : dest, mbIdx, flags, i);
    }

    if (!this.FirstSliceLine) {
      dest = this.Dest[0] - 16 * this.Linesize - 16;
      mbIdx = this.MbX - this.MbStride - 1;
      if (this.MbX != 0) {
        flags = this.MbX == 1 ? _LEFT_EDGE : 0;
        for (var i = 0; i < blockCount; ++i)
          this._BHIntfiLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] - 8 * this.UvLinesize - 8 : dest, mbIdx, flags, i);
      }
      if (this.MbX == this.MbWidth - 1) {
        dest += 16;
        ++mbIdx;
        flags = this.MbX == 0 ? _LEFT_EDGE | _RIGHT_EDGE : _RIGHT_EDGE;
        for (var i = 0; i < blockCount; ++i)
          this._BHIntfiLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] - 8 * this.UvLinesize : dest, mbIdx, flags, i);
      }
    }
    if (this.MbY == this.EndMbY - 1) {
      dest = this.Dest[0] - 16;
      mbIdx = this.MbX - 1;
      if (this.MbX != 0) {
        flags = this.MbX == 1 ? _LEFT_EDGE : 0;
        for (var i = 0; i < blockCount; ++i)
          this._BHIntfiLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] - 8 : dest, mbIdx, flags, i);
      }
      if (this.MbX == this.MbWidth - 1) {
        dest += 16;
        ++mbIdx;
        flags = this.MbX == 0 ? _LEFT_EDGE | _RIGHT_EDGE : _RIGHT_EDGE;
        for (var i = 0; i < blockCount; ++i)
          this._BHIntfiLoopFilter(data[i > 3 ? i - 3 : 0], i > 3 ? this.Dest[i - 3] : dest, mbIdx, flags, i);
      }
    }
  }

  #endregion
}
