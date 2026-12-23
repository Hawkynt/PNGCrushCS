using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.H264;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes progressive 8-bit 4:2:0 H.264 / AVC pictures.</summary>
/// <remarks>
/// The decoder reconstructs CAVLC and CABAC I/P/B slices, including High-profile 8x8 transforms/scaling lists,
/// long-term references, explicit weighted P/B prediction, implicit weighted B prediction and direct
/// B prediction. Completed pictures stay in native YUV420 and are reordered by picture order count before delivery.
/// </remarks>
public sealed class H264VideoDecoder : IVideoCodecDecoder<H264VideoDecoder> {
  private static readonly CodecTag[] _Tags = [
    CodecTag.FromCharacters("avc1"),
    CodecTag.FromCharacters("avc3"),
    CodecTag.FromCharacters("H264"),
    CodecTag.FromCharacters("X264"),
    CodecTag.FromCharacters("DAVC"),
    CodecTag.FromCharacters("VSSH"),
  ];

  private static readonly string[] _CodecIds = ["V_MPEG4/ISO/AVC"];

  private readonly H264StreamDecoder _stream = new();
  private readonly H264DecoderConfiguration? _configuration;

  private H264VideoDecoder(H264DecoderConfiguration? configuration) {
    this._configuration = configuration;
    foreach (var set in configuration?.SequenceParameterSets ?? [])
      this._stream.AcceptParameterSet(set);
    foreach (var set in configuration?.PictureParameterSets ?? [])
      this._stream.AcceptParameterSet(set);
  }

  public static string CodecName => "H.264/AVC (ITU-T H.264 | ISO/IEC 14496-10)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      return false;
    foreach (var tag in _Tags)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;
    foreach (var id in _CodecIds)
      if (string.Equals(stream.CodecId, id, StringComparison.OrdinalIgnoreCase))
        return true;
    return false;
  }

  public static H264VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(H264DecoderConfiguration.TryParse(stream.CodecPrivateData));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    this._stream.DecodeAccessUnit(this._Split(packet.Data));
    return this._stream.TryTakeFrame(out frame);
  }

  public IEnumerable<RawImage> Flush() {
    this._stream.Flush();
    while (this._stream.TryTakeFrame(out var frame))
      yield return frame;
  }

  private IEnumerable<H264NalUnit> _Split(ReadOnlyMemory<byte> data) {
    if (this._configuration != null)
      return H264NalReader.SplitLengthPrefixed(data, this._configuration.LengthSize);
    if (data.Length > 0 && !H264NalReader.LooksLikeAnnexB(data.Span))
      throw new InvalidDataException(
        "This H.264 packet is not Annex B and no AVCDecoderConfigurationRecord supplied a length-prefix size.");
    return H264NalReader.SplitAnnexB(data);
  }
}
