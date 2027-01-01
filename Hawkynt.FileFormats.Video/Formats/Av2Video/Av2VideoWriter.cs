using System;
using System.Collections.Generic;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Av2Video;

/// <summary>Writes the temporal units of an AV2 stream one after the other, each with its delimiter.</summary>
public sealed class Av2VideoWriter : IVideoContainerWriter<Av2VideoWriter> {

  private static readonly byte[] _DELIMITER = [0x01, 0x08];

  private readonly ElementaryStreamMuxer _muxer;

  private Av2VideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "AV2 stream", static stream => stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("av02")) || stream.CodecId is "V_AV2" or "av2");

  public static string PrimaryExtension => ".av2";
  public static string[] FileExtensions => [".av2", ".obu"];

  public static Av2VideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (!Av2VideoReader.HasDelimiter(packet.Data)) {
      var delimited = new byte[_DELIMITER.Length + packet.Data.Length];
      _DELIMITER.CopyTo(delimited, 0);
      packet.Data.Span.CopyTo(delimited.AsSpan(_DELIMITER.Length));
      packet = packet with { Data = delimited };
    }

    this._muxer.WritePacket(packet);
  }

  public byte[] Finish() => this._muxer.Finish();
}
