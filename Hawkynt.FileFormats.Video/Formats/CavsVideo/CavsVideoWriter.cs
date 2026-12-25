using System.Collections.Generic;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.CavsVideo;

/// <summary>Writes coded Chinese AVS1-P2 video packets as an elementary stream (<c>.cavs</c>).</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class CavsVideoWriter : IVideoContainerWriter<CavsVideoWriter> {

  private readonly ElementaryStreamMuxer _muxer;

  private CavsVideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "Chinese AVS1-P2 (CAVS) elementary stream",
      static stream => stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("cavs"))
        || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("AVS1"))
        || string.Equals(stream.CodecId, "cavs", System.StringComparison.OrdinalIgnoreCase));

  public static string PrimaryExtension => ".cavs";
  public static string[] FileExtensions => [".cavs"];

  public static CavsVideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) => this._muxer.WritePacket(packet);
  public byte[] Finish() => this._muxer.Finish();
}
