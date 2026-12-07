using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.DnxHdVideo;

/// <summary>Writes complete SMPTE ST 2019-1 (DNxHD / DNxHR) coded frames as a raw elementary stream.</summary>
public sealed class DnxHdVideoWriter : IVideoContainerWriter<DnxHdVideoWriter> {

  private static readonly CodecTag[] _ACCEPTED_CODECS = [
    CodecTag.FromCharacters("AVdn"),
    CodecTag.FromCharacters("AVdh"),
    CodecTag.FromCharacters("AVd1"),
  ];

  private readonly ElementaryStreamMuxer _muxer;

  private DnxHdVideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "DNxHD/DNxHR elementary stream", _AcceptsStream);

  public static string PrimaryExtension => ".dnxhd";
  public static string[] FileExtensions => [".dnxhd", ".dnxhr", ".vc3"];

  public static DnxHdVideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (!DnxHdVideoReader.LooksLikeVc3Stream(packet.Data.Span))
      throw new InvalidDataException("Each raw DNxHD/DNxHR packet must begin with a valid SMPTE ST 2019-1 coding unit header.");

    this._muxer.WritePacket(packet);
  }

  public byte[] Finish() => this._muxer.Finish();

  private static bool _AcceptsStream(MediaStreamInfo stream) {
    foreach (var tag in _ACCEPTED_CODECS)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;

    return stream.CodecId is "dnxhd" or "V_DNXHD" or "V_MS/VFW/FOURCC/AVdn";
  }
}
