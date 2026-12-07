using System;
using System.Collections.Generic;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.EvcVideo;

/// <summary>Writes coded MPEG-5 EVC Annex B access-unit packets as an elementary stream (<c>.evc</c>).</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class EvcVideoWriter : IVideoContainerWriter<EvcVideoWriter> {

  private readonly ElementaryStreamMuxer _muxer;

  private EvcVideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "MPEG-5 EVC Annex B elementary stream",
      static stream => stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("evc1"))
        || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("evc "))
        || string.Equals(stream.CodecId, "evc", StringComparison.OrdinalIgnoreCase));

  public static string PrimaryExtension => ".evc";
  public static string[] FileExtensions => [".evc"];

  public static EvcVideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) => this._muxer.WritePacket(packet);
  public byte[] Finish() => this._muxer.Finish();
}
