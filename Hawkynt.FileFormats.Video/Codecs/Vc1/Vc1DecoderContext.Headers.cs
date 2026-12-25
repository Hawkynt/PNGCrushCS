using System;
using System.IO;

namespace FileFormat.Codecs.Vc1;

internal sealed partial class Vc1DecoderContext {

  /// <summary>One pan-scan window of the last Advanced profile picture header (SMPTE 421M 7.1.1.21-24).</summary>
  internal readonly record struct PanScanWindow(int HorizontalOffset, int VerticalOffset, int Width, int Height);

  /// <summary>The pan-scan windows of the last picture header (empty when none were sent).</summary>
  internal PanScanWindow[] PanScanWindows = [];

  /// <summary>The display size of the Advanced profile sequence header's display extension, when present.</summary>
  internal int DisplayWidth, DisplayHeight;

  /// <summary>The sample aspect ratio stated by the sequence header (0/1 when unstated).</summary>
  internal int AspectNumerator, AspectDenominator = 1;

  /// <summary>The frame rate stated by the sequence header (0/0 when unstated).</summary>
  internal int FrameRateNumerator, FrameRateDenominator;

  /// <summary>HRD_RATE and HRD_BUFFER of each leaky bucket, and HRD_FULL from the last entry point.</summary>
  internal int[] HrdRate = [], HrdBuffer = [], HrdFull = [];

  /// <summary>Whether a sequence header and an entry point have been read (Advanced profile).</summary>
  internal bool SequenceInitialized, EntryPointInitialized;

  #region bitplanes (8.7)

  /// <summary>Rows that are either all zero or sent bit by bit (FFmpeg <c>decode_rowskip</c>).</summary>
  private void _DecodeRowskip(byte[] plane, int offset, int width, int height, int stride) {
    for (var y = 0; y < height; ++y) {
      if (this.Gb.GetBits1() == 0)
        Array.Clear(plane, offset, width);
      else
        for (var x = 0; x < width; ++x)
          plane[offset + x] = (byte)this.Gb.GetBits1();
      offset += stride;
    }
  }

  /// <summary>Columns that are either all zero or sent bit by bit (FFmpeg <c>decode_colskip</c>).</summary>
  private void _DecodeColskip(byte[] plane, int offset, int width, int height, int stride) {
    for (var x = 0; x < width; ++x) {
      if (this.Gb.GetBits1() == 0)
        for (var y = 0; y < height; ++y)
          plane[offset + (y * stride)] = 0;
      else
        for (var y = 0; y < height; ++y)
          plane[offset + (y * stride)] = (byte)this.Gb.GetBits1();
      ++offset;
    }
  }

  /// <summary>
  /// Decodes one picture-layer bitplane (FFmpeg <c>bitplane_decoding</c>): one bit per macroblock in one of the
  /// seven coding modes of 8.7, or nothing at all in raw mode, where the bits are sent in the macroblock layer.
  /// </summary>
  /// <returns>The coding mode times two plus the invert flag.</returns>
  private int _BitplaneDecoding(byte[] data, out int rawFlag) {
    var width = this.MbWidth;
    var height = this.MbHeight >> this.FieldMode;
    var stride = this.MbStride;
    var invert = this.Gb.GetBits1();
    var imode = this.Gb.GetVlc(Vc1Vlcs.Imode);
    var planep = 0;

    rawFlag = 0;
    switch (imode) {
      case ImodeRaw:
        rawFlag = 1;
        return invert;
      case ImodeDiff2:
      case ImodeNorm2: {
        int y, offset;
        if (((height * width) & 1) != 0) {
          data[planep++] = (byte)this.Gb.GetBits1();
          y = offset = 1;
          if (offset == width) {
            offset = 0;
            planep += stride - width;
          }
        } else
          y = offset = 0;

        for (; y < height * width; y += 2) {
          var code = this.Gb.GetVlc(Vc1Vlcs.Norm2);
          data[planep++] = (byte)(code & 1);
          if (++offset == width) {
            offset = 0;
            planep += stride - width;
          }
          data[planep++] = (byte)(code >> 1);
          if (++offset == width) {
            offset = 0;
            planep += stride - width;
          }
        }
        break;
      }
      case ImodeDiff6:
      case ImodeNorm6:
        if (height % 3 == 0 && width % 3 != 0) {
          // 2x3 tiles.
          for (var y = 0; y < height; y += 3) {
            for (var x = width & 1; x < width; x += 2) {
              var code = this.Gb.GetVlc(Vc1Vlcs.Norm6);
              if (code < 0)
                throw new InvalidDataException("A VC-1 bitplane holds an invalid NORM-6 code.");
              data[planep + x] = (byte)(code & 1);
              data[planep + x + 1] = (byte)((code >> 1) & 1);
              data[planep + x + stride] = (byte)((code >> 2) & 1);
              data[planep + x + 1 + stride] = (byte)((code >> 3) & 1);
              data[planep + x + (stride * 2)] = (byte)((code >> 4) & 1);
              data[planep + x + 1 + (stride * 2)] = (byte)((code >> 5) & 1);
            }
            planep += stride * 3;
          }
          if ((width & 1) != 0)
            this._DecodeColskip(data, 0, 1, height, stride);
        } else {
          // 3x2 tiles.
          planep += (height & 1) * stride;
          for (var y = height & 1; y < height; y += 2) {
            for (var x = width % 3; x < width; x += 3) {
              var code = this.Gb.GetVlc(Vc1Vlcs.Norm6);
              if (code < 0)
                throw new InvalidDataException("A VC-1 bitplane holds an invalid NORM-6 code.");
              data[planep + x] = (byte)(code & 1);
              data[planep + x + 1] = (byte)((code >> 1) & 1);
              data[planep + x + 2] = (byte)((code >> 2) & 1);
              data[planep + x + stride] = (byte)((code >> 3) & 1);
              data[planep + x + 1 + stride] = (byte)((code >> 4) & 1);
              data[planep + x + 2 + stride] = (byte)((code >> 5) & 1);
            }
            planep += stride * 2;
          }
          var columns = width % 3;
          if (columns != 0)
            this._DecodeColskip(data, 0, columns, height, stride);
          if ((height & 1) != 0)
            this._DecodeRowskip(data, columns, width - columns, 1, stride);
        }
        break;
      case ImodeRowskip:
        this._DecodeRowskip(data, 0, width, height, stride);
        break;
      case ImodeColskip:
        this._DecodeColskip(data, 0, width, height, stride);
        break;
    }

    if (imode is ImodeDiff2 or ImodeDiff6) {
      // The differential operator of 8.7.3.7.
      planep = 0;
      data[planep] ^= (byte)invert;
      for (var x = 1; x < width; ++x)
        data[planep + x] ^= data[planep + x - 1];
      for (var y = 1; y < height; ++y) {
        planep += stride;
        data[planep] ^= data[planep - stride];
        for (var x = 1; x < width; ++x)
          if (data[planep + x - 1] != data[planep + x - stride])
            data[planep + x] ^= (byte)invert;
          else
            data[planep + x] ^= data[planep + x - 1];
      }
    } else if (invert != 0) {
      var count = Math.Min(stride * height, data.Length);
      for (var x = 0; x < count; ++x)
        data[x] = (byte)(data[x] == 0 ? 1 : 0);
    }

    return (imode << 1) + invert;
  }

  #endregion

  /// <summary>Reads the picture-level differential quantiser syntax (FFmpeg <c>vop_dquant_decoding</c>, 7.1.1.31).</summary>
  private void _VopDquantDecoding() {
    if (this.Dquant != 2) {
      this.Dquantfrm = this.Gb.GetBits1();
      if (this.Dquantfrm == 0)
        return;

      this.Dqprofile = this.Gb.GetBits(2);
      switch (this.Dqprofile) {
        case DqProfileSingleEdge:
        case DqProfileDoubleEdges:
          this.Dqsbedge = this.Gb.GetBits(2);
          break;
        case DqProfileAllMbs:
          this.Dqbilevel = this.Gb.GetBits1();
          if (this.Dqbilevel == 0) {
            this.Halfpq = 0;
            return;
          }
          break;
      }
    }

    var pqdiff = this.Gb.GetBits(3);
    this.Altpq = pqdiff == 7 ? this.Gb.GetBits(5) : this.Pq + pqdiff + 1;
  }

  /// <summary>
  /// Reads a Simple or Main profile sequence header (<c>STRUCT_C</c>), or dispatches to the Advanced profile one
  /// (FFmpeg <c>ff_vc1_decode_sequence_header</c>).
  /// </summary>
  internal void DecodeSequenceHeader(Vc1GetBits gb) {
    this.Profile = gb.GetBits(2);
    if (this.Profile == ProfileAdvanced) {
      this.Zz8X4 = Vc1Data.AdvProgressive8x4Zz;
      this.Zz4X8 = Vc1Data.AdvProgressive4x8Zz;
      this._DecodeSequenceHeaderAdv(gb);
      return;
    }

    this.Chromaformat = 1;
    this.Zz8X4 = Vc1Data.Wmv2ScantableA;
    this.Zz4X8 = Vc1Data.Wmv2ScantableB;
    this.ResY411 = gb.GetBits1();
    this.ResSprite = gb.GetBits1();
    if (this.ResY411 != 0)
      throw new NotSupportedException("The sequence header selects the pre-standard WMV9 Y411 interlaced mode (RES_Y411), which FFmpeg does not decode either.");

    this.FrmrtqPostproc = gb.GetBits(3);
    this.BitrtqPostproc = gb.GetBits(5);
    this.LoopFilter = gb.GetBits1();
    this.ResX8 = gb.GetBits1();
    this.Multires = gb.GetBits1();
    this.ResFasttx = gb.GetBits1();
    this.Fastuvmc = gb.GetBits1();
    if (this.Profile == ProfileSimple && this.Fastuvmc == 0)
      throw new InvalidDataException("A Simple profile sequence header clears FASTUVMC, which Simple profile requires.");
    this.ExtendedMv = gb.GetBits1();
    if (this.Profile == ProfileSimple && this.ExtendedMv != 0)
      throw new InvalidDataException("A Simple profile sequence header sets EXTENDED_MV, which Simple profile forbids.");
    this.Dquant = gb.GetBits(2);
    this.Vstransform = gb.GetBits1();
    this.ResTranstab = gb.GetBits1();
    if (this.ResTranstab != 0)
      throw new InvalidDataException("The sequence header sets the reserved RES_TRANSTAB bit.");
    this.Overlap = gb.GetBits1();
    this.ResyncMarker = gb.GetBits1();
    this.Rangered = gb.GetBits1();
    this.MaxBFrames = gb.GetBits(3);
    this.QuantizerMode = gb.GetBits(2);
    this.Finterpflag = gb.GetBits1();

    if (this.ResSprite != 0)
      throw new NotSupportedException("The sequence header is a Windows Media Image sprite stream (RES_SPRITE), which is not a video sequence.");

    this.ResRtmFlag = gb.GetBits1();
    if (this.ResFasttx == 0)
      gb.SkipBits(16);
  }

  /// <summary>Reads an Advanced profile sequence header (FFmpeg <c>decode_sequence_header_adv</c>, 6.1).</summary>
  private void _DecodeSequenceHeaderAdv(Vc1GetBits gb) {
    this.ResRtmFlag = 1;
    this.Level = gb.GetBits(3);
    this.Chromaformat = gb.GetBits(2);
    if (this.Chromaformat != 1)
      throw new NotSupportedException($"The sequence header states COLORDIFF_FORMAT {this.Chromaformat}; only 4:2:0 (1) is defined.");

    this.FrmrtqPostproc = gb.GetBits(3);
    this.BitrtqPostproc = gb.GetBits(5);
    this.Postprocflag = gb.GetBits1();
    this.MaxCodedWidth = (gb.GetBits(12) + 1) << 1;
    this.MaxCodedHeight = (gb.GetBits(12) + 1) << 1;
    this.Broadcast = gb.GetBits1();
    this.Interlace = gb.GetBits1();
    this.Tfcntrflag = gb.GetBits1();
    this.Finterpflag = gb.GetBits1();
    gb.SkipBits(1);
    this.Psf = gb.GetBits1();
    if (this.Psf != 0)
      throw new NotSupportedException("The sequence header selects progressive segmented frames (PSF), which FFmpeg does not decode either.");

    this.MaxBFrames = 7;
    if (gb.GetBits1() != 0) {
      // Display extension: affects presentation only.
      this.DisplayWidth = gb.GetBits(14) + 1;
      this.DisplayHeight = gb.GetBits(14) + 1;
      var aspectRatio = gb.GetBits1() != 0 ? gb.GetBits(4) : 0;
      if (aspectRatio is > 0 and < 14) {
        this.AspectNumerator = Vc1Data.PixelAspect[aspectRatio][0];
        this.AspectDenominator = Vc1Data.PixelAspect[aspectRatio][1];
      } else if (aspectRatio == 15) {
        this.AspectNumerator = gb.GetBits(8) + 1;
        this.AspectDenominator = gb.GetBits(8) + 1;
      }

      if (gb.GetBits1() != 0) {
        if (gb.GetBits1() != 0) {
          this.FrameRateDenominator = 32;
          this.FrameRateNumerator = gb.GetBits(16) + 1;
        } else {
          var nr = gb.GetBits(8);
          var dr = gb.GetBits(4);
          if (nr is > 0 and < 8 && dr is > 0 and < 3) {
            this.FrameRateDenominator = Vc1Data.FpsDr[dr - 1];
            this.FrameRateNumerator = Vc1Data.FpsNr[nr - 1] * 1000;
          }
        }
      }

      if (gb.GetBits1() != 0) {
        this.ColorPrim = gb.GetBits(8);
        this.TransferChar = gb.GetBits(8);
        this.MatrixCoef = gb.GetBits(8);
      }
    }

    this.HrdParamFlag = gb.GetBits1();
    if (this.HrdParamFlag != 0) {
      this.HrdNumLeakyBuckets = gb.GetBits(5);
      this.BitRateExponent = gb.GetBits(4);
      this.BufferSizeExponent = gb.GetBits(4);
      this.HrdRate = new int[this.HrdNumLeakyBuckets];
      this.HrdBuffer = new int[this.HrdNumLeakyBuckets];
      for (var i = 0; i < this.HrdNumLeakyBuckets; ++i) {
        this.HrdRate[i] = gb.GetBits(16);
        this.HrdBuffer[i] = gb.GetBits(16);
      }
    }

    this.SequenceInitialized = true;
  }

  /// <summary>Reads an Advanced profile entry point header (FFmpeg <c>ff_vc1_decode_entry_point</c>, 6.2).</summary>
  internal void DecodeEntryPoint(Vc1GetBits gb) {
    this.BrokenLink = gb.GetBits1();
    this.ClosedEntry = gb.GetBits1();
    this.Panscanflag = gb.GetBits1();
    this.RefdistFlag = gb.GetBits1();
    this.LoopFilter = gb.GetBits1();
    this.Fastuvmc = gb.GetBits1();
    this.ExtendedMv = gb.GetBits1();
    this.Dquant = gb.GetBits(2);
    this.Vstransform = gb.GetBits1();
    this.Overlap = gb.GetBits1();
    this.QuantizerMode = gb.GetBits(2);

    if (this.HrdParamFlag != 0) {
      this.HrdFull = new int[this.HrdNumLeakyBuckets];
      for (var i = 0; i < this.HrdNumLeakyBuckets; ++i)
        this.HrdFull[i] = gb.GetBits(8);
    }

    int width, height;
    if (gb.GetBits1() != 0) {
      width = (gb.GetBits(12) + 1) << 1;
      height = (gb.GetBits(12) + 1) << 1;
    } else {
      width = this.MaxCodedWidth;
      height = this.MaxCodedHeight;
    }
    this.EntryPointWidth = width;
    this.EntryPointHeight = height;

    if (this.ExtendedMv != 0)
      this.ExtendedDmv = gb.GetBits1();
    if ((this.RangeMapyFlag = gb.GetBits1()) != 0)
      this.RangeMapy = gb.GetBits(3);
    if ((this.RangeMapuvFlag = gb.GetBits1()) != 0)
      this.RangeMapuv = gb.GetBits(3);

    this.EntryPointInitialized = true;
  }

  /// <summary>The coded size the last entry point header stated.</summary>
  internal int EntryPointWidth, EntryPointHeight;

  /// <summary>
  /// Reads every sequence header and entry point in start-code framed codec private data (FFmpeg
  /// <c>ff_vc1_decode_extradata</c>).
  /// </summary>
  internal void DecodeExtradata(ReadOnlySpan<byte> extradata) {
    var start = Vc1StartCodes.FindNextMarker(extradata, 0);
    var next = start;
    for (; next < extradata.Length; start = next) {
      next = Vc1StartCodes.FindNextMarker(extradata, start + 4);
      var size = next - start - 4;
      if (size <= 0)
        continue;
      var gb = new Vc1GetBits(Vc1StartCodes.Unescape(extradata.Slice(start + 4, size)));
      switch (Vc1StartCodes.ReadMarker(extradata, start)) {
        case Vc1CodeSeqHdr:
          this.DecodeSequenceHeader(gb);
          break;
        case Vc1CodeEntryPoint:
          this.DecodeEntryPoint(gb);
          break;
      }
    }
  }

  /// <summary>Fills an intensity compensation lookup pair (FFmpeg <c>INIT_LUT</c>, 8.3.8).</summary>
  private static void _InitLut(int lumscale, int lumshift, byte[] luty, byte[] lutuv, bool chain) {
    int scale, shift;
    if (lumscale == 0) {
      scale = -64;
      shift = (255 - (lumshift * 2)) * 64;
      if (lumshift > 31)
        shift += 128 << 6;
    } else {
      scale = lumscale + 32;
      shift = lumshift > 31 ? (lumshift - 64) * 64 : lumshift << 6;
    }

    for (var i = 0; i < 256; ++i) {
      int iy = chain ? luty[i] : i;
      int iu = chain ? lutuv[i] : i;
      luty[i] = _ClipUint8(((scale * iy) + shift + 32) >> 6);
      lutuv[i] = _ClipUint8(((scale * (iu - 128)) + (128 * 64) + 32) >> 6);
    }
  }

  private static byte _ClipUint8(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

  /// <summary>
  /// Moves the intensity compensation state on by one anchor picture (FFmpeg <c>rotate_luts</c>): what applied to
  /// the next anchor now applies to the last, and the current picture starts from identity tables.
  /// </summary>
  private void _RotateLuts() {
    if (this.PictType is PictureTypeBi or PictureTypeB) {
      this.CurrUseIcSlot = IcSlot.Aux;
      this.CurrLuty = this.AuxLuty;
      this.CurrLutuv = this.AuxLutuv;
    } else {
      (this.LastUseIc, this.NextUseIc) = (this.NextUseIc, this.LastUseIc);
      this.CurrUseIcSlot = IcSlot.Next;
      _SwapContents(this.LastLuty, this.NextLuty);
      this.CurrLuty = this.NextLuty;
      _SwapContents(this.LastLutuv, this.NextLutuv);
      this.CurrLutuv = this.NextLutuv;
    }

    _InitLut(32, 0, this.CurrLuty[0], this.CurrLutuv[0], false);
    _InitLut(32, 0, this.CurrLuty[1], this.CurrLutuv[1], false);
    this.CurrUseIc = 0;
  }

  private static void _SwapContents(byte[][] a, byte[][] b) {
    Span<byte> temp = stackalloc byte[256];
    for (var i = 0; i < 2; ++i) {
      a[i].CopyTo(temp);
      b[i].CopyTo(a[i], 0);
      temp.CopyTo(b[i]);
    }
  }

  /// <summary>Reads BFRACTION (FFmpeg <c>read_bfraction</c>, 7.1.1.14).</summary>
  private void _ReadBfraction(Vc1GetBits gb) {
    var index = gb.GetBits(3);
    if (index == 7)
      index = 7 + gb.GetBits(4);
    if (index == 21)
      throw new InvalidDataException("The picture header uses the reserved BFRACTION code.");
    this.BfractionLutIndex = index;
    this.Bfraction = Vc1Data.BfractionLut[index];
  }

  /// <summary>Reads the shared PQINDEX, HALFQP and PQUANTIZER syntax.</summary>
  private void _ReadQuantizer(Vc1GetBits gb) {
    var pqindex = gb.GetBits(5);
    if (pqindex == 0)
      throw new InvalidDataException("The picture header states PQINDEX 0, which is reserved.");
    this.Pq = this.QuantizerMode == QuantFrameImplicit ? Vc1Data.PquantTable[0][pqindex] : Vc1Data.PquantTable[1][pqindex];
    this.Pqindex = pqindex;
    this.Halfpq = pqindex < 9 ? gb.GetBits1() : 0;
    this.Pquantizer = this.QuantizerMode switch {
      QuantFrameImplicit => pqindex < 9 ? 1 : 0,
      QuantNonUniform => 0,
      QuantFrameExplicit => gb.GetBits1(),
      _ => 1,
    };
  }

  private void _SetMotionRange() {
    this.KX = this.Mvrange + 9 + (this.Mvrange >> 1);
    this.KY = this.Mvrange + 8;
    this.RangeX = 1 << (this.KX - 1);
    this.RangeY = 1 << (this.KY - 1);
  }

  private void _ReadTransformTypeSyntax(Vc1GetBits gb) {
    if (this.Vstransform != 0) {
      this.Ttmbf = gb.GetBits1();
      this.Ttfrm = this.Ttmbf != 0 ? Vc1Data.TtfrmToTt[gb.GetBits(2)] : 0;
    } else {
      this.Ttmbf = 1;
      this.Ttfrm = Tt8X8;
    }
  }

  private void _SetProgressiveMotionPrecision() {
    var mode = this.MvMode == MvPmodeIntensityComp ? this.MvMode2 : this.MvMode;
    this.QuarterSample = mode != MvPmode1MvHpel && mode != MvPmode1MvHpelBilin ? 1 : 0;
    this.Mspel = mode != MvPmode1MvHpelBilin ? 1 : 0;
  }

  private bool _IsMixedMv() => (this.MvMode == MvPmodeIntensityComp && this.MvMode2 == MvPmodeMixedMv) || this.MvMode == MvPmodeMixedMv;

  /// <summary>Reads a Simple or Main profile picture header (FFmpeg <c>ff_vc1_parse_frame_header</c>, 7.1.1).</summary>
  internal void ParseFrameHeader(Vc1GetBits gb) {
    this.FieldMode = 0;
    this.Fcm = FcmProgressive;
    if (this.Finterpflag != 0)
      this.Interpfrm = gb.GetBits1();
    gb.SkipBits(2);
    this.Rangeredfrm = 0;
    if (this.Rangered != 0)
      this.Rangeredfrm = gb.GetBits1();
    if (gb.GetBits1() != 0)
      this.PictType = PictureTypeP;
    else
      this.PictType = this.MaxBFrames != 0 && gb.GetBits1() == 0 ? PictureTypeB : PictureTypeI;

    this.BiType = 0;
    if (this.PictType == PictureTypeB) {
      this._ReadBfraction(gb);
      if (this.Bfraction == 0)
        this.PictType = PictureTypeBi;
    }
    if (this.PictType is PictureTypeI or PictureTypeBi)
      gb.SkipBits(7);

    if (this.PictType is PictureTypeI or PictureTypeBi)
      this.Rnd = 1;
    if (this.PictType == PictureTypeP)
      this.Rnd ^= 1;

    if (gb.BitsLeft < 5)
      throw new InvalidDataException("The picture header ends before its quantiser.");
    this._ReadQuantizer(gb);
    this.Dquantfrm = 0;
    if (this.ExtendedMv == 1)
      this.Mvrange = gb.GetUnary(0, 3);
    this._SetMotionRange();
    if (this.Multires != 0 && this.PictType != PictureTypeB)
      this.Respic = gb.GetBits(2);

    this.X8Type = this.ResX8 != 0 && this.PictType is PictureTypeI or PictureTypeBi ? gb.GetBits1() : 0;

    if (this.FirstPicHeaderFlag != 0)
      this._RotateLuts();

    switch (this.PictType) {
      case PictureTypeP: {
        this.TtIndex = (this.Pq > 4 ? 1 : 0) + (this.Pq > 12 ? 1 : 0);
        var lowquant = this.Pq > 12 ? 0 : 1;
        this.MvMode = Vc1Data.MvPmodeTable[lowquant][gb.GetUnary(1, 4)];
        if (this.MvMode == MvPmodeIntensityComp) {
          this.MvMode2 = Vc1Data.MvPmodeTable2[lowquant][gb.GetUnary(1, 3)];
          this.Lumscale = gb.GetBits(6);
          this.Lumshift = gb.GetBits(6);
          this.LastUseIc = 1;
          _InitLut(this.Lumscale, this.Lumshift, this.LastLuty[0], this.LastLutuv[0], true);
          _InitLut(this.Lumscale, this.Lumshift, this.LastLuty[1], this.LastLutuv[1], true);
        }
        this._SetProgressiveMotionPrecision();

        if (this._IsMixedMv())
          this._BitplaneDecoding(this.MvTypeMbPlane, out this.MvTypeIsRaw);
        else {
          this.MvTypeIsRaw = 0;
          Array.Clear(this.MvTypeMbPlane, 0, Math.Min(this.MvTypeMbPlane.Length, this.MbStride * this.MbHeight));
        }
        this._BitplaneDecoding(this.MbSkipTable, out this.SkipIsRaw);

        if (gb.BitsLeft < 4)
          throw new InvalidDataException("The P picture header ends before its table selectors.");
        this.MvTableIndex = gb.GetBits(2);
        this.Cbptab = gb.GetBits(2);
        this.CbpcyVlc = Vc1Vlcs.CbpcyP[this.Cbptab];
        if (this.Dquant != 0)
          this._VopDquantDecoding();
        this._ReadTransformTypeSyntax(gb);
        break;
      }
      case PictureTypeB:
        this.TtIndex = (this.Pq > 4 ? 1 : 0) + (this.Pq > 12 ? 1 : 0);
        this.MvMode = gb.GetBits1() != 0 ? MvPmode1Mv : MvPmode1MvHpelBilin;
        this.QuarterSample = this.MvMode == MvPmode1Mv ? 1 : 0;
        this.Mspel = this.QuarterSample;
        this._BitplaneDecoding(this.DirectMbPlane, out this.DmbIsRaw);
        this._BitplaneDecoding(this.MbSkipTable, out this.SkipIsRaw);
        this.MvTableIndex = gb.GetBits(2);
        this.Cbptab = gb.GetBits(2);
        this.CbpcyVlc = Vc1Vlcs.CbpcyP[this.Cbptab];
        if (this.Dquant != 0)
          this._VopDquantDecoding();
        this._ReadTransformTypeSyntax(gb);
        break;
    }

    if (this.X8Type == 0) {
      this.CAcTableIndex = gb.Decode012();
      if (this.PictType is PictureTypeI or PictureTypeBi)
        this.YAcTableIndex = gb.Decode012();
      this.DcTableIndex = gb.GetBits1();
    }

    if (this.PictType == PictureTypeBi) {
      this.PictType = PictureTypeB;
      this.BiType = 1;
    }
  }

  /// <summary>Reads an Advanced profile picture or field header (FFmpeg <c>ff_vc1_parse_frame_header_adv</c>, 7.1.1).</summary>
  internal void ParseFrameHeaderAdv(Vc1GetBits gb) {
    this.Numref = 0;
    this.PFrameSkipped = 0;
    if (this.SecondField != 0) {
      if (this.Fcm != FcmIlaceField || this.FieldMode != 1)
        throw new InvalidDataException("A second field header follows a picture that is not a field pair.");
      if ((this.Fptype & 4) != 0)
        this.PictType = (this.Fptype & 1) != 0 ? PictureTypeBi : PictureTypeB;
      else
        this.PictType = (this.Fptype & 1) != 0 ? PictureTypeP : PictureTypeI;
      if (this.CurPic != null)
        this.CurPic.PictType = this.PictType;
      if (this.PicHeaderFlag == 0) {
        this._ParseCommonInfo(gb);
        return;
      }
    }

    var fieldMode = 0;
    int fcm;
    if (this.Interlace != 0) {
      fcm = gb.Decode012();
      if (fcm == FcmIlaceField)
        fieldMode = 1;
    } else
      fcm = FcmProgressive;

    if (this.FirstPicHeaderFlag == 0 && this.FieldMode != fieldMode)
      throw new InvalidDataException("A slice header changes the frame coding mode of its picture.");
    this.FieldMode = fieldMode;
    this.Fcm = fcm;

    if (this.FieldMode != 0) {
      this.MbHeight = (((this.Height + 15) >> 4) + 1) & ~1;
      this.Fptype = gb.GetBits(3);
      if ((this.Fptype & 4) != 0)
        this.PictType = (this.Fptype & 2) != 0 ? PictureTypeBi : PictureTypeB;
      else
        this.PictType = (this.Fptype & 2) != 0 ? PictureTypeP : PictureTypeI;
    } else {
      this.MbHeight = (this.Height + 15) >> 4;
      switch (gb.GetUnary(0, 4)) {
        case 0:
          this.PictType = PictureTypeP;
          break;
        case 1:
          this.PictType = PictureTypeB;
          break;
        case 2:
          this.PictType = PictureTypeI;
          break;
        case 3:
          this.PictType = PictureTypeBi;
          break;
        default:
          this.PictType = PictureTypeP;
          this.PFrameSkipped = 1;
          break;
      }
    }

    if (this.Tfcntrflag != 0)
      this.Tfcntr = gb.GetBits(8);
    this.Rff = 0;
    this.Rptfrm = 0;
    if (this.Broadcast != 0) {
      if (this.Interlace == 0 || this.Psf != 0)
        this.Rptfrm = gb.GetBits(2);
      else {
        this.Tff = gb.GetBits1();
        this.Rff = gb.GetBits1();
      }
    } else
      this.Tff = 1;

    if (this.Panscanflag != 0)
      this._ReadPanScan(gb);
    else
      this.PanScanWindows = [];

    if (this.PFrameSkipped != 0)
      return;

    this.Rnd = gb.GetBits1();
    if (this.Interlace != 0)
      this.Uvsamp = gb.GetBits1();
    if (this.FieldMode != 0) {
      if (this.RefdistFlag == 0)
        this.Refdist = 0;
      else if (this.PictType != PictureTypeB && this.PictType != PictureTypeBi) {
        this.Refdist = gb.GetBits(2);
        if (this.Refdist == 3)
          this.Refdist += gb.GetUnary(0, 14);
        if (this.Refdist > 16)
          throw new InvalidDataException($"The field header states REFDIST {this.Refdist}, above the 16 allowed.");
      }
      if (this.PictType is PictureTypeB or PictureTypeBi) {
        this._ReadBfraction(gb);
        this.Frfd = (this.Bfraction * this.Refdist) >> 8;
        this.Brfd = this.Refdist - this.Frfd - 1;
        if (this.Brfd < 0)
          this.Brfd = 0;
      }
      this._ParseCommonInfo(gb);
      return;
    }

    if (this.Fcm == FcmProgressive) {
      if (this.Finterpflag != 0)
        this.Interpfrm = gb.GetBits1();
      if (this.PictType == PictureTypeB) {
        this._ReadBfraction(gb);
        if (this.Bfraction == 0)
          this.PictType = PictureTypeBi;
      }
    }

    this._ParseCommonInfo(gb);
  }

  /// <summary>
  /// Reads the pan-scan windows of a picture header (7.1.1.20-24). FFmpeg reports pan-scan as a missing feature and
  /// does not consume these bits; this reads them as SMPTE ST 421 Figure 93 counts them.
  /// </summary>
  private void _ReadPanScan(Vc1GetBits gb) {
    if (gb.GetBits1() == 0) {
      this.PanScanWindows = [];
      return;
    }

    int count;
    if (this.Interlace != 0 && this.Psf == 0)
      count = this.Broadcast != 0 ? 2 + this.Rff : 2;
    else
      count = this.Broadcast != 0 ? 1 + this.Rptfrm : 1;

    this.Numpanscanwin = count;
    var windows = new PanScanWindow[count];
    for (var i = 0; i < count; ++i)
      windows[i] = new(gb.GetBits(18), gb.GetBits(18), gb.GetBits(14), gb.GetBits(14));
    this.PanScanWindows = windows;
  }

  /// <summary>The part of the Advanced profile header shared by frames and both fields (<c>parse_common_info</c>).</summary>
  private void _ParseCommonInfo(Vc1GetBits gb) {
    if (this.FieldMode != 0)
      this.CurFieldType = (this.Tff ^ this.SecondField) == 0 ? 1 : 0;

    this._ReadQuantizer(gb);
    this.Dquantfrm = 0;
    if (this.Postprocflag != 0)
      this.Postproc = gb.GetBits(2);

    if (this.FirstPicHeaderFlag != 0)
      this._RotateLuts();

    switch (this.PictType) {
      case PictureTypeI:
      case PictureTypeBi:
        if (this.Fcm == FcmIlaceFrame)
          this._BitplaneDecoding(this.FieldtxPlane, out this.FieldtxIsRaw);
        else
          this.FieldtxIsRaw = 0;
        this._BitplaneDecoding(this.AcpredPlane, out this.AcpredIsRaw);
        this.Condover = CondoverNone;
        if (this.Overlap != 0 && this.Pq <= 8) {
          this.Condover = gb.Decode012();
          if (this.Condover == CondoverSelect)
            this._BitplaneDecoding(this.OverFlagsPlane, out this.OverflgIsRaw);
        }
        break;
      case PictureTypeP:
        this._ParsePAdv(gb);
        break;
      case PictureTypeB:
        this._ParseBAdv(gb);
        break;
    }

    this.CAcTableIndex = gb.Decode012();
    if (this.PictType is PictureTypeI or PictureTypeBi)
      this.YAcTableIndex = gb.Decode012();
    else if (this.Fcm != FcmProgressive && this.QuarterSample == 0) {
      this.RangeX <<= 1;
      this.RangeY <<= 1;
    }

    this.DcTableIndex = gb.GetBits1();
    if (this.PictType is PictureTypeI or PictureTypeBi && this.Dquant != 0)
      this._VopDquantDecoding();

    this.BiType = this.PictType == PictureTypeBi ? 1 : 0;
    if (this.BiType != 0)
      this.PictType = PictureTypeB;
  }

  private void _ParsePAdv(Vc1GetBits gb) {
    if (this.FieldMode != 0) {
      this.Numref = gb.GetBits1();
      if (this.Numref == 0) {
        this.Reffield = gb.GetBits1();
        this.RefFieldType[0] = this.Reffield ^ (this.CurFieldType == 0 ? 1 : 0);
      }
    }
    this.Mvrange = this.ExtendedMv != 0 ? gb.GetUnary(0, 3) : 0;
    if (this.Interlace != 0) {
      this.Dmvrange = this.ExtendedDmv != 0 ? gb.GetUnary(0, 3) : 0;
      if (this.Fcm == FcmIlaceFrame) {
        this.Fourmvswitch = gb.GetBits1();
        this.Intcomp = gb.GetBits1();
        if (this.Intcomp != 0) {
          this.Lumscale = gb.GetBits(6);
          this.Lumshift = gb.GetBits(6);
          _InitLut(this.Lumscale, this.Lumshift, this.LastLuty[0], this.LastLutuv[0], true);
          _InitLut(this.Lumscale, this.Lumshift, this.LastLuty[1], this.LastLutuv[1], true);
          this.LastUseIc = 1;
        }
        this._BitplaneDecoding(this.MbSkipTable, out this.SkipIsRaw);
        this.Mbmodetab = gb.GetBits(2);
        this.MbmodeVlc = this.Fourmvswitch != 0 ? Vc1Vlcs.Intfr4MvMbmode[this.Mbmodetab] : Vc1Vlcs.IntfrNon4MvMbmode[this.Mbmodetab];
        this.Imvtab = gb.GetBits(2);
        this.ImvVlc = Vc1Vlcs.Ref1Mvdata[this.Imvtab];
        this.Icbptab = gb.GetBits(3);
        this.CbpcyVlc = Vc1Vlcs.Icbpcy[this.Icbptab];
        this.Twomvbptab = gb.GetBits(2);
        this.TwomvbpVlc = Vc1Vlcs.Mv2BlockPattern[this.Twomvbptab];
        if (this.Fourmvswitch != 0) {
          this.Fourmvbptab = gb.GetBits(2);
          this.FourmvbpVlc = Vc1Vlcs.Mv4BlockPattern[this.Fourmvbptab];
        }
      }
    }
    this._SetMotionRange();
    this.TtIndex = (this.Pq > 4 ? 1 : 0) + (this.Pq > 12 ? 1 : 0);

    if (this.Fcm != FcmIlaceFrame) {
      var mvmode = gb.GetUnary(1, 4);
      var lowquant = this.Pq > 12 ? 0 : 1;
      this.MvMode = Vc1Data.MvPmodeTable[lowquant][mvmode];
      if (this.MvMode == MvPmodeIntensityComp) {
        var mvmode2 = gb.GetUnary(1, 3);
        this.MvMode2 = Vc1Data.MvPmodeTable2[lowquant][mvmode2];
        this.Intcompfield = this.FieldMode != 0 ? gb.Decode210() ^ 3 : 3;

        this.Lumscale2 = this.Lumscale = 32;
        this.Lumshift2 = this.Lumshift = 0;
        if ((this.Intcompfield & 1) != 0) {
          this.Lumscale = gb.GetBits(6);
          this.Lumshift = gb.GetBits(6);
        }
        if ((this.Intcompfield & 2) != 0 && this.FieldMode != 0) {
          this.Lumscale2 = gb.GetBits(6);
          this.Lumshift2 = gb.GetBits(6);
        } else if (this.FieldMode == 0) {
          this.Lumscale2 = this.Lumscale;
          this.Lumshift2 = this.Lumshift;
        }

        if (this.FieldMode != 0 && this.SecondField != 0) {
          var other = this.CurFieldType ^ 1;
          var same = this.CurFieldType;
          if (this.CurFieldType != 0) {
            _InitLut(this.Lumscale, this.Lumshift, this.CurrLuty[other], this.CurrLutuv[other], false);
            _InitLut(this.Lumscale2, this.Lumshift2, this.LastLuty[same], this.LastLutuv[same], true);
          } else {
            _InitLut(this.Lumscale2, this.Lumshift2, this.CurrLuty[other], this.CurrLutuv[other], false);
            _InitLut(this.Lumscale, this.Lumshift, this.LastLuty[same], this.LastLutuv[same], true);
          }
          this.CurrUseIc = 1;
          this.NextUseIc = 1;
        } else {
          _InitLut(this.Lumscale, this.Lumshift, this.LastLuty[0], this.LastLutuv[0], true);
          _InitLut(this.Lumscale2, this.Lumshift2, this.LastLuty[1], this.LastLutuv[1], true);
        }
        this.LastUseIc = 1;
      }
      this._SetProgressiveMotionPrecision();
    }

    if (this.Fcm == FcmProgressive) {
      if (this._IsMixedMv())
        this._BitplaneDecoding(this.MvTypeMbPlane, out this.MvTypeIsRaw);
      else {
        this.MvTypeIsRaw = 0;
        Array.Clear(this.MvTypeMbPlane, 0, Math.Min(this.MvTypeMbPlane.Length, this.MbStride * this.MbHeight));
      }
      this._BitplaneDecoding(this.MbSkipTable, out this.SkipIsRaw);
      this.MvTableIndex = gb.GetBits(2);
      this.Cbptab = gb.GetBits(2);
      this.CbpcyVlc = Vc1Vlcs.CbpcyP[this.Cbptab];
    } else if (this.Fcm == FcmIlaceFrame) {
      this.QuarterSample = 1;
      this.Mspel = 1;
    } else {
      this.Mbmodetab = gb.GetBits(3);
      this.Imvtab = gb.GetBits(2 + this.Numref);
      this.ImvVlc = this.Numref == 0 ? Vc1Vlcs.Ref1Mvdata[this.Imvtab] : Vc1Vlcs.Ref2Mvdata[this.Imvtab];
      this.Icbptab = gb.GetBits(3);
      this.CbpcyVlc = Vc1Vlcs.Icbpcy[this.Icbptab];
      if (this._IsMixedMv()) {
        this.Fourmvbptab = gb.GetBits(2);
        this.FourmvbpVlc = Vc1Vlcs.Mv4BlockPattern[this.Fourmvbptab];
        this.MbmodeVlc = Vc1Vlcs.IfMmvMbmode[this.Mbmodetab];
      } else
        this.MbmodeVlc = Vc1Vlcs.If1MvMbmode[this.Mbmodetab];
    }

    if (this.Dquant != 0)
      this._VopDquantDecoding();
    this._ReadTransformTypeSyntax(gb);
  }

  private void _ParseBAdv(Vc1GetBits gb) {
    if (this.Fcm == FcmIlaceFrame) {
      this._ReadBfraction(gb);
      if (this.Bfraction == 0)
        throw new InvalidDataException("An interlaced frame B picture states the BI fraction.");
    }
    this.Mvrange = this.ExtendedMv != 0 ? gb.GetUnary(0, 3) : 0;
    this._SetMotionRange();
    this.TtIndex = (this.Pq > 4 ? 1 : 0) + (this.Pq > 12 ? 1 : 0);

    if (this.FieldMode != 0) {
      if (this.ExtendedDmv != 0)
        this.Dmvrange = gb.GetUnary(0, 3);
      var mvmode = gb.GetUnary(1, 3);
      var lowquant = this.Pq > 12 ? 0 : 1;
      this.MvMode = Vc1Data.MvPmodeTable2[lowquant][mvmode];
      this.QuarterSample = this.MvMode is MvPmode1Mv or MvPmodeMixedMv ? 1 : 0;
      this.Mspel = this.MvMode != MvPmode1MvHpelBilin ? 1 : 0;
      this._BitplaneDecoding(this.ForwardMbPlane, out this.FmbIsRaw);
      this.Mbmodetab = gb.GetBits(3);
      this.MbmodeVlc = this.MvMode == MvPmodeMixedMv ? Vc1Vlcs.IfMmvMbmode[this.Mbmodetab] : Vc1Vlcs.If1MvMbmode[this.Mbmodetab];
      this.Imvtab = gb.GetBits(3);
      this.ImvVlc = Vc1Vlcs.Ref2Mvdata[this.Imvtab];
      this.Icbptab = gb.GetBits(3);
      this.CbpcyVlc = Vc1Vlcs.Icbpcy[this.Icbptab];
      if (this.MvMode == MvPmodeMixedMv) {
        this.Fourmvbptab = gb.GetBits(2);
        this.FourmvbpVlc = Vc1Vlcs.Mv4BlockPattern[this.Fourmvbptab];
      }
      this.Numref = 1;
    } else if (this.Fcm == FcmIlaceFrame) {
      if (this.ExtendedDmv != 0)
        this.Dmvrange = gb.GetUnary(0, 3);
      gb.SkipBits(1); // INTCOMP, which shall be 0 in B pictures.
      this.Intcomp = 0;
      this.MvMode = MvPmode1Mv;
      this.Fourmvswitch = 0;
      this.QuarterSample = 1;
      this.Mspel = 1;
      this._BitplaneDecoding(this.DirectMbPlane, out this.DmbIsRaw);
      this._BitplaneDecoding(this.MbSkipTable, out this.SkipIsRaw);
      this.Mbmodetab = gb.GetBits(2);
      this.MbmodeVlc = Vc1Vlcs.IntfrNon4MvMbmode[this.Mbmodetab];
      this.Imvtab = gb.GetBits(2);
      this.ImvVlc = Vc1Vlcs.Ref1Mvdata[this.Imvtab];
      this.Icbptab = gb.GetBits(3);
      this.CbpcyVlc = Vc1Vlcs.Icbpcy[this.Icbptab];
      this.Twomvbptab = gb.GetBits(2);
      this.TwomvbpVlc = Vc1Vlcs.Mv2BlockPattern[this.Twomvbptab];
      this.Fourmvbptab = gb.GetBits(2);
      this.FourmvbpVlc = Vc1Vlcs.Mv4BlockPattern[this.Fourmvbptab];
    } else {
      this.MvMode = gb.GetBits1() != 0 ? MvPmode1Mv : MvPmode1MvHpelBilin;
      this.QuarterSample = this.MvMode == MvPmode1Mv ? 1 : 0;
      this.Mspel = this.QuarterSample;
      this._BitplaneDecoding(this.DirectMbPlane, out this.DmbIsRaw);
      this._BitplaneDecoding(this.MbSkipTable, out this.SkipIsRaw);
      this.MvTableIndex = gb.GetBits(2);
      this.Cbptab = gb.GetBits(2);
      this.CbpcyVlc = Vc1Vlcs.CbpcyP[this.Cbptab];
    }

    if (this.Dquant != 0)
      this._VopDquantDecoding();
    this._ReadTransformTypeSyntax(gb);
  }
}
