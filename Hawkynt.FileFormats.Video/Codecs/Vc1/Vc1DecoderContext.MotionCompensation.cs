namespace FileFormat.Codecs.Vc1;

// Motion compensation, converted from FFmpeg's libavcodec/vc1_mc.c (LGPL-2.1-or-later, see
// THIRD-PARTY-NOTICE.FFmpeg-VC1.txt). Source positions are (buffer, offset) pairs: a reference picture plane, or
// EdgeEmuBuffer where FFmpeg redirects the source to s->sc.edge_emu_buffer.
internal sealed partial class Vc1DecoderContext {

  /// <summary>
  /// The scratch area reference blocks are copied to when they reach over the picture edge or have to be range
  /// reduced or intensity compensated (FFmpeg's <c>s->sc.edge_emu_buffer</c>); addressed with the picture's line
  /// strides like a picture plane.
  /// </summary>
  internal byte[] EdgeEmuBuffer = [];

  private static readonly byte[] _POPCOUNT4 = [0, 1, 1, 2, 1, 2, 2, 3, 1, 2, 2, 3, 2, 3, 3, 4];
  private static readonly byte[] _LUMA_INDEX2 = [0, 0, 0, 0x23, 0, 0x13, 0x03, 0, 0, 0x12, 0x02, 0, 0x01, 0, 0, 0];
  private static readonly byte[] _CHROMA_INDEX2 = [0, 0, 0, 0x01, 0, 0x02, 0x12, 0, 0, 0x03, 0x13, 0, 0x23, 0, 0, 0];
  private static readonly byte[] _RND_TBL_FIELD = [0, 0, 1, 2, 4, 4, 5, 6, 2, 2, 3, 8, 6, 6, 7, 12];

  /// <summary>
  /// Returns <see cref="EdgeEmuBuffer"/>, grown to hold every block layout the motion compensation places in it.
  /// </summary>
  /// <remarks>
  /// The deepest layout is a field picture: luma rows from 0, chroma U from 19 doubled luma strides on and chroma V
  /// nine doubled chroma strides after that, followed by 17 frame chroma rows, about 56 frame luma strides in all.
  /// </remarks>
  private byte[] _EnsureEdgeEmuBuffer() {
    var size = this.CurPic!.Linesize[0] * 64 + 64;
    if (this.EdgeEmuBuffer.Length < size)
      this.EdgeEmuBuffer = new byte[size];
    return this.EdgeEmuBuffer;
  }

  /// <summary>The median of four values: the mean of the middle two (FFmpeg's <c>median4</c>).</summary>
  private static int _Median4(int a, int b, int c, int d) {
    if (a < b) {
      if (c < d)
        return (System.Math.Min(b, d) + System.Math.Max(a, c)) / 2;
      return (System.Math.Min(b, c) + System.Math.Max(a, d)) / 2;
    }

    if (c < d)
      return (System.Math.Min(a, d) + System.Math.Max(b, c)) / 2;
    return (System.Math.Min(a, c) + System.Math.Max(b, d)) / 2;
  }

  /// <summary>Halves the contrast of a range-reduced luma reference block around 128 (FFmpeg's <c>vc1_scale_luma</c>).</summary>
  private static void _ScaleLuma(byte[] buffer, int offset, int k, int linesize) {
    for (var j = 0; j < k; ++j) {
      for (var i = 0; i < k; ++i)
        buffer[offset + i] = (byte)(((buffer[offset + i] - 128) >> 1) + 128);
      offset += linesize;
    }
  }

  /// <summary>Halves the contrast of range-reduced chroma reference blocks around 128 (FFmpeg's <c>vc1_scale_chroma</c>).</summary>
  private static void _ScaleChroma(byte[] buffer, int offsetU, int offsetV, int k, int uvlinesize) {
    for (var j = 0; j < k; ++j) {
      for (var i = 0; i < k; ++i) {
        buffer[offsetU + i] = (byte)(((buffer[offsetU + i] - 128) >> 1) + 128);
        buffer[offsetV + i] = (byte)(((buffer[offsetV + i] - 128) >> 1) + 128);
      }

      offsetU += uvlinesize;
      offsetV += uvlinesize;
    }
  }

  /// <summary>
  /// Applies intensity compensation to a luma reference block, alternating the two field tables line by line
  /// (FFmpeg's <c>vc1_lut_scale_luma</c>).
  /// </summary>
  private static void _LutScaleLuma(byte[] buffer, int offset, byte[] lut1, byte[] lut2, int k, int linesize) {
    for (var j = 0; j < k; j += 2) {
      for (var i = 0; i < k; ++i)
        buffer[offset + i] = lut1[buffer[offset + i]];
      offset += linesize;

      if (j + 1 == k)
        break;

      for (var i = 0; i < k; ++i)
        buffer[offset + i] = lut2[buffer[offset + i]];
      offset += linesize;
    }
  }

  /// <summary>
  /// Applies intensity compensation to the two chroma reference blocks, alternating the two field tables line by
  /// line (FFmpeg's <c>vc1_lut_scale_chroma</c>).
  /// </summary>
  private static void _LutScaleChroma(byte[] buffer, int offsetU, int offsetV, byte[] lut1, byte[] lut2, int k, int uvlinesize) {
    for (var j = 0; j < k; j += 2) {
      for (var i = 0; i < k; ++i) {
        buffer[offsetU + i] = lut1[buffer[offsetU + i]];
        buffer[offsetV + i] = lut1[buffer[offsetV + i]];
      }

      offsetU += uvlinesize;
      offsetV += uvlinesize;

      if (j + 1 == k)
        break;

      for (var i = 0; i < k; ++i) {
        buffer[offsetU + i] = lut2[buffer[offsetU + i]];
        buffer[offsetV + i] = lut2[buffer[offsetV + i]];
      }

      offsetU += uvlinesize;
      offsetV += uvlinesize;
    }
  }

  /// <summary>
  /// Derives the luma motion vector of a 4-MV field macroblock from the dominant field polarity of its four block
  /// vectors; returns how many of them point to the opposite field (FFmpeg's <c>get_luma_mv</c>).
  /// </summary>
  private int _GetLumaMv(int dir, ref short tx, ref short ty) {
    var mvF = this.MvF[dir];
    var idx = mvF[this.BlockIndex[0] + this.BlocksOff]
              | (mvF[this.BlockIndex[1] + this.BlocksOff] << 1)
              | (mvF[this.BlockIndex[2] + this.BlocksOff] << 2)
              | (mvF[this.BlockIndex[3] + this.BlocksOff] << 3);
    int oppCount = _POPCOUNT4[idx];

    switch (oppCount) {
      case 0:
      case 4:
        tx = (short)_Median4(this.Mv[dir, 0, 0], this.Mv[dir, 1, 0], this.Mv[dir, 2, 0], this.Mv[dir, 3, 0]);
        ty = (short)_Median4(this.Mv[dir, 0, 1], this.Mv[dir, 1, 1], this.Mv[dir, 2, 1], this.Mv[dir, 3, 1]);
        break;
      case 1:
        tx = (short)_MidPred(this.Mv[dir, idx < 2 ? 1 : 0, 0], this.Mv[dir, 1 + (idx < 4 ? 1 : 0), 0], this.Mv[dir, 2 + (idx < 8 ? 1 : 0), 0]);
        ty = (short)_MidPred(this.Mv[dir, idx < 2 ? 1 : 0, 1], this.Mv[dir, 1 + (idx < 4 ? 1 : 0), 1], this.Mv[dir, 2 + (idx < 8 ? 1 : 0), 1]);
        break;
      case 3:
        tx = (short)_MidPred(this.Mv[dir, idx > 0xd ? 1 : 0, 0], this.Mv[dir, 1 + (idx > 0xb ? 1 : 0), 0], this.Mv[dir, 2 + (idx > 0x7 ? 1 : 0), 0]);
        ty = (short)_MidPred(this.Mv[dir, idx > 0xd ? 1 : 0, 1], this.Mv[dir, 1 + (idx > 0xb ? 1 : 0), 1], this.Mv[dir, 2 + (idx > 0x7 ? 1 : 0), 1]);
        break;
      case 2:
        tx = (short)((this.Mv[dir, _LUMA_INDEX2[idx] >> 4, 0] + this.Mv[dir, _LUMA_INDEX2[idx] & 0xf, 0]) / 2);
        ty = (short)((this.Mv[dir, _LUMA_INDEX2[idx] >> 4, 1] + this.Mv[dir, _LUMA_INDEX2[idx] & 0xf, 1]) / 2);
        break;
    }

    return oppCount;
  }

  /// <summary>
  /// Derives the chroma motion vector of a 4-MV macroblock from its inter-coded block vectors; returns how many
  /// blocks are inter coded, or 0 when fewer than two are (FFmpeg's <c>get_chroma_mv</c>, SMPTE 421M 8.3.5.4.5).
  /// </summary>
  private int _GetChromaMv(int dir, ref short tx, ref short ty) {
    var idx = (this.MbType[this.BlockIndex[0]] == 0 ? 1 : 0)
              | ((this.MbType[this.BlockIndex[1]] == 0 ? 1 : 0) << 1)
              | ((this.MbType[this.BlockIndex[2]] == 0 ? 1 : 0) << 2)
              | ((this.MbType[this.BlockIndex[3]] == 0 ? 1 : 0) << 3);
    int validCount = _POPCOUNT4[idx];

    switch (validCount) {
      case 4:
        tx = (short)_Median4(this.Mv[dir, 0, 0], this.Mv[dir, 1, 0], this.Mv[dir, 2, 0], this.Mv[dir, 3, 0]);
        ty = (short)_Median4(this.Mv[dir, 0, 1], this.Mv[dir, 1, 1], this.Mv[dir, 2, 1], this.Mv[dir, 3, 1]);
        break;
      case 3:
        tx = (short)_MidPred(this.Mv[dir, idx > 0xd ? 1 : 0, 0], this.Mv[dir, 1 + (idx > 0xb ? 1 : 0), 0], this.Mv[dir, 2 + (idx > 0x7 ? 1 : 0), 0]);
        ty = (short)_MidPred(this.Mv[dir, idx > 0xd ? 1 : 0, 1], this.Mv[dir, 1 + (idx > 0xb ? 1 : 0), 1], this.Mv[dir, 2 + (idx > 0x7 ? 1 : 0), 1]);
        break;
      case 2:
        tx = (short)((this.Mv[dir, _CHROMA_INDEX2[idx] >> 4, 0] + this.Mv[dir, _CHROMA_INDEX2[idx] & 0xf, 0]) / 2);
        ty = (short)((this.Mv[dir, _CHROMA_INDEX2[idx] >> 4, 1] + this.Mv[dir, _CHROMA_INDEX2[idx] & 0xf, 1]) / 2);
        break;
      default:
        return 0;
    }

    return validCount;
  }

  /// <summary>
  /// Motion-compensates the whole current macroblock (luma 16x16 and both 8x8 chroma blocks) from the reference of
  /// direction <paramref name="dir"/> (0 forward/last, 1 backward/next) with the vector in <see cref="Mv"/>[dir, 0]
  /// (FFmpeg's <c>ff_vc1_mc_1mv</c>, SMPTE 421M 8.3.6).
  /// </summary>
  internal void Mc1Mv(int dir) {
    var vEdgePos = this.VEdgePos >> this.FieldMode;
    Vc1Picture? source;
    byte[][] luty, lutuv;
    int useIc;
    int interlace;

    if ((this.FieldMode == 0 || (this.RefFieldType[dir] == 1 && this.CurFieldType == 1)) && this.LastPic == null)
      return;

    var cur = this.CurPic!;
    var linesize = cur.Linesize[0];
    var uvlinesize = cur.Linesize[1];

    var mx = this.Mv[dir, 0, 0];
    var my = this.Mv[dir, 0, 1];

    // store motion vectors for further use in B-frames
    if (this.PictType == PictureTypeP) {
      for (var i = 0; i < 4; ++i) {
        cur.MotionVal[1][this.BlockIndex[i] + this.BlocksOff, 0] = (short)mx;
        cur.MotionVal[1][this.BlockIndex[i] + this.BlocksOff, 1] = (short)my;
      }
    }

    var uvmx = (mx + ((mx & 3) == 3 ? 1 : 0)) >> 1;
    var uvmy = (my + ((my & 3) == 3 ? 1 : 0)) >> 1;
    this.LumaMv[2 * this.MbX] = (short)uvmx;
    this.LumaMv[2 * this.MbX + 1] = (short)uvmy;

    if (this.FieldMode != 0 && this.CurFieldType != this.RefFieldType[dir]) {
      my = my - 2 + 4 * this.CurFieldType;
      uvmy = uvmy - 2 + 4 * this.CurFieldType;
    }

    // fastuvmc shall be ignored for interlaced frame picture
    if (this.Fastuvmc != 0 && this.Fcm != FcmIlaceFrame) {
      uvmx = uvmx + (uvmx < 0 ? (uvmx & 1) : -(uvmx & 1));
      uvmy = uvmy + (uvmy < 0 ? (uvmy & 1) : -(uvmy & 1));
    }

    if (dir == 0) {
      if (this.FieldMode != 0 && this.CurFieldType != this.RefFieldType[dir] && this.SecondField != 0) {
        source = cur;
        luty = this.CurrLuty;
        lutuv = this.CurrLutuv;
        useIc = this.CurrUseIc;
        interlace = 1;
      } else {
        source = this.LastPic;
        luty = this.LastLuty;
        lutuv = this.LastLutuv;
        useIc = this.LastUseIc;
        interlace = this.LastInterlaced;
      }
    } else {
      source = this.NextPic;
      luty = this.NextLuty;
      lutuv = this.NextLutuv;
      useIc = this.NextUseIc;
      interlace = this.NextInterlaced;
    }

    // Referenced frame missing.
    if (source == null)
      return;

    var bufY = source.Data[0];
    var bufU = source.Data[1];
    var bufV = source.Data[2];

    var srcX = this.MbX * 16 + (mx >> 2);
    var srcY = this.MbY * 16 + (my >> 2);
    var uvsrcX = this.MbX * 8 + (uvmx >> 2);
    var uvsrcY = this.MbY * 8 + (uvmy >> 2);

    if (this.Profile != ProfileAdvanced) {
      srcX = _Clip(srcX, -16, this.MbWidth * 16);
      srcY = _Clip(srcY, -16, this.MbHeight * 16);
      uvsrcX = _Clip(uvsrcX, -8, this.MbWidth * 8);
      uvsrcY = _Clip(uvsrcY, -8, this.MbHeight * 8);
    } else {
      srcX = _Clip(srcX, -17, this.Width);
      uvsrcX = _Clip(uvsrcX, -8, this.Width >> 1);
      if (this.Fcm == FcmIlaceFrame) {
        srcY = _Clip(srcY, -18 + (srcY & 1), this.Height + (srcY & 1));
        uvsrcY = _Clip(uvsrcY, -8 + (uvsrcY & 1), (this.Height >> 1) + (uvsrcY & 1));
      } else {
        srcY = _Clip(srcY, -18, this.Height + 1);
        uvsrcY = _Clip(uvsrcY, -8, this.Height >> 1);
      }
    }

    var offY = srcY * this.Linesize + srcX;
    var offU = uvsrcY * this.UvLinesize + uvsrcX;
    var offV = uvsrcY * this.UvLinesize + uvsrcX;

    if (this.FieldMode != 0 && this.RefFieldType[dir] != 0) {
      offY += linesize;
      offU += uvlinesize;
      offV += uvlinesize;
    }

    if (this.Rangeredfrm != 0 || useIc != 0
        || this.HEdgePos < 22 || vEdgePos < 22
        || (uint)(srcX - this.Mspel) > (uint)(this.HEdgePos - (mx & 3) - 16 - this.Mspel * 3)
        || (uint)(srcY - 1) > (uint)(vEdgePos - (my & 3) - 16 - 3)) {
      var buffer = this._EnsureEdgeEmuBuffer();
      var ubuf = 19 * this.Linesize;
      var vbuf = ubuf + 9 * this.UvLinesize;
      var k = 17 + this.Mspel * 2;

      offY -= this.Mspel * (1 + this.Linesize);
      if (interlace != 0) {
        Vc1Dsp.EmulatedEdgeMc(buffer, 0, bufY, offY, linesize << 1, linesize << 1,
          k, this.FieldMode != 0 ? k : (k + 1) >> 1,
          srcX - this.Mspel, (srcY - this.Mspel) >> (this.FieldMode == 0 ? 1 : 0),
          this.HEdgePos, this.VEdgePos >> 1);
        if (this.FieldMode == 0)
          Vc1Dsp.EmulatedEdgeMc(buffer, linesize, bufY, offY + linesize, linesize << 1, linesize << 1,
            k, k >> 1,
            srcX - this.Mspel, (srcY - this.Mspel + 1) >> 1,
            this.HEdgePos, this.VEdgePos >> 1);
      } else
        Vc1Dsp.EmulatedEdgeMc(buffer, 0, bufY, offY, linesize, linesize,
          k, this.FieldMode != 0 ? (k << 1) - 1 : k,
          srcX - this.Mspel,
          this.FieldMode != 0 ? 2 * (srcY - this.Mspel) + this.RefFieldType[dir] : srcY - this.Mspel,
          this.HEdgePos, this.VEdgePos);

      bufY = buffer;
      offY = 0;
      if (interlace != 0) {
        Vc1Dsp.EmulatedEdgeMc(buffer, ubuf, bufU, offU, uvlinesize << 1, uvlinesize << 1,
          9, this.FieldMode != 0 ? 9 : 5,
          uvsrcX, uvsrcY >> (this.FieldMode == 0 ? 1 : 0),
          this.HEdgePos >> 1, this.VEdgePos >> 2);
        Vc1Dsp.EmulatedEdgeMc(buffer, vbuf, bufV, offV, uvlinesize << 1, uvlinesize << 1,
          9, this.FieldMode != 0 ? 9 : 5,
          uvsrcX, uvsrcY >> (this.FieldMode == 0 ? 1 : 0),
          this.HEdgePos >> 1, this.VEdgePos >> 2);
        if (this.FieldMode == 0) {
          Vc1Dsp.EmulatedEdgeMc(buffer, ubuf + uvlinesize, bufU, offU + uvlinesize, uvlinesize << 1, uvlinesize << 1,
            9, 4,
            uvsrcX, (uvsrcY + 1) >> 1,
            this.HEdgePos >> 1, this.VEdgePos >> 2);
          Vc1Dsp.EmulatedEdgeMc(buffer, vbuf + uvlinesize, bufV, offV + uvlinesize, uvlinesize << 1, uvlinesize << 1,
            9, 4,
            uvsrcX, (uvsrcY + 1) >> 1,
            this.HEdgePos >> 1, this.VEdgePos >> 2);
        }
      } else {
        Vc1Dsp.EmulatedEdgeMc(buffer, ubuf, bufU, offU, uvlinesize, uvlinesize,
          9, this.FieldMode != 0 ? 17 : 9,
          uvsrcX, this.FieldMode != 0 ? 2 * uvsrcY + this.RefFieldType[dir] : uvsrcY,
          this.HEdgePos >> 1, this.VEdgePos >> 1);
        Vc1Dsp.EmulatedEdgeMc(buffer, vbuf, bufV, offV, uvlinesize, uvlinesize,
          9, this.FieldMode != 0 ? 17 : 9,
          uvsrcX, this.FieldMode != 0 ? 2 * uvsrcY + this.RefFieldType[dir] : uvsrcY,
          this.HEdgePos >> 1, this.VEdgePos >> 1);
      }

      bufU = buffer;
      offU = ubuf;
      bufV = buffer;
      offV = vbuf;

      // if we deal with range reduction we need to scale source blocks
      if (this.Rangeredfrm != 0) {
        _ScaleLuma(buffer, 0, k, this.Linesize);
        _ScaleChroma(buffer, ubuf, vbuf, 9, this.UvLinesize);
      }

      // if we deal with intensity compensation we need to scale source blocks
      if (useIc != 0) {
        _LutScaleLuma(buffer, 0,
          luty[this.FieldMode != 0 ? this.RefFieldType[dir] : ((0 + srcY - this.Mspel) & 1)],
          luty[this.FieldMode != 0 ? this.RefFieldType[dir] : ((1 + srcY - this.Mspel) & 1)],
          k, this.Linesize);
        _LutScaleChroma(buffer, ubuf, vbuf,
          lutuv[this.FieldMode != 0 ? this.RefFieldType[dir] : ((0 + uvsrcY) & 1)],
          lutuv[this.FieldMode != 0 ? this.RefFieldType[dir] : ((1 + uvsrcY) & 1)],
          9, this.UvLinesize);
      }

      offY += this.Mspel * (1 + this.Linesize);
    }

    int dxy;
    if (this.Mspel != 0) {
      dxy = ((my & 3) << 2) | (mx & 3);
      Vc1Dsp.PutVc1Mspel(0, dxy, cur.Data[0], this.Dest[0], bufY, offY, this.Linesize, this.Rnd);
    } else { // hpel mc - always used for luma
      dxy = (my & 2) | ((mx & 2) >> 1);
      if (this.Rnd == 0)
        Vc1Dsp.PutPixels(0, dxy, cur.Data[0], this.Dest[0], bufY, offY, this.Linesize, 16);
      else
        Vc1Dsp.PutNoRndPixels(0, dxy, cur.Data[0], this.Dest[0], bufY, offY, this.Linesize, 16);
    }

    // Chroma MC always uses qpel bilinear
    uvmx = (uvmx & 3) << 1;
    uvmy = (uvmy & 3) << 1;
    if (this.Rnd == 0) {
      Vc1Dsp.PutH264Chroma(0, cur.Data[1], this.Dest[1], bufU, offU, this.UvLinesize, 8, uvmx, uvmy);
      Vc1Dsp.PutH264Chroma(0, cur.Data[2], this.Dest[2], bufV, offV, this.UvLinesize, 8, uvmx, uvmy);
    } else {
      Vc1Dsp.PutNoRndVc1Chroma(0, cur.Data[1], this.Dest[1], bufU, offU, this.UvLinesize, 8, uvmx, uvmy);
      Vc1Dsp.PutNoRndVc1Chroma(0, cur.Data[2], this.Dest[2], bufV, offV, this.UvLinesize, 8, uvmx, uvmy);
    }

    if (this.FieldMode != 0) {
      var opposite = (byte)(this.CurFieldType != this.RefFieldType[dir] ? 1 : 0);
      this.MvF[dir][this.BlockIndex[4] + this.MbOff] = opposite;
      this.MvF[dir][this.BlockIndex[5] + this.MbOff] = opposite;
    }
  }

  /// <summary>
  /// Motion-compensates luma block <paramref name="n"/> of a 4-MV macroblock from the reference of direction
  /// <paramref name="dir"/>, averaging into the destination when <paramref name="avg"/> is set
  /// (FFmpeg's <c>ff_vc1_mc_4mv_luma</c>).
  /// </summary>
  internal void Mc4MvLuma(int n, int dir, int avg) {
    Vc1Picture? source;
    byte[][] luty;
    int useIc;
    int interlace;
    int off;
    var fieldmv = this.Fcm == FcmIlaceFrame ? (int)this.BlkMvType[this.BlockIndex[n]] : 0;
    var vEdgePos = this.VEdgePos >> this.FieldMode;

    if ((this.FieldMode == 0 || (this.RefFieldType[dir] == 1 && this.CurFieldType == 1)) && this.LastPic == null)
      return;

    var cur = this.CurPic!;
    var linesize = cur.Linesize[0];

    var mx = this.Mv[dir, n, 0];
    var my = this.Mv[dir, n, 1];

    if (dir == 0) {
      if (this.FieldMode != 0 && this.CurFieldType != this.RefFieldType[dir] && this.SecondField != 0) {
        source = cur;
        luty = this.CurrLuty;
        useIc = this.CurrUseIc;
        interlace = 1;
      } else {
        source = this.LastPic;
        luty = this.LastLuty;
        useIc = this.LastUseIc;
        interlace = this.LastInterlaced;
      }
    } else {
      source = this.NextPic;
      luty = this.NextLuty;
      useIc = this.NextUseIc;
      interlace = this.NextInterlaced;
    }

    // Referenced frame missing.
    if (source == null)
      return;

    var bufY = source.Data[0];

    if (this.FieldMode != 0) {
      if (this.CurFieldType != this.RefFieldType[dir])
        my = my - 2 + 4 * this.CurFieldType;
    }

    if (this.PictType == PictureTypeP && n == 3 && this.FieldMode != 0) {
      var chromaField = cur.MotionVal[1];
      var oppCount = this._GetLumaMv(0,
        ref chromaField[this.BlockIndex[0] + this.BlocksOff, 0],
        ref chromaField[this.BlockIndex[0] + this.BlocksOff, 1]);
      var f = (byte)(oppCount > 2 ? 1 : 0);
      for (var k = 0; k < 4; ++k)
        this.MvF[1][this.BlockIndex[k] + this.BlocksOff] = f;
    }

    if (this.Fcm == FcmIlaceFrame) { // not sure if needed for other types of picture
      var width = this.Width;
      var height = this.Height >> 1;
      if (this.PictType == PictureTypeP) {
        cur.MotionVal[1][this.BlockIndex[n] + this.BlocksOff, 0] = (short)mx;
        cur.MotionVal[1][this.BlockIndex[n] + this.BlocksOff, 1] = (short)my;
      }

      var qx = this.MbX * 16 + (mx >> 2);
      var qy = this.MbY * 8 + (my >> 3);

      if (qx < -17)
        mx -= 4 * (qx + 17);
      else if (qx > width)
        mx -= 4 * (qx - width);
      if (qy < -18)
        my -= 8 * (qy + 18);
      else if (qy > height + 1)
        my -= 8 * (qy - height - 1);
    }

    if (this.Fcm == FcmIlaceFrame && fieldmv != 0)
      off = (n > 1 ? this.Linesize : 0) + (n & 1) * 8;
    else
      off = this.Linesize * 4 * (n & 2) + (n & 1) * 8;

    var srcX = this.MbX * 16 + (n & 1) * 8 + (mx >> 2);
    int srcY;
    if (fieldmv == 0)
      srcY = this.MbY * 16 + (n & 2) * 4 + (my >> 2);
    else
      srcY = this.MbY * 16 + (n > 1 ? 1 : 0) + (my >> 2);

    if (this.Profile != ProfileAdvanced) {
      srcX = _Clip(srcX, -16, this.MbWidth * 16);
      srcY = _Clip(srcY, -16, this.MbHeight * 16);
    } else {
      srcX = _Clip(srcX, -17, this.Width);
      if (this.Fcm == FcmIlaceFrame)
        srcY = _Clip(srcY, -18 + (srcY & 1), this.Height + (srcY & 1));
      else
        srcY = _Clip(srcY, -18, this.Height + 1);
    }

    var offY = srcY * this.Linesize + srcX;
    if (this.FieldMode != 0 && this.RefFieldType[dir] != 0)
      offY += linesize;

    if (this.Rangeredfrm != 0 || useIc != 0
        || this.HEdgePos < 13 || vEdgePos < 23
        || (uint)(srcX - this.Mspel) > (uint)(this.HEdgePos - (mx & 3) - 8 - this.Mspel * 2)
        || (uint)(srcY - (this.Mspel << fieldmv)) > (uint)(vEdgePos - (my & 3) - ((8 + this.Mspel * 2) << fieldmv))) {
      var buffer = this._EnsureEdgeEmuBuffer();
      var k = 9 + this.Mspel * 2;

      offY -= this.Mspel * (1 + (this.Linesize << fieldmv));
      // check emulate edge stride and offset
      if (interlace != 0) {
        Vc1Dsp.EmulatedEdgeMc(buffer, 0, bufY, offY, linesize << 1, linesize << 1,
          k, this.FieldMode != 0 ? k : ((k << fieldmv) + 1) >> 1,
          srcX - this.Mspel, (srcY - (this.Mspel << fieldmv)) >> (this.FieldMode == 0 ? 1 : 0),
          this.HEdgePos, this.VEdgePos >> 1);
        if (this.FieldMode == 0 && fieldmv == 0)
          Vc1Dsp.EmulatedEdgeMc(buffer, linesize, bufY, offY + linesize, linesize << 1, linesize << 1,
            k, k >> 1,
            srcX - this.Mspel, (srcY - this.Mspel + 1) >> 1,
            this.HEdgePos, this.VEdgePos >> 1);
      } else
        Vc1Dsp.EmulatedEdgeMc(buffer, 0, bufY, offY, linesize, linesize,
          k, this.FieldMode != 0 ? (k << 1) - 1 : k << fieldmv,
          srcX - this.Mspel,
          this.FieldMode != 0 ? 2 * (srcY - this.Mspel) + this.RefFieldType[dir] : srcY - (this.Mspel << fieldmv),
          this.HEdgePos, this.VEdgePos);

      bufY = buffer;
      offY = 0;

      // if we deal with range reduction we need to scale source blocks
      if (this.Rangeredfrm != 0)
        _ScaleLuma(buffer, 0, k, this.Linesize << fieldmv);

      // if we deal with intensity compensation we need to scale source blocks
      if (useIc != 0)
        _LutScaleLuma(buffer, 0,
          luty[this.FieldMode != 0 ? this.RefFieldType[dir] : (((0 << fieldmv) + srcY - (this.Mspel << fieldmv)) & 1)],
          luty[this.FieldMode != 0 ? this.RefFieldType[dir] : (((1 << fieldmv) + srcY - (this.Mspel << fieldmv)) & 1)],
          k, this.Linesize << fieldmv);

      offY += this.Mspel * (1 + (this.Linesize << fieldmv));
    }

    int dxy;
    if (this.Mspel != 0) {
      dxy = ((my & 3) << 2) | (mx & 3);
      if (avg != 0)
        Vc1Dsp.AvgVc1Mspel(1, dxy, cur.Data[0], this.Dest[0] + off, bufY, offY, this.Linesize << fieldmv, this.Rnd);
      else
        Vc1Dsp.PutVc1Mspel(1, dxy, cur.Data[0], this.Dest[0] + off, bufY, offY, this.Linesize << fieldmv, this.Rnd);
    } else { // hpel mc - always used for luma
      dxy = (my & 2) | ((mx & 2) >> 1);
      if (this.Rnd == 0)
        Vc1Dsp.PutPixels(1, dxy, cur.Data[0], this.Dest[0] + off, bufY, offY, this.Linesize, 8);
      else
        Vc1Dsp.PutNoRndPixels(1, dxy, cur.Data[0], this.Dest[0] + off, bufY, offY, this.Linesize, 8);
    }
  }

  /// <summary>
  /// Motion-compensates both chroma blocks of a 4-MV macroblock with the chroma vector derived from its luma
  /// vectors (FFmpeg's <c>ff_vc1_mc_4mv_chroma</c>, SMPTE 421M 8.3.5.4.5).
  /// </summary>
  internal void Mc4MvChroma(int dir) {
    short tx = 0, ty = 0;
    int chromaRefType;
    var vEdgePos = this.VEdgePos >> this.FieldMode;
    Vc1Picture? source;
    byte[][] lutuv;
    int useIc;
    int interlace;

    if (this.FieldMode == 0 && this.LastPic == null)
      return;

    var cur = this.CurPic!;

    // calculate chroma MV vector from four luma MVs
    if (this.FieldMode == 0 || this.Numref == 0) {
      var validCount = this._GetChromaMv(dir, ref tx, ref ty);
      if (validCount == 0) {
        cur.MotionVal[1][this.BlockIndex[0] + this.BlocksOff, 0] = 0;
        cur.MotionVal[1][this.BlockIndex[0] + this.BlocksOff, 1] = 0;
        this.LumaMv[2 * this.MbX] = this.LumaMv[2 * this.MbX + 1] = 0;
        return; // no need to do MC for intra blocks
      }

      chromaRefType = this.RefFieldType[dir];
    } else {
      var oppCount = this._GetLumaMv(dir, ref tx, ref ty);
      chromaRefType = this.CurFieldType ^ (oppCount > 2 ? 1 : 0);
    }

    if (this.FieldMode != 0 && chromaRefType == 1 && this.CurFieldType == 1 && this.LastPic == null)
      return;
    cur.MotionVal[1][this.BlockIndex[0] + this.BlocksOff, 0] = tx;
    cur.MotionVal[1][this.BlockIndex[0] + this.BlocksOff, 1] = ty;

    var uvlinesize = cur.Linesize[1];

    var uvmx = (tx + ((tx & 3) == 3 ? 1 : 0)) >> 1;
    var uvmy = (ty + ((ty & 3) == 3 ? 1 : 0)) >> 1;

    this.LumaMv[2 * this.MbX] = (short)uvmx;
    this.LumaMv[2 * this.MbX + 1] = (short)uvmy;

    if (this.Fastuvmc != 0) {
      uvmx = uvmx + (uvmx < 0 ? (uvmx & 1) : -(uvmx & 1));
      uvmy = uvmy + (uvmy < 0 ? (uvmy & 1) : -(uvmy & 1));
    }

    // Field conversion bias
    if (this.CurFieldType != chromaRefType)
      uvmy += 2 - 4 * chromaRefType;

    var uvsrcX = this.MbX * 8 + (uvmx >> 2);
    var uvsrcY = this.MbY * 8 + (uvmy >> 2);

    if (this.Profile != ProfileAdvanced) {
      uvsrcX = _Clip(uvsrcX, -8, this.MbWidth * 8);
      uvsrcY = _Clip(uvsrcY, -8, this.MbHeight * 8);
    } else {
      uvsrcX = _Clip(uvsrcX, -8, this.Width >> 1);
      uvsrcY = _Clip(uvsrcY, -8, this.Height >> 1);
    }

    if (dir == 0) {
      if (this.FieldMode != 0 && this.CurFieldType != chromaRefType && this.SecondField != 0) {
        source = cur;
        lutuv = this.CurrLutuv;
        useIc = this.CurrUseIc;
        interlace = 1;
      } else {
        source = this.LastPic;
        lutuv = this.LastLutuv;
        useIc = this.LastUseIc;
        interlace = this.LastInterlaced;
      }
    } else {
      source = this.NextPic;
      lutuv = this.NextLutuv;
      useIc = this.NextUseIc;
      interlace = this.NextInterlaced;
    }

    // Referenced frame missing.
    if (source == null)
      return;

    var bufU = source.Data[1];
    var bufV = source.Data[2];
    var offU = uvsrcY * this.UvLinesize + uvsrcX;
    var offV = uvsrcY * this.UvLinesize + uvsrcX;

    if (this.FieldMode != 0) {
      if (chromaRefType != 0) {
        offU += uvlinesize;
        offV += uvlinesize;
      }
    }

    if (this.Rangeredfrm != 0 || useIc != 0
        || this.HEdgePos < 18 || vEdgePos < 18
        || (uint)uvsrcX > (uint)((this.HEdgePos >> 1) - 9)
        || (uint)uvsrcY > (uint)((vEdgePos >> 1) - 9)) {
      var buffer = this._EnsureEdgeEmuBuffer();
      if (interlace != 0) {
        Vc1Dsp.EmulatedEdgeMc(buffer, 0, bufU, offU, uvlinesize << 1, uvlinesize << 1,
          9, this.FieldMode != 0 ? 9 : 5,
          uvsrcX, uvsrcY >> (this.FieldMode == 0 ? 1 : 0),
          this.HEdgePos >> 1, this.VEdgePos >> 2);
        Vc1Dsp.EmulatedEdgeMc(buffer, 16, bufV, offV, uvlinesize << 1, uvlinesize << 1,
          9, this.FieldMode != 0 ? 9 : 5,
          uvsrcX, uvsrcY >> (this.FieldMode == 0 ? 1 : 0),
          this.HEdgePos >> 1, this.VEdgePos >> 2);
        if (this.FieldMode == 0) {
          Vc1Dsp.EmulatedEdgeMc(buffer, uvlinesize, bufU, offU + uvlinesize, uvlinesize << 1, uvlinesize << 1,
            9, 4,
            uvsrcX, (uvsrcY + 1) >> 1,
            this.HEdgePos >> 1, this.VEdgePos >> 2);
          Vc1Dsp.EmulatedEdgeMc(buffer, 16 + uvlinesize, bufV, offV + uvlinesize, uvlinesize << 1, uvlinesize << 1,
            9, 4,
            uvsrcX, (uvsrcY + 1) >> 1,
            this.HEdgePos >> 1, this.VEdgePos >> 2);
        }
      } else {
        Vc1Dsp.EmulatedEdgeMc(buffer, 0, bufU, offU, uvlinesize, uvlinesize,
          9, this.FieldMode != 0 ? 17 : 9,
          uvsrcX, this.FieldMode != 0 ? 2 * uvsrcY + chromaRefType : uvsrcY,
          this.HEdgePos >> 1, this.VEdgePos >> 1);
        Vc1Dsp.EmulatedEdgeMc(buffer, 16, bufV, offV, uvlinesize, uvlinesize,
          9, this.FieldMode != 0 ? 17 : 9,
          uvsrcX, this.FieldMode != 0 ? 2 * uvsrcY + chromaRefType : uvsrcY,
          this.HEdgePos >> 1, this.VEdgePos >> 1);
      }

      bufU = buffer;
      offU = 0;
      bufV = buffer;
      offV = 16;

      // if we deal with range reduction we need to scale source blocks
      if (this.Rangeredfrm != 0)
        _ScaleChroma(buffer, 0, 16, 9, this.UvLinesize);

      // if we deal with intensity compensation we need to scale source blocks
      if (useIc != 0)
        _LutScaleChroma(buffer, 0, 16,
          lutuv[this.FieldMode != 0 ? chromaRefType : ((0 + uvsrcY) & 1)],
          lutuv[this.FieldMode != 0 ? chromaRefType : ((1 + uvsrcY) & 1)],
          9, this.UvLinesize);
    }

    // Chroma MC always uses qpel bilinear
    uvmx = (uvmx & 3) << 1;
    uvmy = (uvmy & 3) << 1;
    if (this.Rnd == 0) {
      Vc1Dsp.PutH264Chroma(0, cur.Data[1], this.Dest[1], bufU, offU, this.UvLinesize, 8, uvmx, uvmy);
      Vc1Dsp.PutH264Chroma(0, cur.Data[2], this.Dest[2], bufV, offV, this.UvLinesize, 8, uvmx, uvmy);
    } else {
      Vc1Dsp.PutNoRndVc1Chroma(0, cur.Data[1], this.Dest[1], bufU, offU, this.UvLinesize, 8, uvmx, uvmy);
      Vc1Dsp.PutNoRndVc1Chroma(0, cur.Data[2], this.Dest[2], bufV, offV, this.UvLinesize, 8, uvmx, uvmy);
    }

    if (this.FieldMode != 0) {
      var opposite = (byte)(this.CurFieldType != chromaRefType ? 1 : 0);
      this.MvF[dir][this.BlockIndex[4] + this.MbOff] = opposite;
      this.MvF[dir][this.BlockIndex[5] + this.MbOff] = opposite;
    }
  }

  /// <summary>
  /// Motion-compensates the chroma of a 4-MV interlaced frame macroblock as four 4x4 blocks per plane; blocks 0-1
  /// use direction <paramref name="dir"/>, blocks 2-3 <paramref name="dir2"/> (FFmpeg's <c>ff_vc1_mc_4mv_chroma4</c>).
  /// </summary>
  internal void Mc4MvChroma4(int dir, int dir2, int avg) {
    System.Span<int> uvmxField = stackalloc int[4];
    System.Span<int> uvmyField = stackalloc int[4];
    int tx, ty;
    int fieldmv = this.BlkMvType[this.BlockIndex[0]];
    var vDist = fieldmv != 0 ? 1 : 4; // vertical offset for lower sub-blocks
    var vEdgePos = this.VEdgePos >> 1;
    Vc1Picture? source;
    byte[][] lutuv;
    int useIc;
    int interlace;

    var cur = this.CurPic!;
    var uvlinesize = cur.Linesize[1];

    for (var i = 0; i < 4; ++i) {
      var d = i < 2 ? dir : dir2;
      tx = this.Mv[d, i, 0];
      uvmxField[i] = (tx + ((tx & 3) == 3 ? 1 : 0)) >> 1;
      ty = this.Mv[d, i, 1];
      if (fieldmv != 0)
        uvmyField[i] = (ty >> 4) * 8 + _RND_TBL_FIELD[ty & 0xF];
      else
        uvmyField[i] = (ty + ((ty & 3) == 3 ? 1 : 0)) >> 1;
    }

    for (var i = 0; i < 4; ++i) {
      var off = (i & 1) * 4 + ((i & 2) != 0 ? vDist * this.UvLinesize : 0);
      var uvsrcX = this.MbX * 8 + (i & 1) * 4 + (uvmxField[i] >> 2);
      var uvsrcY = this.MbY * 8 + ((i & 2) != 0 ? vDist : 0) + (uvmyField[i] >> 2);
      // FFmpeg clamps here instead of applying the chroma pull-back of the reference decoder (vc1CROPMV_ChromaPullBack)
      uvsrcX = _Clip(uvsrcX, -8, this.Width >> 1);
      if (this.Fcm == FcmIlaceFrame)
        uvsrcY = _Clip(uvsrcY, -8 + (uvsrcY & 1), (this.Height >> 1) + (uvsrcY & 1));
      else
        uvsrcY = _Clip(uvsrcY, -8, this.Height >> 1);
      if ((i < 2 ? dir : dir2) != 0) {
        source = this.NextPic;
        lutuv = this.NextLutuv;
        useIc = this.NextUseIc;
        interlace = this.NextInterlaced;
      } else {
        source = this.LastPic;
        lutuv = this.LastLutuv;
        useIc = this.LastUseIc;
        interlace = this.LastInterlaced;
      }

      if (source == null)
        return;

      var bufU = source.Data[1];
      var bufV = source.Data[2];
      var offU = uvsrcY * this.UvLinesize + uvsrcX;
      var offV = uvsrcY * this.UvLinesize + uvsrcX;
      uvmxField[i] = (uvmxField[i] & 3) << 1;
      uvmyField[i] = (uvmyField[i] & 3) << 1;

      if (useIc != 0
          || this.HEdgePos < 10 || vEdgePos < (5 << fieldmv)
          || (uint)uvsrcX > (uint)((this.HEdgePos >> 1) - 5)
          || (uint)uvsrcY > (uint)(vEdgePos - (5 << fieldmv))) {
        var buffer = this._EnsureEdgeEmuBuffer();
        if (interlace != 0) {
          Vc1Dsp.EmulatedEdgeMc(buffer, 0, bufU, offU, uvlinesize << 1, uvlinesize << 1,
            5, ((5 << fieldmv) + 1) >> 1,
            uvsrcX, uvsrcY >> 1,
            this.HEdgePos >> 1, this.VEdgePos >> 2);
          Vc1Dsp.EmulatedEdgeMc(buffer, 16, bufV, offV, uvlinesize << 1, uvlinesize << 1,
            5, ((5 << fieldmv) + 1) >> 1,
            uvsrcX, uvsrcY >> 1,
            this.HEdgePos >> 1, this.VEdgePos >> 2);
          if (fieldmv == 0) {
            Vc1Dsp.EmulatedEdgeMc(buffer, uvlinesize, bufU, offU + uvlinesize, uvlinesize << 1, uvlinesize << 1,
              5, 2,
              uvsrcX, (uvsrcY + 1) >> 1,
              this.HEdgePos >> 1, this.VEdgePos >> 2);
            Vc1Dsp.EmulatedEdgeMc(buffer, 16 + uvlinesize, bufV, offV + uvlinesize, uvlinesize << 1, uvlinesize << 1,
              5, 2,
              uvsrcX, (uvsrcY + 1) >> 1,
              this.HEdgePos >> 1, this.VEdgePos >> 2);
          }
        } else {
          Vc1Dsp.EmulatedEdgeMc(buffer, 0, bufU, offU, uvlinesize, uvlinesize,
            5, 5 << fieldmv,
            uvsrcX, uvsrcY,
            this.HEdgePos >> 1, this.VEdgePos >> 1);
          Vc1Dsp.EmulatedEdgeMc(buffer, 16, bufV, offV, uvlinesize, uvlinesize,
            5, 5 << fieldmv,
            uvsrcX, uvsrcY,
            this.HEdgePos >> 1, this.VEdgePos >> 1);
        }

        bufU = buffer;
        offU = 0;
        bufV = buffer;
        offV = 16;

        // if we deal with intensity compensation we need to scale source blocks
        if (useIc != 0)
          _LutScaleChroma(buffer, 0, 16,
            lutuv[(uvsrcY + (0 << fieldmv)) & 1],
            lutuv[(uvsrcY + (1 << fieldmv)) & 1],
            5, this.UvLinesize << fieldmv);
      }

      if (avg != 0) {
        if (this.Rnd == 0) {
          Vc1Dsp.AvgH264Chroma(1, cur.Data[1], this.Dest[1] + off, bufU, offU, this.UvLinesize << fieldmv, 4, uvmxField[i], uvmyField[i]);
          Vc1Dsp.AvgH264Chroma(1, cur.Data[2], this.Dest[2] + off, bufV, offV, this.UvLinesize << fieldmv, 4, uvmxField[i], uvmyField[i]);
        } else {
          Vc1Dsp.AvgNoRndVc1Chroma(1, cur.Data[1], this.Dest[1] + off, bufU, offU, this.UvLinesize << fieldmv, 4, uvmxField[i], uvmyField[i]);
          Vc1Dsp.AvgNoRndVc1Chroma(1, cur.Data[2], this.Dest[2] + off, bufV, offV, this.UvLinesize << fieldmv, 4, uvmxField[i], uvmyField[i]);
        }
      } else {
        if (this.Rnd == 0) {
          Vc1Dsp.PutH264Chroma(1, cur.Data[1], this.Dest[1] + off, bufU, offU, this.UvLinesize << fieldmv, 4, uvmxField[i], uvmyField[i]);
          Vc1Dsp.PutH264Chroma(1, cur.Data[2], this.Dest[2] + off, bufV, offV, this.UvLinesize << fieldmv, 4, uvmxField[i], uvmyField[i]);
        } else {
          Vc1Dsp.PutNoRndVc1Chroma(1, cur.Data[1], this.Dest[1] + off, bufU, offU, this.UvLinesize << fieldmv, 4, uvmxField[i], uvmyField[i]);
          Vc1Dsp.PutNoRndVc1Chroma(1, cur.Data[2], this.Dest[2] + off, bufV, offV, this.UvLinesize << fieldmv, 4, uvmxField[i], uvmyField[i]);
        }
      }
    }
  }

  /// <summary>
  /// Averages the backward prediction of the whole current macroblock into the forward prediction already in place,
  /// for direct and interpolated B macroblocks (FFmpeg's <c>ff_vc1_interp_mc</c>, SMPTE 421M 8.4.6).
  /// </summary>
  internal void InterpMc() {
    var vEdgePos = this.VEdgePos >> this.FieldMode;
    var useIc = this.NextUseIc;
    var interlace = this.NextInterlaced;

    if (this.FieldMode == 0 && this.NextPic == null)
      return;

    var next = this.NextPic ?? throw new System.IO.InvalidDataException("VC-1 B field references a missing backward anchor picture.");
    var cur = this.CurPic!;
    var linesize = cur.Linesize[0];
    var uvlinesize = cur.Linesize[1];

    var mx = this.Mv[1, 0, 0];
    var my = this.Mv[1, 0, 1];
    var uvmx = (mx + ((mx & 3) == 3 ? 1 : 0)) >> 1;
    var uvmy = (my + ((my & 3) == 3 ? 1 : 0)) >> 1;
    if (this.FieldMode != 0 && this.CurFieldType != this.RefFieldType[1]) {
      my = my - 2 + 4 * this.CurFieldType;
      uvmy = uvmy - 2 + 4 * this.CurFieldType;
    }

    if (this.Fastuvmc != 0) {
      uvmx = uvmx + (uvmx < 0 ? -(uvmx & 1) : (uvmx & 1));
      uvmy = uvmy + (uvmy < 0 ? -(uvmy & 1) : (uvmy & 1));
    }

    var bufY = next.Data[0];
    var bufU = next.Data[1];
    var bufV = next.Data[2];

    var srcX = this.MbX * 16 + (mx >> 2);
    var srcY = this.MbY * 16 + (my >> 2);
    var uvsrcX = this.MbX * 8 + (uvmx >> 2);
    var uvsrcY = this.MbY * 8 + (uvmy >> 2);

    if (this.Profile != ProfileAdvanced) {
      srcX = _Clip(srcX, -16, this.MbWidth * 16);
      srcY = _Clip(srcY, -16, this.MbHeight * 16);
      uvsrcX = _Clip(uvsrcX, -8, this.MbWidth * 8);
      uvsrcY = _Clip(uvsrcY, -8, this.MbHeight * 8);
    } else {
      srcX = _Clip(srcX, -17, this.Width);
      uvsrcX = _Clip(uvsrcX, -8, this.Width >> 1);
      if (this.Fcm == FcmIlaceFrame) {
        srcY = _Clip(srcY, -18 + (srcY & 1), this.Height + (srcY & 1));
        uvsrcY = _Clip(uvsrcY, -8 + (uvsrcY & 1), (this.Height >> 1) + (uvsrcY & 1));
      } else {
        srcY = _Clip(srcY, -18, this.Height + 1);
        uvsrcY = _Clip(uvsrcY, -8, this.Height >> 1);
      }
    }

    var offY = srcY * this.Linesize + srcX;
    var offU = uvsrcY * this.UvLinesize + uvsrcX;
    var offV = uvsrcY * this.UvLinesize + uvsrcX;

    if (this.FieldMode != 0 && this.RefFieldType[1] != 0) {
      offY += linesize;
      offU += uvlinesize;
      offV += uvlinesize;
    }

    if (this.Rangeredfrm != 0 || this.HEdgePos < 22 || vEdgePos < 22 || useIc != 0
        || (uint)(srcX - 1) > (uint)(this.HEdgePos - (mx & 3) - 16 - 3)
        || (uint)(srcY - 1) > (uint)(vEdgePos - (my & 3) - 16 - 3)) {
      var buffer = this._EnsureEdgeEmuBuffer();
      var ubuf = 19 * this.Linesize;
      var vbuf = ubuf + 9 * this.UvLinesize;
      var k = 17 + this.Mspel * 2;

      offY -= this.Mspel * (1 + this.Linesize);
      if (interlace != 0) {
        Vc1Dsp.EmulatedEdgeMc(buffer, 0, bufY, offY, linesize << 1, linesize << 1,
          k, this.FieldMode != 0 ? k : (k + 1) >> 1,
          srcX - this.Mspel, (srcY - this.Mspel) >> (this.FieldMode == 0 ? 1 : 0),
          this.HEdgePos, this.VEdgePos >> 1);
        if (this.FieldMode == 0)
          Vc1Dsp.EmulatedEdgeMc(buffer, linesize, bufY, offY + linesize, linesize << 1, linesize << 1,
            k, k >> 1,
            srcX - this.Mspel, (srcY - this.Mspel + 1) >> 1,
            this.HEdgePos, this.VEdgePos >> 1);
      } else
        Vc1Dsp.EmulatedEdgeMc(buffer, 0, bufY, offY, linesize, linesize,
          k, this.FieldMode != 0 ? (k << 1) - 1 : k,
          srcX - this.Mspel,
          this.FieldMode != 0 ? 2 * (srcY - this.Mspel) + this.RefFieldType[1] : srcY - this.Mspel,
          this.HEdgePos, this.VEdgePos);

      bufY = buffer;
      offY = 0;
      if (interlace != 0) {
        Vc1Dsp.EmulatedEdgeMc(buffer, ubuf, bufU, offU, uvlinesize << 1, uvlinesize << 1,
          9, this.FieldMode != 0 ? 9 : 5,
          uvsrcX, uvsrcY >> (this.FieldMode == 0 ? 1 : 0),
          this.HEdgePos >> 1, this.VEdgePos >> 2);
        Vc1Dsp.EmulatedEdgeMc(buffer, vbuf, bufV, offV, uvlinesize << 1, uvlinesize << 1,
          9, this.FieldMode != 0 ? 9 : 5,
          uvsrcX, uvsrcY >> (this.FieldMode == 0 ? 1 : 0),
          this.HEdgePos >> 1, this.VEdgePos >> 2);
        if (this.FieldMode == 0) {
          Vc1Dsp.EmulatedEdgeMc(buffer, ubuf + uvlinesize, bufU, offU + uvlinesize, uvlinesize << 1, uvlinesize << 1,
            9, 4,
            uvsrcX, (uvsrcY + 1) >> 1,
            this.HEdgePos >> 1, this.VEdgePos >> 2);
          Vc1Dsp.EmulatedEdgeMc(buffer, vbuf + uvlinesize, bufV, offV + uvlinesize, uvlinesize << 1, uvlinesize << 1,
            9, 4,
            uvsrcX, (uvsrcY + 1) >> 1,
            this.HEdgePos >> 1, this.VEdgePos >> 2);
        }
      } else {
        Vc1Dsp.EmulatedEdgeMc(buffer, ubuf, bufU, offU, uvlinesize, uvlinesize,
          9, this.FieldMode != 0 ? 17 : 9,
          uvsrcX, this.FieldMode != 0 ? 2 * uvsrcY + this.RefFieldType[1] : uvsrcY,
          this.HEdgePos >> 1, this.VEdgePos >> 1);
        Vc1Dsp.EmulatedEdgeMc(buffer, vbuf, bufV, offV, uvlinesize, uvlinesize,
          9, this.FieldMode != 0 ? 17 : 9,
          uvsrcX, this.FieldMode != 0 ? 2 * uvsrcY + this.RefFieldType[1] : uvsrcY,
          this.HEdgePos >> 1, this.VEdgePos >> 1);
      }

      bufU = buffer;
      offU = ubuf;
      bufV = buffer;
      offV = vbuf;

      // if we deal with range reduction we need to scale source blocks
      if (this.Rangeredfrm != 0) {
        _ScaleLuma(buffer, 0, k, this.Linesize);
        _ScaleChroma(buffer, ubuf, vbuf, 9, this.UvLinesize);
      }

      if (useIc != 0) {
        var luty = this.NextLuty;
        var lutuv = this.NextLutuv;
        _LutScaleLuma(buffer, 0,
          luty[this.FieldMode != 0 ? this.RefFieldType[1] : ((0 + srcY - this.Mspel) & 1)],
          luty[this.FieldMode != 0 ? this.RefFieldType[1] : ((1 + srcY - this.Mspel) & 1)],
          k, this.Linesize);
        _LutScaleChroma(buffer, ubuf, vbuf,
          lutuv[this.FieldMode != 0 ? this.RefFieldType[1] : ((0 + uvsrcY) & 1)],
          lutuv[this.FieldMode != 0 ? this.RefFieldType[1] : ((1 + uvsrcY) & 1)],
          9, this.UvLinesize);
      }

      offY += this.Mspel * (1 + this.Linesize);
    }

    int dxy;
    if (this.Mspel != 0) {
      dxy = ((my & 3) << 2) | (mx & 3);
      Vc1Dsp.AvgVc1Mspel(0, dxy, cur.Data[0], this.Dest[0], bufY, offY, this.Linesize, this.Rnd);
    } else { // hpel mc
      dxy = (my & 2) | ((mx & 2) >> 1);

      if (this.Rnd == 0)
        Vc1Dsp.AvgPixels(0, dxy, cur.Data[0], this.Dest[0], bufY, offY, this.Linesize, 16);
      else
        Vc1Dsp.AvgNoRndPixels(0, dxy, cur.Data[0], this.Dest[0], bufY, offY, this.Linesize, 16);
    }

    // Chroma MC always uses qpel bilinear
    uvmx = (uvmx & 3) << 1;
    uvmy = (uvmy & 3) << 1;
    if (this.Rnd == 0) {
      Vc1Dsp.AvgH264Chroma(0, cur.Data[1], this.Dest[1], bufU, offU, this.UvLinesize, 8, uvmx, uvmy);
      Vc1Dsp.AvgH264Chroma(0, cur.Data[2], this.Dest[2], bufV, offV, this.UvLinesize, 8, uvmx, uvmy);
    } else {
      Vc1Dsp.AvgNoRndVc1Chroma(0, cur.Data[1], this.Dest[1], bufU, offU, this.UvLinesize, 8, uvmx, uvmy);
      Vc1Dsp.AvgNoRndVc1Chroma(0, cur.Data[2], this.Dest[2], bufV, offV, this.UvLinesize, 8, uvmx, uvmy);
    }
  }
}
