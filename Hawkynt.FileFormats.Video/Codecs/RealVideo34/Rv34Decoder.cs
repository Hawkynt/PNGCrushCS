using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>
/// The decoder RealVideo 3 and RealVideo 4 share: slices, macroblocks, coefficients, motion vectors,
/// motion compensation and picture order.
/// </summary>
/// <remarks>
/// Converted from FFmpeg <c>libavcodec/rv34.c</c> by Konstantin Shishkov (LGPL-2.1-or-later), with the
/// generation-specific parts of <c>rv30.c</c> and <c>rv40.c</c> selected by <see cref="_rv30"/>. The
/// structure follows the original function by function so that the two can be read side by side; the
/// differences are of form. Pictures are separate objects rather than pooled buffers, and the loop filter
/// runs over the whole picture once its last slice is decoded instead of two macroblock rows behind the
/// decoder — FFmpeg's filter only ever touches rows no later macroblock of the same picture reads, so the
/// samples come out the same.
/// <para/>
/// Output follows FFmpeg's order: a reference picture is handed out when the next reference arrives (B
/// pictures straight away), and <see cref="Flush"/> hands out the last one.
/// </remarks>
internal sealed partial class Rv34Decoder {

  // RealVideo macroblock types (enum RV40BlockTypes in rv34.h).
  internal const int MbIntra = 0;
  internal const int MbIntra16x16 = 1;
  internal const int MbP16x16 = 2;
  internal const int MbP8x8 = 3;
  internal const int MbBForward = 4;
  internal const int MbBBackward = 5;
  internal const int MbSkip = 6;
  internal const int MbBDirect = 7;
  internal const int MbP16x8 = 8;
  internal const int MbP8x16 = 9;
  internal const int MbBBidir = 10;
  internal const int MbPMix16x16 = 11;
  internal const int MbTypes = 12;

  private static readonly int[] _MbTypeToFlags = [
    Rv34MbFlags.Intra4x4,
    Rv34MbFlags.Intra16x16 | Rv34MbFlags.SeparateDc,
    Rv34MbFlags.Size16x16 | Rv34MbFlags.ForwardMv,
    Rv34MbFlags.Size8x8 | Rv34MbFlags.ForwardMv,
    Rv34MbFlags.Size16x16 | Rv34MbFlags.ForwardMv,
    Rv34MbFlags.Size16x16 | Rv34MbFlags.BackwardMv,
    Rv34MbFlags.Skip,
    Rv34MbFlags.Direct2 | Rv34MbFlags.Size16x16,
    Rv34MbFlags.Size16x8 | Rv34MbFlags.ForwardMv,
    Rv34MbFlags.Size8x16 | Rv34MbFlags.ForwardMv,
    Rv34MbFlags.Size16x16 | Rv34MbFlags.BidirMv,
    Rv34MbFlags.Size16x16 | Rv34MbFlags.ForwardMv | Rv34MbFlags.SeparateDc,
  ];

  private static readonly int[] _PartWidth = [2, 2, 2, 1, 2, 2, 2, 2, 2, 1, 2, 2];
  private static readonly int[] _PartHeight = [2, 2, 2, 1, 2, 2, 2, 2, 1, 2, 2, 2];
  private static readonly int[] _AvailIndexes = [6, 7, 10, 11];
  private static readonly int[] _NumMvs = [0, 0, 1, 4, 1, 1, 0, 0, 2, 2, 2, 1];
  private static readonly int[] _ChromaCoeffs = [0, 3, 5];

  private readonly bool _rv30;
  private readonly int _maxRpr;
  private readonly byte[] _privateData;
  private readonly int _originalWidth;
  private readonly int _originalHeight;

  private int _width;
  private int _height;
  private int _mbWidth;
  private int _mbHeight;

  private Rv34Picture? _last;
  private Rv34Picture? _next;
  private Rv34Picture? _current;
  private Rv34PictureType _pictureType;

  // Per-picture working state (rv34_decoder_alloc).
  private int[] _mbType = [];
  private ushort[] _cbpLuma = [];
  private byte[] _cbpChroma = [];
  private ushort[] _deblockCoefs = [];
  private sbyte[] _intraTypesHistory = [];
  private int _intraTypesStride;

  // Slice state.
  private Rv34SliceHeader _slice;
  private int _mbX;
  private int _mbY;
  private int _resyncMbX;
  private int _resyncMbY;
  private bool _firstSliceLine;
  private int _mbNumLeft;
  private int _mbSkipRun;
  private int _qscale;

  // Macroblock state.
  private Rv34VlcSet _vlcs = null!;
  private int _blockType;
  private int _lumaVlc;
  private int _chromaVlc;
  private bool _is16;
  private readonly int[,] _dmv = new int[4, 2];
  private readonly int[] _availCache = new int[12];
  private readonly short[] _block = new short[16];

  // B-picture weighting.
  private int _curPts, _lastPts, _nextPts;
  private int _weight1, _weight2, _mvWeight1, _mvWeight2;
  private bool _scaledWeight;

  internal Rv34Decoder(bool rv30, int width, int height, ReadOnlySpan<byte> privateData) {
    this._rv30 = rv30;
    this._privateData = privateData.ToArray();
    this._originalWidth = width;
    this._originalHeight = height;
    this._maxRpr = privateData.Length >= 2 ? privateData[1] & 7 : 0;
    this._Resize(width, height);
  }

  internal int Width => this._width;
  internal int Height => this._height;

  /// <summary>The picture most recently completed, for an encoder reconstructing its own references.</summary>
  internal Rv34Picture? LastDecoded { get; private set; }

  private void _Resize(int width, int height) {
    this._width = width;
    this._height = height;
    this._mbWidth = (width + 15) >> 4;
    this._mbHeight = (height + 15) >> 4;

    var macroblocks = this._mbWidth * this._mbHeight;
    this._mbType = new int[macroblocks];
    this._cbpLuma = new ushort[macroblocks];
    this._cbpChroma = new byte[macroblocks];
    this._deblockCoefs = new ushort[macroblocks];
    this._intraTypesStride = this._mbWidth * 4 + 4;
    this._intraTypesHistory = new sbyte[this._intraTypesStride * 4 * 2];
  }

  /// <summary>Decodes one picture's slices.</summary>
  /// <param name="data">The picture, its slices back to back.</param>
  /// <param name="sliceOffsets">Where each slice begins; empty for a picture sent as one slice.</param>
  /// <returns>The picture now due for display, or null when none is.</returns>
  internal Rv34Picture? Decode(ReadOnlySpan<byte> data, IReadOnlyList<int> sliceOffsets) {
    if (data.IsEmpty)
      return this.Flush();

    var offsets = sliceOffsets.Count == 0 ? [0] : sliceOffsets;
    var sliceCount = offsets.Count;
    var dataLength = data.Length;
    int Offset(int n) => n < sliceCount ? offsets[n] : dataLength;

    var first = Offset(0);
    if (first < 0 || first > data.Length)
      throw new InvalidDataException($"The first slice of this RealVideo picture is said to begin at byte {first} of {data.Length}.");

    var firstReader = new Rv34BitReader(data[first..]);
    var header = this._ReadSliceHeader(ref firstReader)
      ?? throw new InvalidDataException("The first slice header of this RealVideo picture is malformed.");
    if (header.Start != 0)
      throw new InvalidDataException($"The first slice of this RealVideo picture begins at macroblock {header.Start}, not at the top.");

    // FFmpeg drops a B picture until two references are known: the one before it is what its forward
    // vectors point into.
    var faultyB = header.Type == Rv34PictureType.Bidirectional && this._last == null;

    if (header.Width != this._width || header.Height != this._height) {
      this._Resize(header.Width, header.Height);
      this._last = this._next = null;
    }

    if (faultyB)
      return null;

    this._StartPicture(header);

    var last = false;
    for (var i = 0; i < sliceCount; ++i) {
      var offset = Offset(i);
      var offset1 = Offset(i + 1);
      if (offset < 0 || offset > offset1 || offset1 > data.Length)
        break;

      var size = offset1 - offset;
      var end = this._mbWidth * this._mbHeight;
      if (i + 1 < sliceCount) {
        var offset2 = Offset(i + 2);
        if (offset2 < offset1 || offset2 > data.Length)
          break;

        var next = new Rv34BitReader(data[offset1..]);
        var nextHeader = this._ReadSliceHeader(ref next);
        if (nextHeader == null)
          size = offset2 - offset;
        else
          end = nextHeader.Value.Start;
      }

      try {
        last = this._DecodeSlice(end, data.Slice(offset, size));
      } catch (InvalidDataException) when (
          i == 0 && this._mbX == 0 && this._mbY == 0 && this._pictureType != Rv34PictureType.Intra) {
        // RealNetworks' encoders write a picture that skips every macroblock as a skip run one longer than
        // FFmpeg allows. FFmpeg then counts the whole picture as damaged, and its error concealment, with
        // nothing undamaged to go by, copies the previous reference into a P picture and averages the two
        // references into a B picture, both at zero vectors. Doing the same keeps such streams in step with
        // it; damage anywhere else is refused.
        return this._ConcealWholePicture();
      }

      if (last)
        break;
    }

    if (!last)
      throw new InvalidDataException(
        $"This RealVideo picture's slices end after macroblock row {this._mbY} of {this._mbHeight}.");

    var picture = this._current!;
    if (this._rv30)
      this._Rv30LoopFilter(picture);
    else
      this._Rv40LoopFilter(picture);

    this.LastDecoded = picture;
    this._current = null;
    if (this._pictureType == Rv34PictureType.Bidirectional)
      return picture;

    return this._last;
  }

  private Rv34Picture? _ConcealWholePicture() {
    var picture = this._current!;
    var last = this._last!;
    if (this._pictureType == Rv34PictureType.Bidirectional) {
      var next = this._next!;
      _Average(last.Luma, next.Luma, picture.Luma);
      _Average(last.Cb, next.Cb, picture.Cb);
      _Average(last.Cr, next.Cr, picture.Cr);
    } else {
      last.Luma.CopyTo(picture.Luma, 0);
      last.Cb.CopyTo(picture.Cb, 0);
      last.Cr.CopyTo(picture.Cr, 0);
      // What FFmpeg's concealment leaves for later direct prediction: 16x16 forward, zero vectors.
      Array.Fill(picture.MbType, Rv34MbFlags.Size16x16 | Rv34MbFlags.ForwardMv);
    }

    this.LastDecoded = picture;
    this._current = null;
    return this._pictureType == Rv34PictureType.Bidirectional ? picture : this._last;
  }

  private static void _Average(byte[] a, byte[] b, byte[] target) {
    for (var i = 0; i < target.Length; ++i)
      target[i] = (byte)((a[i] + b[i] + 1) >> 1);
  }

  /// <summary>Hands out the reference picture still held back, as FFmpeg does at the end of a stream.</summary>
  internal Rv34Picture? Flush() {
    var pending = this._next;
    this._next = null;
    return pending;
  }

  private Rv34SliceHeader? _ReadSliceHeader(ref Rv34BitReader reader)
    => this._rv30
      ? Rv34SliceHeader.ReadRv30(ref reader, this._maxRpr, this._privateData, this._originalWidth, this._originalHeight)
      : Rv34SliceHeader.ReadRv40(ref reader, this._width, this._height);

  private void _StartPicture(Rv34SliceHeader header) {
    this._pictureType = header.Type;
    var picture = new Rv34Picture(this._width, this._height) {
      IsBidirectional = header.Type == Rv34PictureType.Bidirectional,
      Pts = header.Pts,
    };

    if (header.Type != Rv34PictureType.Bidirectional) {
      this._last = this._next;
      this._next = picture;
    }

    if (this._last == null && header.Type != Rv34PictureType.Intra) {
      // ff_mpv_alloc_dummy_frames: a predicted picture without a reference predicts from mid-grey.
      this._last = new Rv34Picture(this._width, this._height);
      this._last.Fill(0x80);
    }

    this._current = picture;

    this._curPts = header.Pts;
    if (header.Type != Rv34PictureType.Bidirectional) {
      this._lastPts = this._nextPts;
      this._nextPts = this._curPts;
    } else {
      var refDistance = _PtsDifference(this._nextPts, this._lastPts);
      var dist0 = _PtsDifference(this._curPts, this._lastPts);
      var dist1 = _PtsDifference(this._nextPts, this._curPts);
      if (refDistance == 0) {
        this._mvWeight1 = this._mvWeight2 = this._weight1 = this._weight2 = 8192;
        this._scaledWeight = false;
      } else {
        this._mvWeight1 = (dist0 << 14) / refDistance;
        this._mvWeight2 = (dist1 << 14) / refDistance;
        if (((this._mvWeight1 | this._mvWeight2) & 511) != 0) {
          this._weight1 = this._mvWeight1;
          this._weight2 = this._mvWeight2;
          this._scaledWeight = false;
        } else {
          this._weight1 = this._mvWeight1 >> 9;
          this._weight2 = this._mvWeight2 >> 9;
          this._scaledWeight = true;
        }
      }
    }

    this._mbX = this._mbY = 0;
  }

  private static int _PtsDifference(int a, int b) => (a - b + 8192) & 0x1FFF;

  // ---------------------------------------------------------------- slices

  private bool _DecodeSlice(int end, ReadOnlySpan<byte> data) {
    var reader = new Rv34BitReader(data);
    var header = this._ReadSliceHeader(ref reader)
      ?? throw new InvalidDataException("A slice header of this RealVideo picture is malformed.");

    if (header.Type != this._pictureType)
      throw new InvalidDataException(
        $"A slice of this RealVideo picture states picture type {header.Type} where the picture is {this._pictureType}.");
    if (header.Width != this._width || header.Height != this._height)
      throw new InvalidDataException(
        $"A slice of this RealVideo picture states a size of {header.Width}x{header.Height} where the picture is {this._width}x{this._height}.");

    this._slice = header;
    this._qscale = header.Quant;
    this._mbNumLeft = end - header.Start;
    this._mbSkipRun = 0;

    var mbPosition = this._mbX + this._mbY * this._mbWidth;
    if (header.Start != mbPosition) {
      if (header.Start >= this._mbWidth * this._mbHeight)
        throw new InvalidDataException($"A slice of this RealVideo picture begins at macroblock {header.Start}, past its end.");
      this._mbX = header.Start % this._mbWidth;
      this._mbY = header.Start / this._mbWidth;
    }

    Array.Fill(this._intraTypesHistory, (sbyte)-1);
    this._firstSliceLine = true;
    this._resyncMbX = this._mbX;
    this._resyncMbY = this._mbY;

    var current = this._intraTypesStride * 4;
    while (!this._CheckSliceEnd(ref reader)) {
      var intraTypes = current + this._mbX * 4 + 4;
      var ok = header.Type != Rv34PictureType.Intra
        ? this._DecodeInterMacroblock(ref reader, intraTypes)
        : this._DecodeIntraMacroblock(ref reader, intraTypes);
      if (!ok)
        throw new InvalidDataException(
          $"Macroblock ({this._mbX}, {this._mbY}) of this RealVideo picture is not valid coding.");

      if (++this._mbX == this._mbWidth) {
        this._mbX = 0;
        ++this._mbY;
        Array.Copy(this._intraTypesHistory, current, this._intraTypesHistory, 0, current);
        Array.Fill(this._intraTypesHistory, (sbyte)-1, current, current);
      }

      if (this._mbX == this._resyncMbX)
        this._firstSliceLine = false;
      --this._mbNumLeft;
    }

    return this._mbY == this._mbHeight;
  }

  private bool _CheckSliceEnd(ref Rv34BitReader reader) {
    if (this._mbY >= this._mbHeight)
      return true;
    if (this._mbNumLeft == 0)
      return true;
    if (this._mbSkipRun > 1)
      return false;
    var bits = reader.BitsLeft;
    return bits <= 0 || (bits < 8 && reader.Peek(bits) == 0);
  }

  // ---------------------------------------------------------------- macroblock headers

  private int _MbPosition => this._mbX + this._mbY * this._mbWidth;

  private void _FillAvailability() {
    var cur = this._current!;
    var mbPos = this._MbPosition;
    Array.Clear(this._availCache);
    this._availCache[6] = this._availCache[7] = this._availCache[10] = this._availCache[11] = 1;
    var dist = (this._mbX - this._resyncMbX) + (this._mbY - this._resyncMbY) * this._mbWidth;
    if (this._mbX != 0 && dist != 0)
      this._availCache[5] = this._availCache[9] = cur.MbType[mbPos - 1];
    if (dist >= this._mbWidth)
      this._availCache[2] = this._availCache[3] = cur.MbType[mbPos - this._mbWidth];
    if (this._mbX + 1 < this._mbWidth && dist >= this._mbWidth - 1)
      this._availCache[4] = cur.MbType[mbPos - this._mbWidth + 1];
    if (this._mbX != 0 && dist > this._mbWidth)
      this._availCache[1] = cur.MbType[mbPos - this._mbWidth - 1];
  }

  private int _DecodeCbp(ref Rv34BitReader reader, Rv34VlcSet vlc, int table) {
    ReadOnlySpan<int> masks = [0x100000, 0x010000, 0x110000];
    ReadOnlySpan<int> shifts = [0, 2, 8, 10];

    var code = reader.ReadVlc(vlc.CbpPattern[table]);
    if (code < 0)
      return -1;
    var pattern = code & 0xF;
    code >>= 4;
    var ones = Rv34Tables.CountOnes[pattern];

    var cbp = 0;
    var shift = 0;
    for (var mask = 8; mask != 0; mask >>= 1, ++shift)
      if ((pattern & mask) != 0) {
        var part = reader.ReadVlc(vlc.Cbp[table, ones]);
        if (part < 0)
          return -1;
        cbp |= part << shifts[shift];
      }

    for (var i = 0; i < 4; ++i) {
      var t = (code >> (6 - 2 * i)) & 3;
      if (t == 1)
        cbp |= masks[reader.ReadBit()] << i;
      if (t == 2)
        cbp |= masks[2] << i;
    }

    return cbp;
  }

  private int _DecodeIntraMbHeader(ref Rv34BitReader reader, int intraTypes) {
    var cur = this._current!;
    var mbPos = this._MbPosition;

    this._is16 = reader.ReadBit() != 0;
    if (this._is16) {
      cur.MbType[mbPos] = Rv34MbFlags.Intra16x16;
      this._blockType = MbIntra16x16;
      var t = reader.Read(2);
      this._FillIntraTypes(intraTypes, (sbyte)t);
      this._lumaVlc = 2;
    } else {
      if (!this._rv30)
        reader.ReadBit(); // FFmpeg reports a zero here as "Need DQUANT" and carries on.
      cur.MbType[mbPos] = Rv34MbFlags.Intra4x4;
      this._blockType = MbIntra;
      if (!this._DecodeIntraTypes(ref reader, intraTypes))
        return -1;
      this._lumaVlc = 1;
    }

    this._chromaVlc = 0;
    this._vlcs = Rv34VlcSet.Choose(this._slice.Quant, this._slice.VlcSet, false);
    return this._DecodeCbp(ref reader, this._vlcs, this._is16 ? 1 : 0);
  }

  private void _FillIntraTypes(int at, sbyte value) {
    for (var y = 0; y < 4; ++y)
      this._intraTypesHistory.AsSpan(at + y * this._intraTypesStride, 4).Fill(value);
  }

  private int _DecodeInterMbHeader(ref Rv34BitReader reader, int intraTypes) {
    var cur = this._current!;
    var mbPos = this._MbPosition;

    this._blockType = this._rv30 ? this._Rv30MbInfo(ref reader) : this._Rv40MbInfo(ref reader);
    if (this._blockType < 0)
      return -1;

    cur.MbType[mbPos] = _MbTypeToFlags[this._blockType];
    this._mbType[mbPos] = this._blockType;
    if (this._blockType == MbSkip) {
      if (this._pictureType == Rv34PictureType.Predicted)
        this._mbType[mbPos] = MbP16x16;
      if (this._pictureType == Rv34PictureType.Bidirectional)
        this._mbType[mbPos] = MbBDirect;
    }

    this._is16 = (cur.MbType[mbPos] & Rv34MbFlags.Intra16x16) != 0;
    if (!this._DecodeMotion(ref reader, this._blockType))
      return -1;
    if (this._blockType == MbSkip) {
      this._FillIntraTypes(intraTypes, 0);
      return 0;
    }

    this._chromaVlc = 1;
    this._lumaVlc = 0;

    if (Rv34MbFlags.IsIntra(cur.MbType[mbPos])) {
      if (this._is16) {
        var t = reader.Read(2);
        this._FillIntraTypes(intraTypes, (sbyte)t);
        this._lumaVlc = 2;
      } else {
        if (!this._DecodeIntraTypes(ref reader, intraTypes))
          return -1;
        this._lumaVlc = 1;
      }

      this._chromaVlc = 0;
      this._vlcs = Rv34VlcSet.Choose(this._slice.Quant, this._slice.VlcSet, false);
    } else {
      this._FillIntraTypes(intraTypes, 0);
      this._vlcs = Rv34VlcSet.Choose(this._slice.Quant, this._slice.VlcSet, true);
      if (this._mbType[mbPos] == MbPMix16x16) {
        this._is16 = true;
        this._chromaVlc = 1;
        this._lumaVlc = 2;
        this._vlcs = Rv34VlcSet.Choose(this._slice.Quant, this._slice.VlcSet, false);
      }
    }

    return this._DecodeCbp(ref reader, this._vlcs, this._is16 ? 1 : 0);
  }

  // ---------------------------------------------------------------- coefficients

  private static void _DecodeCoefficient(
    Span<short> dst, int index, int coef, int escape, ref Rv34BitReader reader, Rv34Vlc vlc, int q) {
    if (coef == 0)
      return;

    if (coef == escape) {
      coef = reader.ReadVlc(vlc);
      if (coef < 0)
        throw new InvalidDataException("A RealVideo coefficient escape code is not valid.");
      if (coef > 23) {
        coef -= 23;
        coef = 22 + ((1 << coef) | reader.Read(coef));
      }

      coef += escape;
    }

    if (reader.ReadBit() != 0)
      coef = -coef;
    dst[index] = (short)((coef * q + 8) >> 4);
  }

  private static void _DecodeSubblock(
    Span<short> dst, int at, int flags, bool isBlock2, ref Rv34BitReader reader, Rv34Vlc vlc, int q) {
    _DecodeCoefficient(dst, at + 0, flags >> 6, 3, ref reader, vlc, q);
    if (isBlock2) {
      _DecodeCoefficient(dst, at + 4, (flags >> 4) & 3, 2, ref reader, vlc, q);
      _DecodeCoefficient(dst, at + 1, (flags >> 2) & 3, 2, ref reader, vlc, q);
    } else {
      _DecodeCoefficient(dst, at + 1, (flags >> 4) & 3, 2, ref reader, vlc, q);
      _DecodeCoefficient(dst, at + 4, (flags >> 2) & 3, 2, ref reader, vlc, q);
    }

    _DecodeCoefficient(dst, at + 5, flags & 3, 2, ref reader, vlc, q);
  }

  /// <summary><c>rv34_decode_block</c>: one 4x4 block of coefficients, coded as four 2x2 groups.</summary>
  /// <returns>Whether anything beyond the DC coefficient may be non-zero.</returns>
  internal static bool DecodeBlock(
    Span<short> dst, ref Rv34BitReader reader, Rv34VlcSet vlcs, int fc, int sc, int qDc, int qAc1, int qAc2) {
    var flags = reader.ReadVlc(vlcs.FirstPattern[fc]);
    if (flags < 0)
      throw new InvalidDataException("A RealVideo coefficient pattern code is not valid.");

    var pattern = flags & 7;
    flags >>= 3;

    if ((flags & 0x3F) != 0) {
      _DecodeCoefficient(dst, 0, flags >> 6, 3, ref reader, vlcs.Coefficient, qDc);
      _DecodeCoefficient(dst, 1, (flags >> 4) & 3, 2, ref reader, vlcs.Coefficient, qAc1);
      _DecodeCoefficient(dst, 4, (flags >> 2) & 3, 2, ref reader, vlcs.Coefficient, qAc1);
      _DecodeCoefficient(dst, 5, flags & 3, 2, ref reader, vlcs.Coefficient, qAc2);
    } else {
      _DecodeCoefficient(dst, 0, flags >> 6, 3, ref reader, vlcs.Coefficient, qDc);
      if (pattern == 0)
        return false;
    }

    if ((pattern & 4) != 0) {
      flags = _Pattern(ref reader, vlcs.SecondPattern[sc]);
      _DecodeSubblock(dst, 2, flags, false, ref reader, vlcs.Coefficient, qAc2);
    }

    if ((pattern & 2) != 0) {
      flags = _Pattern(ref reader, vlcs.SecondPattern[sc]);
      _DecodeSubblock(dst, 8, flags, true, ref reader, vlcs.Coefficient, qAc2);
    }

    if ((pattern & 1) != 0) {
      flags = _Pattern(ref reader, vlcs.ThirdPattern[sc]);
      _DecodeSubblock(dst, 10, flags, false, ref reader, vlcs.Coefficient, qAc2);
    }

    return true;
  }

  private static int _Pattern(ref Rv34BitReader reader, Rv34Vlc vlc) {
    var flags = reader.ReadVlc(vlc);
    if (flags < 0)
      throw new InvalidDataException("A RealVideo coefficient pattern code is not valid.");
    return flags;
  }
}
