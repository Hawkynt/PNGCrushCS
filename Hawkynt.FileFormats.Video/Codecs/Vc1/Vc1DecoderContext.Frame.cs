using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Vc1;

internal sealed partial class Vc1DecoderContext {

  /// <summary>Whether the stream is the start-code framed Advanced profile byte stream (FFmpeg's <c>vc1</c> codec id).</summary>
  internal bool StartCodeFramed;

  /// <summary>Whether the per-picture tables exist for the current coded size.</summary>
  private bool _contextInitialized;

  /// <summary>The size the tables were allocated for.</summary>
  private int _initializedWidth, _initializedHeight;

  /// <summary>The coded size the container or entry point states (FFmpeg's <c>avctx->coded_width/height</c>).</summary>
  internal int CodedWidth, CodedHeight;

  /// <summary>One slice or second-field unit of a frame packet.</summary>
  private sealed record Vc1Slice(Vc1GetBits Gb, int MbyStart);

  /// <summary>
  /// Prepares the decoder for a Simple, Main or Complex profile stream whose sequence header is the container's
  /// <c>STRUCT_C</c> (FFmpeg <c>vc1_decode_init</c> for WMV3).
  /// </summary>
  internal void InitializeFromStructC(ReadOnlySpan<byte> sequenceHeader, int width, int height) {
    this.StartCodeFramed = false;
    this.DecodeSequenceHeader(new Vc1GetBits(sequenceHeader));
    this.CodedWidth = width;
    this.CodedHeight = height;
    this._InitCommon();
  }

  /// <summary>
  /// Prepares the decoder for an Advanced profile stream from start-code framed codec private data that holds the
  /// sequence header and entry point (FFmpeg <c>vc1_decode_init</c> for VC-1/WVC1/WMVA).
  /// </summary>
  internal void InitializeFromExtradata(ReadOnlySpan<byte> extradata) {
    this.StartCodeFramed = true;
    this.DecodeExtradata(extradata);
    if (!this.SequenceInitialized || !this.EntryPointInitialized)
      throw new InvalidDataException("The VC-1 codec private data lacks a sequence header or an entry point.");
    this.CodedWidth = this.EntryPointWidth;
    this.CodedHeight = this.EntryPointHeight;
    this._InitCommon();
  }

  /// <summary>
  /// Prepares the decoder for an Advanced profile elementary stream whose sequence header and entry point arrive
  /// in the packets themselves.
  /// </summary>
  internal void InitializeInBand() {
    this.StartCodeFramed = true;
    this._InitCommon();
  }

  private void _InitCommon() {
    this.Pq = -1;
    this.Mvrange = 0;
    this.CurrLuty = this.NextLuty;
    this.CurrLutuv = this.NextLutuv;
  }

  /// <summary>
  /// The largest width or height decoded: the most the Advanced profile's 12-bit coded size fields state
  /// (<c>(n + 1) * 2</c>). It holds the three pictures and the tables of the largest picture under 512 MiB.
  /// </summary>
  internal const int MaximumDimension = 8192;

  /// <summary>
  /// Allocates the tables for the current coded size (FFmpeg <c>ff_vc1_decode_init</c> and the size-dependent
  /// part of <c>vc1_decode_init</c>).
  /// </summary>
  private void _InitializeContext() {
    if (this.CodedWidth is < 1 or > MaximumDimension || this.CodedHeight is < 1 or > MaximumDimension)
      throw new InvalidDataException($"The VC-1 stream states a coded size of {this.CodedWidth}x{this.CodedHeight}.");

    this.Width = this.CodedWidth;
    this.Height = this.CodedHeight;
    this.AllocateTables((this.CodedWidth + 15) >> 4, (this.CodedHeight + 15) >> 4);

    if (this.Profile == ProfileAdvanced || this.ResFasttx != 0) {
      for (var i = 0; i < 64; ++i) {
        for (var table = 0; table < 4; ++table)
          this.Zz8X8[table][i] = _Transpose(Vc1Data.Wmv1Scantable[table][i]);
        this.Zzi8X8[i] = _Transpose(Vc1Data.AdvInterlaced8x8Zz[i]);
      }
      this.LeftBlkSh = 0;
      this.TopBlkSh = 3;
      this.UseVc1Transform = true;
    } else {
      for (var table = 0; table < 4; ++table)
        Vc1Data.Wmv1Scantable[table].AsSpan().CopyTo(this.Zz8X8[table]);
      this.LeftBlkSh = 3;
      this.TopBlkSh = 0;
      this.UseVc1Transform = false;
    }

    this.LowDelay = this.MaxBFrames == 0;
    if (this.Profile == ProfileAdvanced) {
      if (this.CodedWidth <= 1 || this.CodedHeight <= 1)
        throw new InvalidDataException("The VC-1 entry point states a coded size of one sample.");
      this.HEdgePos = this.CodedWidth;
      this.VEdgePos = this.CodedHeight;
    }

    this.LastPic = null;
    this.NextPic = null;
    this.CurPic = null;
    this._initializedWidth = this.CodedWidth;
    this._initializedHeight = this.CodedHeight;
    this._contextInitialized = true;
  }

  private static byte _Transpose(int x) => (byte)((x >> 3) | ((x & 7) << 3));

  /// <summary>
  /// Decodes one packet (FFmpeg <c>vc1_decode_frame</c>) and returns the picture due for output, if any. An empty
  /// packet releases the delayed anchor picture at the end of the stream.
  /// </summary>
  internal Vc1Picture? DecodeFrame(ReadOnlySpan<byte> packet) {
    this.SecondField = 0;

    if (packet.Length >= 4 && Vc1StartCodes.ReadMarker(packet, packet.Length - 4) == Vc1CodeEndOfSeq)
      packet = packet[..^4];

    if (packet.Length == 0) {
      if (!this.LowDelay && this.NextPic != null) {
        var last = this.NextPic;
        this.NextPic = null;
        return last;
      }
      return null;
    }

    List<Vc1Slice> slices = [];
    var nSlices1 = -1;
    var hasSecondField = false;
    Vc1GetBits frameGb;

    if (this.StartCodeFramed) {
      byte[]? frameData = null;
      var headersOnly = false;
      if (Vc1StartCodes.IsMarker(Vc1StartCodes.ReadMarker(packet, 0))) {
        int next;
        for (var start = 0; start < packet.Length; start = next) {
          next = Vc1StartCodes.FindNextMarker(packet, start + 4);
          var size = next - start - 4;
          if (size <= 0)
            continue;
          var unit = packet.Slice(start + 4, size);
          switch (Vc1StartCodes.ReadMarker(packet, start)) {
            case Vc1CodeFrame:
              frameData = Vc1StartCodes.Unescape(unit);
              break;
            case Vc1CodeField:
              hasSecondField = true;
              slices.Add(new(new(Vc1StartCodes.Unescape(unit)), (this.CodedHeight + 31) >> 5));
              nSlices1 = slices.Count - 2;
              break;
            case Vc1CodeEntryPoint: {
              headersOnly = true;
              this.DecodeEntryPoint(new(Vc1StartCodes.Unescape(unit)));
              this.CodedWidth = this.EntryPointWidth;
              this.CodedHeight = this.EntryPointHeight;
              break;
            }
            case Vc1CodeSeqHdr: {
              // FFmpeg's decoder gets in-band sequence headers from its parser; this reads them here.
              headersOnly = true;
              this.DecodeSequenceHeader(new(Vc1StartCodes.Unescape(unit)));
              break;
            }
            case Vc1CodeSlice: {
              var gb = new Vc1GetBits(Vc1StartCodes.Unescape(unit));
              var mbyStart = gb.GetBits(9);
              slices.Add(new(gb, mbyStart));
              break;
            }
          }
        }
      } else if (this.Interlace != 0 && (packet[0] & 0xC0) == 0xC0) {
        // A WVC1 interlaced frame in a container: the two fields are divided by a field marker.
        var divider = Vc1StartCodes.FindNextMarker(packet, 0);
        if (divider == packet.Length || Vc1StartCodes.ReadMarker(packet, divider) != Vc1CodeField)
          throw new InvalidDataException("A WVC1 interlaced field pair lacks the field start code between its fields.");
        hasSecondField = true;
        slices.Add(new(new(Vc1StartCodes.Unescape(packet[(divider + 4)..])), (((this.CodedHeight + 15) >> 4) + 1) >> 1));
        nSlices1 = slices.Count - 2;
        frameData = Vc1StartCodes.Unescape(packet[..divider]);
      } else
        frameData = Vc1StartCodes.Unescape(packet);

      if (frameData == null && headersOnly)
        return null;
      if (frameData == null)
        throw new InvalidDataException("The VC-1 packet holds no frame start code.");
      frameGb = new(frameData);
    } else
      frameGb = new(packet);

    this.Gb = frameGb;

    if (this._contextInitialized && (this._initializedWidth != this.CodedWidth || this._initializedHeight != this.CodedHeight))
      this._contextInitialized = false;
    if (!this._contextInitialized)
      this._InitializeContext();

    this.PicHeaderFlag = 0;
    this.FirstPicHeaderFlag = 1;
    if (this.Profile < ProfileAdvanced)
      this.ParseFrameHeader(this.Gb);
    else
      this.ParseFrameHeaderAdv(this.Gb);
    this.FirstPicHeaderFlag = 0;

    if ((this.MbHeight >> this.FieldMode) == 0)
      throw new InvalidDataException("The VC-1 picture is too short for one macroblock row.");

    // B pictures without the anchors they need are skipped, as FFmpeg skips them.
    if (this.LastPic == null && this.PictType == PictureTypeB)
      return null;

    this._FrameStart();

    var current = this.CurPic!;
    current.FieldPicture = this.FieldMode != 0;
    current.Interlaced = this.Fcm != FcmProgressive;
    current.TopFieldFirst = this.Tff != 0;
    this.LastInterlaced = this.LastPic is { Interlaced: true } ? 1 : 0;
    this.NextInterlaced = this.NextPic is { Interlaced: true } ? 1 : 0;

    this._DecodeSlices(slices, nSlices1, hasSecondField);

    if (this.PictType == PictureTypeB || this.LowDelay)
      return current;
    return this.LastPic;
  }

  /// <summary>Allocates the current picture and moves the anchors on (FFmpeg <c>ff_mpv_frame_start</c>).</summary>
  private void _FrameStart() {
    var current = this.AllocatePicture();
    current.PictType = this.PictType;
    this.CurPic = current;

    if (this.PictType != PictureTypeB) {
      this.LastPic = this.NextPic;
      this.NextPic = current;
    }

    // Stand-in references painted mid-grey, as FFmpeg's alloc_dummy_frame does.
    if (this.LastPic == null && this.PictType != PictureTypeI) {
      this.LastPic = this.AllocatePicture();
      this.LastPic.Fill(0x80, 0x80);
    }
    if (this.NextPic == null && this.PictType == PictureTypeB) {
      this.NextPic = this.AllocatePicture();
      this.NextPic.Fill(0x80, 0x80);
    }

    this.Linesize = current.Linesize[0];
    this.UvLinesize = current.Linesize[1];
  }

  /// <summary>Decodes the macroblock rows of the frame, its slices and its second field (the slice loop of <c>vc1_decode_frame</c>).</summary>
  private void _DecodeSlices(List<Vc1Slice> slices, int nSlices1, bool hasSecondField) {
    var nSlices = slices.Count;
    this.EndMbX = this.MbWidth;
    if (this.FieldMode != 0) {
      this.Linesize <<= 1;
      this.UvLinesize <<= 1;
    }

    var mbHeight = this.MbHeight >> this.FieldMode;
    if (mbHeight <= 0)
      throw new InvalidDataException("The VC-1 picture is too short for one macroblock row.");
    if (this.FieldMode != 0 && !hasSecondField)
      throw new InvalidDataException("A VC-1 field picture lacks its second field.");

    for (var i = 0; i <= nSlices; ++i) {
      if (i > 0 && slices[i - 1].MbyStart >= mbHeight) {
        if (this.FieldMode <= 0)
          throw new InvalidDataException($"A VC-1 slice starts at macroblock row {slices[i - 1].MbyStart}, beyond the picture's {mbHeight}.");
        this.SecondField = 1;
        if ((this.MbHeight & 1) != 0)
          throw new InvalidDataException("A VC-1 field picture has an odd number of macroblock rows.");
        this.BlocksOff = this.B8Stride * (this.MbHeight & ~1);
        this.MbOff = (this.MbStride * this.MbHeight) >> 1;
      } else {
        this.SecondField = 0;
        this.BlocksOff = 0;
        this.MbOff = 0;
      }

      if (i > 0) {
        this.PicHeaderFlag = 0;
        if (this.FieldMode != 0 && i == nSlices1 + 2)
          this.ParseFrameHeaderAdv(this.Gb);
        else if (this.Gb.GetBits1() != 0) {
          this.PicHeaderFlag = 1;
          this.ParseFrameHeaderAdv(this.Gb);
        }
      }

      this.StartMbY = i == 0 ? 0 : Math.Max(0, slices[i - 1].MbyStart % mbHeight);
      if (this.FieldMode == 0 || this.SecondField != 0)
        this.EndMbY = i == nSlices ? mbHeight : Math.Min(mbHeight, slices[i].MbyStart % mbHeight);
      else {
        if (i >= nSlices)
          throw new InvalidDataException("The first VC-1 field has more slices than the packet holds.");
        this.EndMbY = i == nSlices1 + 1 ? mbHeight : Math.Min(mbHeight, slices[i].MbyStart % mbHeight);
      }

      if (this.EndMbY <= this.StartMbY)
        throw new InvalidDataException($"A VC-1 slice covers macroblock rows {this.StartMbY} to {this.EndMbY}.");
      if (((this.PictType == PictureTypeP && this.PFrameSkipped == 0) || (this.PictType == PictureTypeB && this.BiType == 0))
          && this.CbpcyVlc == null)
        throw new InvalidDataException("A VC-1 predicted picture has no coded block pattern table.");

      this.DecodeBlocks();
      if (i != nSlices)
        this.Gb = slices[i].Gb;
    }

    if (this.FieldMode != 0) {
      this.SecondField = 0;
      this.Linesize >>= 1;
      this.UvLinesize >>= 1;
      if (this.PictType != PictureTypeBi && this.PictType != PictureTypeB)
        (this.MvFNext, this.MvF) = (this.MvF, this.MvFNext);
    }
  }
}
