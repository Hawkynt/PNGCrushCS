using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.VvcVideo;

/// <summary>Writes ITU-T H.266/VVC Annex B access units as a raw elementary byte stream.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class VvcVideoWriter : IVideoContainerWriter<VvcVideoWriter> {

  private static readonly CodecTag[] _ACCEPTED_CODECS = [
    CodecTag.FromCharacters("vvc1"),
    CodecTag.FromCharacters("vvi1"),
  ];

  private readonly ElementaryStreamMuxer _muxer;

  private VvcVideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "H.266/VVC Annex B byte stream", _AcceptsStream);

  public static string PrimaryExtension => ".vvc";
  public static string[] FileExtensions => [".vvc", ".266", ".h266"];

  public static VvcVideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (!VvcVideoReader.IsValidPacketStart(packet.Data.Span))
      throw new InvalidDataException("Each raw H.266/VVC packet must begin with an Annex B start code and a valid 2-byte VVC NAL unit header.");

    this._muxer.WritePacket(packet);
  }

  public byte[] Finish() => this._muxer.Finish();

  private static bool _AcceptsStream(MediaStreamInfo stream) {
    foreach (var tag in _ACCEPTED_CODECS)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;

    return stream.CodecId is "vvc" or "V_VVC" or "H.266";
  }
}
