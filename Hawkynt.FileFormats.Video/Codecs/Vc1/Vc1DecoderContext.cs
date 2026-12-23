using System;

namespace FileFormat.Codecs.Vc1;

/// <summary>
/// The complete decoding state of a VC-1 stream (SMPTE 421M, all three profiles) — sequence, entry-point and
/// picture header fields, the per-macroblock tables of the picture being decoded, and the reference pictures.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's VC-1 decoder (libavcodec <c>vc1.h</c> / <c>VC1Context</c> and the parts of
/// <c>MpegEncContext</c> it uses; LGPL-2.1-or-later, see THIRD-PARTY-NOTICE.FFmpeg-VC1.txt). The decoder is split
/// over several files the way FFmpeg splits it: header parsing and bitplanes, block layer, motion vector
/// prediction, motion compensation, overlap and loop filtering, frame management. They share this one state, which
/// is why it is a partial class.
/// <para/>
/// Positions into the picture planes are integer offsets into <see cref="Vc1Picture.Data"/>; positions into the
/// coefficient store are offsets into <see cref="Block"/>; per-block and per-macroblock tables are
/// <see cref="Vc1OffsetArray{T}"/>s laid out with FFmpeg's border so that neighbour reads above and left of the
/// picture land on it.
/// </remarks>
internal sealed partial class Vc1DecoderContext {

  #region constants

  internal const int ProfileSimple = 0;
  internal const int ProfileMain = 1;
  internal const int ProfileComplex = 2;
  internal const int ProfileAdvanced = 3;

  // Picture types, numbered as FFmpeg's AVPictureType.
  internal const int PictureTypeI = 1;
  internal const int PictureTypeP = 2;
  internal const int PictureTypeB = 3;
  internal const int PictureTypeBi = 7;

  // Picture structure.
  internal const int PictTopField = 1;
  internal const int PictBottomField = 2;
  internal const int PictFrame = 3;

  // QuantMode
  internal const int QuantFrameImplicit = 0;
  internal const int QuantFrameExplicit = 1;
  internal const int QuantNonUniform = 2;
  internal const int QuantUniform = 3;

  // DQProfile
  internal const int DqProfileFourEdges = 0;
  internal const int DqProfileDoubleEdges = 1;
  internal const int DqProfileSingleEdge = 2;
  internal const int DqProfileAllMbs = 3;

  // MVModes
  internal const int MvPmode1MvHpelBilin = 0;
  internal const int MvPmode1Mv = 1;
  internal const int MvPmode1MvHpel = 2;
  internal const int MvPmodeMixedMv = 3;
  internal const int MvPmodeIntensityComp = 4;

  // MBModesIntfr
  internal const int MvPmodeIntfr1Mv = 0;
  internal const int MvPmodeIntfr2MvField = 1;
  internal const int MvPmodeIntfr2Mv = 2;
  internal const int MvPmodeIntfr4MvField = 3;
  internal const int MvPmodeIntfr4Mv = 4;
  internal const int MvPmodeIntfrIntra = 5;

  // BMVTypes
  internal const int BmvTypeBackward = 0;
  internal const int BmvTypeForward = 1;
  internal const int BmvTypeInterpolated = 2;
  internal const int BmvTypeDirect = 3;

  // TransformTypes
  internal const int Tt8X8 = 0;
  internal const int Tt8X4Bottom = 1;
  internal const int Tt8X4Top = 2;
  internal const int Tt8X4 = 3;
  internal const int Tt4X8Right = 4;
  internal const int Tt4X8Left = 5;
  internal const int Tt4X8 = 6;
  internal const int Tt4X4 = 7;

  // CodingSet
  internal const int CsHighMotIntra = 0;
  internal const int CsHighMotInter = 1;
  internal const int CsLowMotIntra = 2;
  internal const int CsLowMotInter = 3;
  internal const int CsMidRateIntra = 4;
  internal const int CsMidRateInter = 5;
  internal const int CsHighRateIntra = 6;
  internal const int CsHighRateInter = 7;

  // COTypes
  internal const int CondoverNone = 0;
  internal const int CondoverAll = 1;
  internal const int CondoverSelect = 2;

  // FrameCodingMode
  internal const int FcmProgressive = 0;
  internal const int FcmIlaceFrame = 1;
  internal const int FcmIlaceField = 2;

  // Imode
  internal const int ImodeRaw = 0;
  internal const int ImodeNorm2 = 1;
  internal const int ImodeDiff2 = 2;
  internal const int ImodeNorm6 = 3;
  internal const int ImodeDiff6 = 4;
  internal const int ImodeRowskip = 5;
  internal const int ImodeColskip = 6;

  // FFmpeg macroblock type flags (mpegutils.h).
  internal const uint MbTypeIntra = 1u << 0;
  internal const uint MbType16X16 = 1u << 3;
  internal const uint MbTypeSkip = 1u << 17;

  // VC-1 start codes (vc1_common.h).
  internal const uint Vc1CodeEndOfSeq = 0x0000010A;
  internal const uint Vc1CodeSlice = 0x0000010B;
  internal const uint Vc1CodeField = 0x0000010C;
  internal const uint Vc1CodeFrame = 0x0000010D;
  internal const uint Vc1CodeEntryPoint = 0x0000010E;
  internal const uint Vc1CodeSeqHdr = 0x0000010F;

  /// <summary>The fixed-point denominator of BFRACTION (vc1_common.h B_FRACTION_DEN).</summary>
  internal const int BFractionDen = 256;

  #endregion

  #region MpegEncContext subset

  /// <summary>The current bitstream unit.</summary>
  internal Vc1GetBits Gb = Vc1GetBits.Empty;

  /// <summary>Coded picture size from the sequence header, entry point or container.</summary>
  internal int Width, Height;

  internal int MbWidth, MbHeight, MbStride, B8Stride;

  /// <summary>Position of the macroblock being decoded.</summary>
  internal int MbX, MbY;

  /// <summary>First and one-past-last macroblock row of the slice being decoded.</summary>
  internal int StartMbY, EndMbY;

  /// <summary>Whether the current macroblock row is the first of its slice.</summary>
  internal bool FirstSliceLine;

  /// <summary>Picture type (<see cref="PictureTypeI"/> …) of the picture being decoded.</summary>
  internal int PictType;

  /// <summary><see cref="PictFrame"/>, or the field a field picture is.</summary>
  internal int PictureStructure = PictFrame;

  /// <summary>Whether no B pictures occur, so pictures are output as soon as they are decoded.</summary>
  internal bool LowDelay;

  /// <summary>Motion vectors of the current macroblock: [direction, block, component].</summary>
  internal readonly int[,,] Mv = new int[2, 4, 2];

  /// <summary>Whether the current macroblock (or block) is intra coded.</summary>
  internal int MbIntra;

  /// <summary>Whether AC prediction is on for the current macroblock.</summary>
  internal int AcPred;

  /// <summary>Quarter-sample motion (rather than half-sample).</summary>
  internal int QuarterSample;

  /// <summary>Bicubic (1) rather than bilinear (0) luma interpolation.</summary>
  internal int Mspel;

  /// <summary>The luma DC quantiser step of the current macroblock (chroma uses the same in VC-1).</summary>
  internal int YDcScale;

  /// <summary>The edge beyond which reference samples are replicated rather than read.</summary>
  internal int HEdgePos, VEdgePos;

  /// <summary>The luma and chroma line stride of the picture being decoded (doubled while decoding a field).</summary>
  internal int Linesize, UvLinesize;

  /// <summary>Offsets of the current macroblock's top-left sample in the three planes of <see cref="CurPic"/>.</summary>
  internal readonly int[] Dest = new int[3];

  /// <summary>Index of each of the six blocks of the current macroblock in the per-block tables.</summary>
  internal readonly int[] BlockIndex = new int[6];

  /// <summary>Per-block line stride of those tables: <see cref="B8Stride"/> for luma, <see cref="MbStride"/> for chroma.</summary>
  internal readonly int[] BlockWrap = new int[6];

  /// <summary>DC predictors per block, initialised to 1024 (mpegvideo <c>dc_val</c>).</summary>
  internal Vc1OffsetArray<short> DcVal = null!;

  /// <summary>Sixteen AC predictors per block: index <c>blockIndex * 16 + k</c> (mpegvideo <c>ac_val</c>).</summary>
  internal Vc1OffsetArray<short> AcVal = null!;

  /// <summary>Per-macroblock skip flags of the picture (mpegvideo <c>mbskip_table</c>), a bitplane.</summary>
  internal byte[] MbSkipTable = [];

  /// <summary>The picture being decoded, and the anchors it predicts from.</summary>
  internal Vc1Picture? CurPic, LastPic, NextPic;

  #endregion

  #region VC1Context: Simple/Main sequence header

  internal int ResSprite, ResY411, ResX8, Multires, ResFasttx, ResTranstab, Rangered, ResRtmFlag;

  #endregion

  #region VC1Context: Advanced profile sequence header

  internal int Level, Chromaformat, Postprocflag, Broadcast, Interlace, Tfcntrflag, Panscanflag, RefdistFlag,
    ExtendedDmv, ColorPrim, TransferChar, MatrixCoef, HrdParamFlag, Psf;

  #endregion

  #region VC1Context: sequence header data for all profiles

  internal int Profile, FrmrtqPostproc, BitrtqPostproc, LoopFilter, MaxCodedWidth, MaxCodedHeight, Fastuvmc,
    ExtendedMv, Dquant, Vstransform, Overlap, MaxBFrames, QuantizerMode, Finterpflag;

  #endregion

  #region VC1Context: frame decoding info for all profiles

  internal int MvMode, MvMode2, KX, KY, RangeX, RangeY, Pq, Altpq;

  /// <summary>The four 8x8 zigzag scans (frame), already transposed for the transform.</summary>
  internal readonly byte[][] Zz8X8 = [new byte[64], new byte[64], new byte[64], new byte[64]];

  internal int LeftBlkSh, TopBlkSh;

  internal byte[] Zz8X4 = [], Zz4X8 = [];

  internal int Dquantfrm, Dqprofile, Dqsbedge, Dqbilevel;
  internal int DcTableIndex, CAcTableIndex, YAcTableIndex, Esc3LevelLength, Esc3RunLength, Ttfrm, Ttmbf;

  /// <summary>Transform type per block of the last three macroblock rows; index 0 is the current row.</summary>
  internal Vc1OffsetArray<int> Ttblk = null!;

  internal int Codingset, Codingset2, Pqindex, AAvail, CAvail;

  /// <summary>Per-block "is intra" flags (indexed like <see cref="BlockIndex"/>).</summary>
  internal Vc1OffsetArray<byte> MbType = null!;

  internal int Lumscale, Lumshift, Bfraction, Halfpq, Respic, Mvrange, Pquantizer;

  /// <summary>The CBPCY table of the current P/B picture.</summary>
  internal Vc1Vlc? CbpcyVlc;

  internal int TtIndex, MvTableIndex;

  internal byte[] MvTypeMbPlane = [], DirectMbPlane = [], ForwardMbPlane = [];
  internal int MvTypeIsRaw, DmbIsRaw, FmbIsRaw, SkipIsRaw;

  /// <summary>Intensity compensation lookup tables: [field][sample].</summary>
  internal byte[][] LastLuty = [new byte[256], new byte[256]], LastLutuv = [new byte[256], new byte[256]];
  internal readonly byte[][] AuxLuty = [new byte[256], new byte[256]], AuxLutuv = [new byte[256], new byte[256]];
  internal readonly byte[][] NextLuty = [new byte[256], new byte[256]], NextLutuv = [new byte[256], new byte[256]];
  internal byte[][] CurrLuty = null!, CurrLutuv = null!;

  internal int LastUseIc, NextUseIc, AuxUseIc;

  /// <summary>Which of <see cref="LastUseIc"/>, <see cref="NextUseIc"/> or <see cref="AuxUseIc"/> is current (FFmpeg's <c>curr_use_ic</c> pointer).</summary>
  internal IcSlot CurrUseIcSlot;

  internal int LastInterlaced, NextInterlaced, Rnd, Cbptab;

  #endregion

  #region VC1Context: Simple/Main frame info

  internal int Rangeredfrm, Interpfrm;

  #endregion

  #region VC1Context: Advanced profile frame info

  internal int Fcm, Numpanscanwin, Tfcntr, Rptfrm, Tff, Rff, Uvsamp, Postproc, HrdNumLeakyBuckets, BitRateExponent,
    BufferSizeExponent;

  internal byte[] AcpredPlane = [], OverFlagsPlane = [];
  internal int AcpredIsRaw, OverflgIsRaw, Condover, RangeMapyFlag, RangeMapuvFlag, RangeMapy, RangeMapuv;

  #endregion

  #region VC1Context: interlaced picture info

  internal int Dmvrange, Fourmvswitch, Intcomp, Lumscale2, Lumshift2;

  internal Vc1Vlc? MbmodeVlc, ImvVlc, TwomvbpVlc, FourmvbpVlc;

  internal int Twomvbp, Fourmvbp;

  internal byte[] FieldtxPlane = [];
  internal int FieldtxIsRaw;

  /// <summary>The interlaced 8x8 scan, transposed for the transform.</summary>
  internal readonly byte[] Zzi8X8 = new byte[64];

  /// <summary>Per block: 0 frame motion vector, 1 field motion vector (interlaced frame pictures).</summary>
  internal Vc1OffsetArray<byte> BlkMvType = null!;

  /// <summary>Per block and direction: 1 when the motion vector points to the opposite field.</summary>
  internal Vc1OffsetArray<byte>[] MvF = null!, MvFNext = null!;

  internal int FieldMode, Fptype, SecondField, Refdist, Numref, Reffield, Intcompfield, CurFieldType;

  internal readonly int[] RefFieldType = new int[2];

  /// <summary>Offsets into the per-block and per-macroblock tables of the second field.</summary>
  internal int BlocksOff, MbOff;

  internal int Bmvtype, Frfd, Brfd, FirstPicHeaderFlag, PicHeaderFlag, Mbmodetab, Icbptab, Imvtab, Twomvbptab,
    Fourmvbptab;

  #endregion

  #region VC1Context: remaining state

  internal int PFrameSkipped, BiType, X8Type;

  /// <summary>Coefficients of the last <see cref="NAllocatedBlks"/> macroblocks, six blocks of 64 each.</summary>
  internal short[] Block = [];

  internal int NAllocatedBlks, CurBlkIdx, LeftBlkIdx, TopleftBlkIdx, TopBlkIdx;

  /// <summary>Coded block pattern per macroblock of the last three rows; index 0 is the current row.</summary>
  internal Vc1OffsetArray<uint> Cbp = null!;

  /// <summary>Intra flags per macroblock of the last three rows.</summary>
  internal Vc1OffsetArray<byte> IsIntra = null!;

  /// <summary>The luma motion vector per macroblock of the last three rows: index <c>2 * mb + component</c>.</summary>
  internal Vc1OffsetArray<short> LumaMv = null!;

  internal int BfractionLutIndex, BrokenLink, ClosedEntry, EndMbX, ResyncMarker;

  /// <summary>The scratch coefficient block of the block decoders.</summary>
  internal readonly short[] Blk = new short[64];

  #endregion

  /// <summary>Which intensity compensation flag <see cref="CurrUseIcSlot"/> designates.</summary>
  internal enum IcSlot {
    Last,
    Next,
    Aux,
  }

  /// <summary>FFmpeg's <c>*v->curr_use_ic</c>.</summary>
  internal ref int CurrUseIc {
    get {
      switch (this.CurrUseIcSlot) {
        case IcSlot.Next:
          return ref this.NextUseIc;
        case IcSlot.Aux:
          return ref this.AuxUseIc;
        default:
          return ref this.LastUseIc;
      }
    }
  }

  /// <summary>Offset in <see cref="Block"/> of block <paramref name="n"/> of coefficient slot <paramref name="blockIndex"/>.</summary>
  internal static int BlockOffset(int blockIndex, int n) => ((blockIndex * 6) + n) * 64;

  /// <summary>
  /// Allocates the per-picture tables for a coded size of <paramref name="macroblockWidth"/> by
  /// <paramref name="macroblockHeight"/> macroblocks (FFmpeg's <c>ff_mpv_common_init</c> plus
  /// <c>vc1_decode_init_alloc_tables</c>).
  /// </summary>
  internal void AllocateTables(int macroblockWidth, int macroblockHeight) {
    this.MbWidth = macroblockWidth;
    this.MbHeight = macroblockHeight;
    this.MbStride = macroblockWidth + 1;
    this.B8Stride = (macroblockWidth * 2) + 1;
    this.BlockWrap[0] = this.BlockWrap[1] = this.BlockWrap[2] = this.BlockWrap[3] = this.B8Stride;
    this.BlockWrap[4] = this.BlockWrap[5] = this.MbStride;
    this.HEdgePos = macroblockWidth * 16;
    this.VEdgePos = macroblockHeight * 16;

    var mbHeight = (macroblockHeight + 1) & ~1;
    // Sized for an even number of macroblock rows: field pictures round the height up to whole field macroblocks.
    var ySize = this.B8Stride * ((2 * mbHeight) + 1);
    var cSize = this.MbStride * (mbHeight + 1);
    var ycSize = ySize + (2 * cSize);

    this.DcVal = new(ycSize, this.B8Stride + 1);
    this.DcVal.Fill(1024);
    this.CodedBlock = new(ySize, this.B8Stride + 1);
    this.AcVal = new(ycSize * 16, (this.B8Stride + 1) * 16);

    var mbArraySize = mbHeight * this.MbStride;
    this.MbSkipTable = new byte[mbArraySize + 2];

    var planeSize = this.MbStride * mbHeight;
    this.MvTypeMbPlane = new byte[planeSize];
    this.DirectMbPlane = new byte[planeSize];
    this.ForwardMbPlane = new byte[planeSize];
    this.FieldtxPlane = new byte[planeSize];
    this.AcpredPlane = new byte[planeSize];
    this.OverFlagsPlane = new byte[planeSize];

    this.NAllocatedBlks = macroblockWidth + 2;
    this.Block = new short[this.NAllocatedBlks * 6 * 64];
    this.Cbp = new(3 * this.MbStride, 2 * this.MbStride);
    this.Ttblk = new(3 * this.MbStride, 2 * this.MbStride);
    this.IsIntra = new(3 * this.MbStride, 2 * this.MbStride);
    this.LumaMv = new(3 * this.MbStride * 2, 2 * this.MbStride * 2);

    var blockTypes = (this.B8Stride * ((mbHeight * 2) + 1)) + (this.MbStride * (mbHeight + 1) * 2);
    this.MbType = new(blockTypes, this.B8Stride + 1);
    this.BlkMvType = new(this.B8Stride * ((mbHeight * 2) + 1), this.B8Stride + 1);
    this.MvF = [new(blockTypes, this.B8Stride + 1), new(blockTypes, this.B8Stride + 1)];
    this.MvFNext = [new(blockTypes, this.B8Stride + 1), new(blockTypes, this.B8Stride + 1)];
  }

  /// <summary>Allocates a picture of the current coded size.</summary>
  internal Vc1Picture AllocatePicture() => new(this.MbWidth, this.MbHeight, this.MbStride, this.B8Stride);

  /// <summary>
  /// Positions <see cref="BlockIndex"/> and <see cref="Dest"/> one macroblock before the start of row
  /// <see cref="MbY"/> (FFmpeg's <c>ff_init_block_index</c> plus the field adjustment of VC-1's <c>init_block_index</c>).
  /// </summary>
  internal void InitBlockIndex() {
    var picture = this.CurPic!;
    var linesize = picture.Linesize[0];
    var uvlinesize = picture.Linesize[1];
    if (this.FieldMode != 0) {
      // FFmpeg doubles cur_pic.linesize while a field picture is decoded.
      linesize <<= 1;
      uvlinesize <<= 1;
    }

    this.BlockIndex[0] = (this.B8Stride * (this.MbY * 2)) - 2 + (this.MbX * 2);
    this.BlockIndex[1] = (this.B8Stride * (this.MbY * 2)) - 1 + (this.MbX * 2);
    this.BlockIndex[2] = (this.B8Stride * ((this.MbY * 2) + 1)) - 2 + (this.MbX * 2);
    this.BlockIndex[3] = (this.B8Stride * ((this.MbY * 2) + 1)) - 1 + (this.MbX * 2);
    this.BlockIndex[4] = (this.MbStride * (this.MbY + 1)) + (this.B8Stride * this.MbHeight * 2) + this.MbX - 1;
    this.BlockIndex[5] = (this.MbStride * (this.MbY + this.MbHeight + 2)) + (this.B8Stride * this.MbHeight * 2) + this.MbX - 1;

    this.Dest[0] = (this.MbX - 1) << 4;
    this.Dest[1] = (this.MbX - 1) << 3;
    this.Dest[2] = (this.MbX - 1) << 3;

    if (this.PictureStructure == PictFrame) {
      this.Dest[0] += (this.MbY * linesize) << 4;
      this.Dest[1] += (this.MbY * uvlinesize) << 3;
      this.Dest[2] += (this.MbY * uvlinesize) << 3;
    } else {
      this.Dest[0] += ((this.MbY >> 1) * linesize) << 4;
      this.Dest[1] += ((this.MbY >> 1) * uvlinesize) << 3;
      this.Dest[2] += ((this.MbY >> 1) * uvlinesize) << 3;
    }

    if (this.FieldMode != 0 && (this.SecondField ^ this.Tff) == 0) {
      this.Dest[0] += picture.Linesize[0];
      this.Dest[1] += picture.Linesize[1];
      this.Dest[2] += picture.Linesize[2];
    }
  }

  /// <summary>Steps <see cref="BlockIndex"/> and <see cref="Dest"/> on by one macroblock (<c>ff_update_block_index</c>).</summary>
  internal void UpdateBlockIndex() {
    this.BlockIndex[0] += 2;
    this.BlockIndex[1] += 2;
    this.BlockIndex[2] += 2;
    this.BlockIndex[3] += 2;
    ++this.BlockIndex[4];
    ++this.BlockIndex[5];
    this.Dest[0] += 16;
    this.Dest[1] += 8;
    this.Dest[2] += 8;
  }

  #region inverse transforms (the VC-1 ones, or the MPEG-4 style ones of pre-standard WMV3 without FASTTX)

  /// <summary>Whether the sequence uses the integer transforms of SMPTE 421M (FASTTX, or Advanced profile).</summary>
  internal bool UseVc1Transform = true;

  internal void InvTrans8X8(short[] block, int offset) {
    if (this.UseVc1Transform)
      Vc1Dsp.InvTrans8X8(block, offset);
    else
      Vc1Dsp.SimpleIdctInt16(block, offset);
  }

  internal void InvTrans8X4(byte[] dest, int destOffset, int stride, short[] block, int offset) {
    if (this.UseVc1Transform)
      Vc1Dsp.InvTrans8X4(dest, destOffset, stride, block, offset);
    else
      Vc1Dsp.SimpleIdct84Add(dest, destOffset, stride, block, offset);
  }

  internal void InvTrans4X8(byte[] dest, int destOffset, int stride, short[] block, int offset) {
    if (this.UseVc1Transform)
      Vc1Dsp.InvTrans4X8(dest, destOffset, stride, block, offset);
    else
      Vc1Dsp.SimpleIdct48Add(dest, destOffset, stride, block, offset);
  }

  internal void InvTrans4X4(byte[] dest, int destOffset, int stride, short[] block, int offset) {
    if (this.UseVc1Transform)
      Vc1Dsp.InvTrans4X4(dest, destOffset, stride, block, offset);
    else
      Vc1Dsp.SimpleIdct44Add(dest, destOffset, stride, block, offset);
  }

  internal void InvTrans8X8Dc(byte[] dest, int destOffset, int stride, short[] block, int offset) {
    if (this.UseVc1Transform)
      Vc1Dsp.InvTrans8X8Dc(dest, destOffset, stride, block, offset);
    else
      Vc1Dsp.SimpleIdctAddInt16(dest, destOffset, stride, block, offset);
  }

  internal void InvTrans8X4Dc(byte[] dest, int destOffset, int stride, short[] block, int offset) {
    if (this.UseVc1Transform)
      Vc1Dsp.InvTrans8X4Dc(dest, destOffset, stride, block, offset);
    else
      Vc1Dsp.SimpleIdct84Add(dest, destOffset, stride, block, offset);
  }

  internal void InvTrans4X8Dc(byte[] dest, int destOffset, int stride, short[] block, int offset) {
    if (this.UseVc1Transform)
      Vc1Dsp.InvTrans4X8Dc(dest, destOffset, stride, block, offset);
    else
      Vc1Dsp.SimpleIdct48Add(dest, destOffset, stride, block, offset);
  }

  internal void InvTrans4X4Dc(byte[] dest, int destOffset, int stride, short[] block, int offset) {
    if (this.UseVc1Transform)
      Vc1Dsp.InvTrans4X4Dc(dest, destOffset, stride, block, offset);
    else
      Vc1Dsp.SimpleIdct44Add(dest, destOffset, stride, block, offset);
  }

  #endregion
}
