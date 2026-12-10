using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Mpeg4;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Mpeg4Video;

/// <summary>Writes MPEG-4 Part 2 Visual coded pictures as a raw elementary stream.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Mpeg4VideoWriter : IVideoContainerWriter<Mpeg4VideoWriter> {

  private static readonly CodecTag[] _ACCEPTED_CODECS = [
    CodecTag.FromCharacters("mp4v"),
    CodecTag.FromCharacters("MP4V"),
    CodecTag.FromCharacters("XVID"),
    CodecTag.FromCharacters("DIVX"),
    CodecTag.FromCharacters("DX50"),
    CodecTag.FromCharacters("FMP4"),
    CodecTag.FromCharacters("M4S2"),
    CodecTag.FromCharacters("MP4S"),
  ];

  private static readonly byte[] _VOS_VO_PREFIX = [
    0x00, 0x00, 0x01, 0xB0, 0xF5, // Visual Object Sequence Start (Advanced Simple Profile @ Level 5)
    0x00, 0x00, 0x01, 0xB5, 0x09, // Visual Object Start (video_id)
    0x00, 0x00, 0x01, 0x00,       // Video Object 0 Start
  ];

  private static readonly byte[] _VO_PREFIX = [0x00, 0x00, 0x01, 0x00];

  private readonly ElementaryStreamMuxer _muxer;
  private readonly ReadOnlyMemory<byte> _outOfBandHeaders;
  private bool _wroteHeaders;

  private Mpeg4VideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    this._muxer = new(streams, metadata, "MPEG-4 Part 2 elementary stream", _AcceptsStream);
    this._outOfBandHeaders = Mpeg4DecoderConfiguration.HeadersIn(streams[0].CodecPrivateData);
  }

  public static string PrimaryExtension => ".m4v";
  public static string[] FileExtensions => [".m4v", ".cmp", ".xvid", ".mpg4"];

  public static Mpeg4VideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    var span = packet.Data.Span;
    if (!Mpeg4VideoReader.IsValidPacketStart(span))
      throw new InvalidDataException("Each raw MPEG-4 Part 2 packet must begin with an ISO/IEC 14496-2 start code (00 00 01).");

    if (!this._wroteHeaders && !this._outOfBandHeaders.IsEmpty && !_StartsWithConfigHeader(span)) {
      var prefix = _StartsWithVol(this._outOfBandHeaders.Span) ? _VOS_VO_PREFIX : [];
      var combined = new byte[prefix.Length + this._outOfBandHeaders.Length + span.Length];
      prefix.CopyTo(combined, 0);
      this._outOfBandHeaders.Span.CopyTo(combined.AsSpan(prefix.Length));
      span.CopyTo(combined.AsSpan(prefix.Length + this._outOfBandHeaders.Length));
      this._wroteHeaders = true;
      this._muxer.WritePacket(packet with { Data = combined });
      return;
    }

    // Bare VOL packets (00 00 01 2x without preceding VOS/VO) need a VO start code (and VOS+VisualObject
    // on the first packet) so ISO/IEC 14496-2 parsers and FFmpeg's m4v probe recognise the raw stream.
    if (_StartsWithVol(span)) {
      var prefix = this._wroteHeaders ? _VO_PREFIX : _VOS_VO_PREFIX;
      var combined = new byte[prefix.Length + span.Length];
      prefix.CopyTo(combined, 0);
      span.CopyTo(combined.AsSpan(prefix.Length));
      this._wroteHeaders = true;
      this._muxer.WritePacket(packet with { Data = combined });
      return;
    }

    this._wroteHeaders = true;
    this._muxer.WritePacket(packet);
  }

  public byte[] Finish() => this._muxer.Finish();

  private static bool _StartsWithVol(ReadOnlySpan<byte> span)
    => span.Length >= 4
      && span[0] == 0x00 && span[1] == 0x00 && span[2] == 0x01
      && span[3] is >= Mpeg4StartCode.FirstVideoObjectLayer and <= Mpeg4StartCode.LastVideoObjectLayer;

  private static bool _AcceptsStream(MediaStreamInfo stream) {
    foreach (var tag in _ACCEPTED_CODECS)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;

    return stream.CodecId is "V_MPEG4/ISO/ASP" or "V_MPEG4/ISO/SP" or "V_MPEG4/ISO/AP" or "m4v";
  }

  private static bool _StartsWithConfigHeader(ReadOnlySpan<byte> span)
    => span.Length >= 4
      && span[0] == 0x00 && span[1] == 0x00 && span[2] == 0x01
      && (span[3] is Mpeg4StartCode.VisualObjectSequence or Mpeg4StartCode.VisualObject
        or <= Mpeg4StartCode.LastVideoObjectLayer);
}
