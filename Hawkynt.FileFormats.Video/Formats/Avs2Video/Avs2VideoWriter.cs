using System.Collections.Generic;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avs2Video;

/// <summary>Writes coded AVS2-P2 (IEEE 1857.4) video packets as an elementary stream (<c>.avs2</c>).</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class Avs2VideoWriter : IVideoContainerWriter<Avs2VideoWriter> {

  private readonly ElementaryStreamMuxer _muxer;

  private Avs2VideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "AVS2-P2 (IEEE 1857.4) elementary stream",
      static stream => stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("avs2"))
        || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("AVS+"))
        || string.Equals(stream.CodecId, "avs2", System.StringComparison.OrdinalIgnoreCase));

  public static string PrimaryExtension => ".avs2";
  public static string[] FileExtensions => [".avs2", ".avs"];

  public static Avs2VideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) => this._muxer.WritePacket(packet);
  public byte[] Finish() => this._muxer.Finish();
}
