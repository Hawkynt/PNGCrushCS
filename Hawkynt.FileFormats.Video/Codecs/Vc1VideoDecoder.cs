using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Vc1;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes VC-1 (SMPTE 421M) and Windows Media Video 9: Simple, Main and Advanced profile, progressive and
/// interlaced (frame and field pictures), I, P, B, BI and skipped pictures, with every macroblock tool of the
/// standard, plus the pre-standard WMV3 Complex profile as far as FFmpeg decodes it.
/// </summary>
/// <remarks>
/// The bitstream decoder is a conversion of FFmpeg's VC-1 decoder (see <see cref="Vc1DecoderContext"/>) and is
/// bit-exact with it; pictures are handed out as the decoder's own 8-bit 4:2:0 planes. Advanced profile streams
/// take their sequence header and entry point either from the container's codec private data (ASF, Matroska,
/// MPEG-TS) or in band, from the start-code framed elementary stream. Simple and Main profile take their
/// sequence header (<c>STRUCT_C</c>) from the container only.
/// <para/>
/// Where SMPTE 421M asks for something FFmpeg leaves out, the standard is followed and the difference documented:
/// pan-scan windows are read (FFmpeg does not consume them), and range mapping (RANGE_MAPY / RANGE_MAPUV) is applied
/// to the output pictures (FFmpeg ignores it). Pictures coded at reduced resolution (MULTIRES with RESPIC other than
/// full size) and Windows Media Image sprites are refused by name, as FFmpeg's <c>vc1</c> decoder does not decode them either.
/// </remarks>
public sealed class Vc1VideoDecoder : IVideoCodecDecoder<Vc1VideoDecoder> {

  private static readonly CodecTag[] _Tags = [
    CodecTag.FromCharacters("WMV3"),
    CodecTag.FromCharacters("WMV9"),
  ];

  private static readonly CodecTag[] _AdvancedTags = [
    CodecTag.FromCharacters("WVC1"),
    CodecTag.FromCharacters("WMVA"),
    CodecTag.FromCharacters("VC-1"),
  ];

  private readonly Vc1DecoderContext _context;
  private readonly int _containerWidth;
  private readonly int _containerHeight;
  private readonly Queue<RawImage> _ready = [];

  private Vc1VideoDecoder(Vc1DecoderContext context, int width, int height) {
    this._context = context;
    this._containerWidth = width;
    this._containerHeight = height;
  }

  public static string CodecName => "VC-1 / Windows Media Video 9 (SMPTE 421M)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      return false;

    return _Matches(stream.Codec, _Tags) || _Matches(stream.Codec, _AdvancedTags)
           || stream.CodecId is "V_MS/VFW/FOURCC/WMV3" or "V_VC1";
  }

  public static Vc1VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    var context = new Vc1DecoderContext();
    if (_Matches(stream.Codec, _AdvancedTags) || stream.CodecId == "V_VC1") {
      var extradata = _SequenceHeaderBytes(stream.CodecPrivateData.Span);
      try {
        if (_HasStartCode(extradata))
          context.InitializeFromExtradata(extradata);
        else
          context.InitializeInBand();
      } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
        throw new NotSupportedException($"Stream {stream.Index} is VC-1 Advanced profile, but its codec private data is not usable: {e.Message}", e);
      }
      return new(context, stream.Width, stream.Height);
    }

    if (stream.Width <= 0 || stream.Height <= 0)
      throw new NotSupportedException(
        $"Stream {stream.Index} states a size of {stream.Width}x{stream.Height}. Simple and Main profile VC-1 carries no "
        + "picture size in the bitstream, so the container's is the only one there is.");
    if (stream.Width > Vc1DecoderContext.MaximumDimension || stream.Height > Vc1DecoderContext.MaximumDimension)
      throw new NotSupportedException($"Stream {stream.Index} states a size of {stream.Width}x{stream.Height}, beyond what VC-1 codes.");

    var structC = _SequenceHeaderBytes(stream.CodecPrivateData.Span);
    if (structC.Length < 4)
      throw new NotSupportedException(
        $"Stream {stream.Index} is coded as '{stream.Codec}', but its codec private data holds no sequence header. "
        + "Windows Media Video states that header only in the container, so a stream without one cannot be decoded.");

    if (structC[0] >> 6 == Vc1DecoderContext.ProfileAdvanced)
      throw new NotSupportedException(
        $"Stream {stream.Index} is coded as '{stream.Codec}' but its sequence header states the Advanced profile, which is carried as WVC1 with start codes.");

    try {
      context.InitializeFromStructC(structC, stream.Width, stream.Height);
    } catch (InvalidDataException e) {
      throw new NotSupportedException(
        $"Stream {stream.Index} is coded as '{stream.Codec}', but its codec private data is not a usable sequence header: {e.Message}", e);
    }

    if (context.Profile == Vc1DecoderContext.ProfileAdvanced)
      throw new NotSupportedException(
        $"Stream {stream.Index} is coded as '{stream.Codec}' but its sequence header states the Advanced profile, which is carried as WVC1 with start codes.");
    return new(context, stream.Width, stream.Height);
  }

  private static bool _HasStartCode(ReadOnlySpan<byte> data) {
    for (var i = 0; i + 3 < data.Length; ++i)
      if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 && data[i + 3] is 0x0E or 0x0F)
        return true;
    return false;
  }

  private const int _BITMAP_INFO_HEADER_SIZE = 40;

  private static ReadOnlySpan<byte> _SequenceHeaderBytes(ReadOnlySpan<byte> privateData) {
    if (privateData.Length < _BITMAP_INFO_HEADER_SIZE)
      return privateData;

    var declared = BinaryPrimitives.ReadUInt32LittleEndian(privateData);
    return declared is >= _BITMAP_INFO_HEADER_SIZE and <= 0xFFFF
      ? privateData[_BITMAP_INFO_HEADER_SIZE..]
      : privateData;
  }

  private static bool _Matches(CodecTag codec, CodecTag[] tags) {
    foreach (var tag in tags)
      if (codec.EqualsIgnoringCase(tag))
        return true;
    return false;
  }

  /// <summary>Consumes one coded picture and returns the next picture that is due for display, if one is ready.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    // A Simple or Main profile packet of one byte or none is a skipped picture (ST 421 7.1.1.4). FFmpeg fails to
    // parse it as a header and shows nothing for it; so does this decoder, without failing the stream.
    var skipped = data.Length <= 1 && this._context.Profile < Vc1DecoderContext.ProfileAdvanced;
    if (data.Length != 0 && !skipped) {
      var picture = this._context.DecodeFrame(data);
      if (this._context.Respic != 0 && this._context.Multires != 0)
        throw new NotSupportedException(
          "The picture is coded at reduced resolution (MULTIRES with RESPIC), whose upsampling FFmpeg's decoder does not implement either.");
      if (picture != null)
        this._Enqueue(picture);
    }

    return this._TakeReady(out frame);
  }

  /// <summary>Releases the delayed anchor picture after the final packet.</summary>
  public IEnumerable<RawImage> Flush() {
    var last = this._context.DecodeFrame([]);
    if (last != null)
      this._Enqueue(last);
    while (this._ready.Count != 0)
      yield return this._ready.Dequeue();
  }

  private void _Enqueue(Vc1Picture picture) {
    var width = this._context.Profile == Vc1DecoderContext.ProfileAdvanced ? this._context.CodedWidth : this._containerWidth;
    var height = this._context.Profile == Vc1DecoderContext.ProfileAdvanced ? this._context.CodedHeight : this._containerHeight;
    var y = picture.Data[0];
    var u = picture.Data[1];
    var v = picture.Data[2];

    if (this._context.RangeMapyFlag != 0 || this._context.RangeMapuvFlag != 0) {
      // SMPTE 421M 6.2.15.1 / 6.2.16.1: applied to the output only, after every other stage.
      y = (byte[])y.Clone();
      u = (byte[])u.Clone();
      v = (byte[])v.Clone();
      if (this._context.RangeMapyFlag != 0)
        _RangeMap(y, this._context.RangeMapy);
      if (this._context.RangeMapuvFlag != 0) {
        _RangeMap(u, this._context.RangeMapuv);
        _RangeMap(v, this._context.RangeMapuv);
      }
    }

    this._ready.Enqueue(RawImageFactory.FromYuv420P8(width, height, y, picture.Linesize[0], u, v, picture.Linesize[1]));
  }

  private static void _RangeMap(byte[] plane, int map) {
    for (var i = 0; i < plane.Length; ++i) {
      var value = ((((plane[i] - 128) * (map + 9)) + 4) >> 3) + 128;
      plane[i] = (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
    }
  }

  private bool _TakeReady(out RawImage frame) {
    if (this._ready.Count == 0) {
      frame = null!;
      return false;
    }

    frame = this._ready.Dequeue();
    return true;
  }
}
