using System;

namespace FileFormat.Codecs.RealVideo34;

internal sealed partial class Rv34Decoder {

  private readonly short[] _block16 = new short[16];

  private ReadOnlySpan<byte> _LumaDcQuant(bool inter)
    => this._rv30 ? Rv30Tables.LumaDcQuant : Rv40Tables.LumaDcQuant.Slice(inter ? 32 : 0, 32);

  /// <summary><c>rv34_pred_4x4_block</c>: picks the mode variant the available neighbours allow, then predicts.</summary>
  private static void _Predict4x4(byte[] plane, int at, int stride, Rv34Pred4x4 mode, bool up, bool left, bool down, bool right) {
    if (!up && !left)
      mode = Rv34Pred4x4.Dc128;
    else if (!up) {
      if (mode == Rv34Pred4x4.Vertical) mode = Rv34Pred4x4.Horizontal;
      if (mode == Rv34Pred4x4.Dc) mode = Rv34Pred4x4.LeftDc;
    } else if (!left) {
      if (mode == Rv34Pred4x4.Horizontal) mode = Rv34Pred4x4.Vertical;
      if (mode == Rv34Pred4x4.Dc) mode = Rv34Pred4x4.TopDc;
      if (mode == Rv34Pred4x4.DiagonalDownLeft) mode = Rv34Pred4x4.DiagonalDownLeftNoDown;
    }

    if (!down) {
      if (mode == Rv34Pred4x4.DiagonalDownLeft) mode = Rv34Pred4x4.DiagonalDownLeftNoDown;
      if (mode == Rv34Pred4x4.HorizontalUp) mode = Rv34Pred4x4.HorizontalUpNoDown;
      if (mode == Rv34Pred4x4.VerticalLeft) mode = Rv34Pred4x4.VerticalLeftNoDown;
    }

    Span<byte> topRight = stackalloc byte[4];
    if (!right && up)
      topRight.Fill(plane[at - stride + 3]);
    else
      plane.AsSpan(at - stride + 4, 4).CopyTo(topRight);

    Rv34IntraPrediction.Predict4x4(mode, plane, at, stride, topRight);
  }

  private static Rv34PredBlock _AdjustPred16(Rv34PredBlock mode, bool up, bool left) {
    if (!up && !left)
      return Rv34PredBlock.Dc128;
    if (!up) {
      if (mode == Rv34PredBlock.Plane) mode = Rv34PredBlock.Horizontal;
      if (mode == Rv34PredBlock.Vertical) mode = Rv34PredBlock.Horizontal;
      if (mode == Rv34PredBlock.Dc) mode = Rv34PredBlock.LeftDc;
    } else if (!left) {
      if (mode == Rv34PredBlock.Plane) mode = Rv34PredBlock.Vertical;
      if (mode == Rv34PredBlock.Horizontal) mode = Rv34PredBlock.Vertical;
      if (mode == Rv34PredBlock.Dc) mode = Rv34PredBlock.TopDc;
    }

    return mode;
  }

  /// <summary><c>rv34_process_block</c>: decodes one 4x4 block and adds it to the prediction.</summary>
  private void _ProcessBlock(ref Rv34BitReader reader, byte[] plane, int at, int stride, int fc, int sc, int qDc, int qAc) {
    var block = this._block.AsSpan();
    if (DecodeBlock(block, ref reader, this._vlcs, fc, sc, qDc, qAc, qAc))
      Rv34Dsp.IdctAdd(plane, at, stride, block);
    else {
      Rv34Dsp.IdctDcAdd(plane, at, stride, block[0]);
      block[0] = 0;
    }
  }

  /// <summary>
  /// The luma of a macroblock whose 4x4 DC coefficients are coded together as a 4x4 block of their own:
  /// intra 16x16 macroblocks, and RealVideo 4's predicted 16x16 macroblocks with separate DC.
  /// </summary>
  private void _SeparateDcLuma(ref Rv34BitReader reader, int dst, int qDc, int qAc, int cbp) {
    var cur = this._current!;
    var block16 = this._block16.AsSpan();
    block16.Clear();
    if (DecodeBlock(block16, ref reader, this._vlcs, 3, 0, qDc, qDc, qAc))
      Rv34Dsp.InverseTransformNoRound(block16);
    else
      Rv34Dsp.InverseTransformDcNoRound(block16);

    var block = this._block.AsSpan();
    for (var j = 0; j < 4; ++j) {
      for (var i = 0; i < 4; ++i, cbp >>= 1) {
        int dc = block16[i + j * 4];
        var hasAc = (cbp & 1) != 0 && DecodeBlock(block, ref reader, this._vlcs, this._lumaVlc, 0, qAc, qAc, qAc);
        if (hasAc) {
          block[0] = (short)dc;
          Rv34Dsp.IdctAdd(cur.Luma, dst + 4 * i, cur.LumaStride, block);
        } else
          Rv34Dsp.IdctDcAdd(cur.Luma, dst + 4 * i, cur.LumaStride, dc);
      }

      dst += 4 * cur.LumaStride;
    }
  }

  private int _LumaAt => this._current!.LumaOrigin + this._mbY * 16 * this._current.LumaStride + this._mbX * 16;
  private int _ChromaAt => this._current!.ChromaOrigin + this._mbY * 8 * this._current.ChromaStride + this._mbX * 8;

  /// <summary><c>rv34_output_i16x16</c>.</summary>
  private void _OutputIntra16x16(ref Rv34BitReader reader, int intraTypes, int cbp) {
    var cur = this._current!;
    var qDc = Rv34Tables.QscaleTab[this._LumaDcQuant(false)[this._qscale]];
    var qAc = Rv34Tables.QscaleTab[this._qscale];
    var up = this._availCache[2] != 0;
    var left = this._availCache[5] != 0;

    var itype = Rv34IntraPrediction.FromItype16[this._intraTypesHistory[intraTypes]];
    var lumaMode = _AdjustPred16(itype, up, left);

    // FFmpeg predicts before decoding the DC block; nothing the prediction reads is written by it.
    var dst = this._LumaAt;
    Rv34IntraPrediction.Predict16x16(lumaMode, cur.Luma, dst, cur.LumaStride);
    this._SeparateDcLuma(ref reader, dst, qDc, qAc, cbp);
    cbp >>= 16;

    if (itype == Rv34PredBlock.Plane)
      itype = Rv34PredBlock.Dc;
    var chromaMode = _AdjustPred16(itype, up, left);
    this._ChromaBlocks(ref reader, cbp, chromaMode);
  }

  private void _ChromaBlocks(ref Rv34BitReader reader, int cbp, Rv34PredBlock? predictWith) {
    var cur = this._current!;
    var qDc = Rv34Tables.QscaleTab[Rv34Tables.ChromaQuant[32 + this._qscale]];
    var qAc = Rv34Tables.QscaleTab[Rv34Tables.ChromaQuant[this._qscale]];
    for (var plane = 0; plane < 2; ++plane) {
      var target = plane == 0 ? cur.Cb : cur.Cr;
      var dst = this._ChromaAt;
      if (predictWith is { } mode)
        Rv34IntraPrediction.Predict8x8(mode, target, dst, cur.ChromaStride);
      for (var i = 0; i < 4; ++i, cbp >>= 1) {
        if ((cbp & 1) == 0)
          continue;
        var at = dst + (i & 1) * 4 + (i & 2) * 2 * cur.ChromaStride;
        this._ProcessBlock(ref reader, target, at, cur.ChromaStride, this._chromaVlc, 1, qDc, qAc);
      }
    }
  }

  /// <summary><c>rv34_output_intra</c>: sixteen 4x4 luma blocks and eight 4x4 chroma blocks, each predicted on its own.</summary>
  private void _OutputIntra(ref Rv34BitReader reader, int intraTypes, int cbp) {
    var cur = this._current!;
    Span<bool> avail = stackalloc bool[6 * 8];
    if (this._availCache[1] != 0) avail[0] = true;
    if (this._availCache[2] != 0) avail[1] = avail[2] = true;
    if (this._availCache[3] != 0) avail[3] = avail[4] = true;
    if (this._availCache[4] != 0) avail[5] = true;
    if (this._availCache[5] != 0) avail[8] = avail[16] = true;
    if (this._availCache[9] != 0) avail[24] = avail[32] = true;

    var qAc = Rv34Tables.QscaleTab[this._qscale];
    var row = this._LumaAt;
    var types = intraTypes;
    for (var j = 0; j < 4; ++j, row += 4 * cur.LumaStride, types += this._intraTypesStride) {
      var idx = 9 + j * 8;
      for (var i = 0; i < 4; ++i, cbp >>= 1, ++idx) {
        var dst = row + 4 * i;
        var mode = Rv34IntraPrediction.FromItype[this._intraTypesHistory[types + i]];
        _Predict4x4(cur.Luma, dst, cur.LumaStride, mode, avail[idx - 8], avail[idx - 1], avail[idx + 7], avail[idx - 7]);
        avail[idx] = true;
        if ((cbp & 1) != 0)
          this._ProcessBlock(ref reader, cur.Luma, dst, cur.LumaStride, this._lumaVlc, 0, qAc, qAc);
      }
    }

    var qDc = Rv34Tables.QscaleTab[Rv34Tables.ChromaQuant[32 + this._qscale]];
    qAc = Rv34Tables.QscaleTab[Rv34Tables.ChromaQuant[this._qscale]];
    for (var k = 0; k < 2; ++k) {
      var target = k == 0 ? cur.Cb : cur.Cr;
      var dst = this._ChromaAt;
      this._availCache[6] = this._availCache[7] = this._availCache[10] = this._availCache[11] = 0;
      for (var j = 0; j < 2; ++j, dst += 4 * cur.ChromaStride) {
        var cache = 6 + j * 4;
        for (var i = 0; i < 2; ++i, cbp >>= 1, ++cache) {
          var mode = Rv34IntraPrediction.FromItype[this._intraTypesHistory[intraTypes + i * 2 + j * 2 * this._intraTypesStride]];
          _Predict4x4(target, dst + 4 * i, cur.ChromaStride, mode,
            this._availCache[cache - 4] != 0, this._availCache[cache - 1] != 0, i == 0 && j == 0, this._availCache[cache - 3] != 0);
          this._availCache[cache] = 1;
          if ((cbp & 1) != 0)
            this._ProcessBlock(ref reader, target, dst + 4 * i, cur.ChromaStride, this._chromaVlc, 1, qDc, qAc);
        }
      }
    }
  }

  // ---------------------------------------------------------------- macroblocks

  private static bool _MotionDiffersByMoreThan3(short[] x, short[] y, int at, int step)
    => Math.Abs(x[at] - x[at - step]) > 3 || Math.Abs(y[at] - y[at - step]) > 3;

  /// <summary><c>rv34_set_deblock_coef</c>: which 4x4 edges sit between 8x8 blocks of noticeably different motion.</summary>
  private int _SetDeblockCoef() {
    var cur = this._current!;
    var stride = cur.B8Stride;
    var x = cur.MotionX[0];
    var y = cur.MotionY[0];
    int hmvmask = 0, vmvmask = 0;
    var at = this._MvPosition;
    for (var j = 0; j < 16; j += 8, at += stride)
      for (var i = 0; i < 2; ++i) {
        if (_MotionDiffersByMoreThan3(x, y, at + i, 1))
          vmvmask |= 0x11 << (j + i * 2);
        if ((j != 0 || this._mbY != 0) && _MotionDiffersByMoreThan3(x, y, at + i, stride))
          hmvmask |= 0x03 << (j + i * 2);
      }

    if (this._firstSliceLine)
      hmvmask &= ~0x000F;
    if (this._mbX == 0)
      vmvmask &= ~0x1111;
    if (this._rv30) {
      vmvmask |= (vmvmask & 0x4444) >> 1;
      hmvmask |= (hmvmask & 0x0F00) >> 4;
      var mbPos = this._MbPosition;
      if (this._mbX != 0)
        this._deblockCoefs[mbPos - 1] |= (ushort)((vmvmask & 0x1111) << 3);
      if (!this._firstSliceLine)
        this._deblockCoefs[mbPos - this._mbWidth] |= (ushort)((hmvmask & 0xF) << 12);
    }

    return hmvmask | vmvmask;
  }

  /// <summary><c>rv34_decode_inter_macroblock</c>.</summary>
  private bool _DecodeInterMacroblock(ref Rv34BitReader reader, int intraTypes) {
    var cur = this._current!;
    var mbPos = this._MbPosition;
    this._FillAvailability();
    this._qscale = this._slice.Quant;

    var cbp = this._DecodeInterMbHeader(ref reader, intraTypes);
    this._cbpLuma[mbPos] = (ushort)cbp;
    this._cbpChroma[mbPos] = (byte)(cbp >> 16);
    this._deblockCoefs[mbPos] = (ushort)(this._SetDeblockCoef() | this._cbpLuma[mbPos]);
    cur.Qscale[mbPos] = (byte)this._qscale;
    if (cbp == -1)
      return false;

    if (Rv34MbFlags.IsIntra(cur.MbType[mbPos])) {
      if (this._is16)
        this._OutputIntra16x16(ref reader, intraTypes, cbp);
      else
        this._OutputIntra(ref reader, intraTypes, cbp);
      return true;
    }

    var dst = this._LumaAt;
    if (this._is16) {
      var qDc = Rv34Tables.QscaleTab[this._LumaDcQuant(true)[this._qscale]];
      var qAc = Rv34Tables.QscaleTab[this._qscale];
      this._SeparateDcLuma(ref reader, dst, qDc, qAc, cbp);
      this._vlcs = Rv34VlcSet.Choose(this._slice.Quant, this._slice.VlcSet, true);
    } else {
      var qAc = Rv34Tables.QscaleTab[this._qscale];
      var bits = cbp;
      for (var j = 0; j < 4; ++j, dst += 4 * cur.LumaStride)
        for (var i = 0; i < 4; ++i, bits >>= 1)
          if ((bits & 1) != 0)
            this._ProcessBlock(ref reader, cur.Luma, dst + 4 * i, cur.LumaStride, this._lumaVlc, 0, qAc, qAc);
    }

    this._ChromaBlocks(ref reader, cbp >> 16, null);
    return true;
  }

  /// <summary><c>rv34_decode_intra_macroblock</c>.</summary>
  private bool _DecodeIntraMacroblock(ref Rv34BitReader reader, int intraTypes) {
    var cur = this._current!;
    var mbPos = this._MbPosition;
    this._FillAvailability();
    this._qscale = this._slice.Quant;

    var cbp = this._DecodeIntraMbHeader(ref reader, intraTypes);
    this._cbpLuma[mbPos] = (ushort)cbp;
    this._cbpChroma[mbPos] = (byte)(cbp >> 16);
    this._deblockCoefs[mbPos] = 0xFFFF;
    cur.Qscale[mbPos] = (byte)this._qscale;
    if (cbp == -1)
      return false;

    if (this._is16)
      this._OutputIntra16x16(ref reader, intraTypes, cbp);
    else
      this._OutputIntra(ref reader, intraTypes, cbp);
    return true;
  }
}
