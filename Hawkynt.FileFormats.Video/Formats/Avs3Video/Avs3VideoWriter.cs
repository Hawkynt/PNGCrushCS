using System.Collections.Generic;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avs3Video;

/// <summary>Writes coded AVS3-P2 (IEEE 1857.10) video packets as an elementary stream (<c>.avs3</c>).</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class Avs3VideoWriter : IVideoContainerWriter<Avs3VideoWriter> {

  private readonly ElementaryStreamMuxer _muxer;

  private Avs3VideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "AVS3-P2 (IEEE 1857.10) elementary stream",
      static stream => stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("avs3"))
        || string.Equals(stream.CodecId, "avs3", System.StringComparison.OrdinalIgnoreCase));

  public static string PrimaryExtension => ".avs3";
  public static string[] FileExtensions => [".avs3"];

  public static Avs3VideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) => this._muxer.WritePacket(packet);
  public byte[] Finish() => this._muxer.Finish();
}
