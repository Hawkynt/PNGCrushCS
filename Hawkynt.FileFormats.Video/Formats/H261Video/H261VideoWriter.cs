using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.H261Video;

/// <summary>Writes complete ITU-T H.261 coded pictures as a raw elementary stream.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class H261VideoWriter : IVideoContainerWriter<H261VideoWriter> {

  private readonly ElementaryStreamMuxer _muxer;

  private H261VideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "H.261 elementary stream",
      static stream => stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("H261")));

  public static string PrimaryExtension => ".h261";
  public static string[] FileExtensions => [".h261"];

  public static H261VideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (!H261VideoContainer.IsPictureStart(packet.Data.Span))
      throw new InvalidDataException("Each raw H.261 packet must begin with its 20-bit picture start code (0x00010), whole or cut where a raw-stream parser cuts it.");

    this._muxer.WritePacket(packet);
  }

  public byte[] Finish() => this._muxer.Finish();
}
