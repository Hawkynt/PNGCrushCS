using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Vc1Video;

/// <summary>Writes SMPTE 421M Annex E / Annex G VC-1 Advanced Profile access units as a raw elementary stream.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Vc1VideoWriter : IVideoContainerWriter<Vc1VideoWriter> {

  private static readonly CodecTag[] _ACCEPTED_CODECS = [
    CodecTag.FromCharacters("WVC1"),
    CodecTag.FromCharacters("WMVA"),
    CodecTag.FromCharacters("VC-1"),
  ];

  private readonly ElementaryStreamMuxer _muxer;

  private Vc1VideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "VC-1 elementary stream", _AcceptsStream);

  public static string PrimaryExtension => ".vc1";
  public static string[] FileExtensions => [".vc1"];

  public static Vc1VideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (!Vc1VideoReader.IsValidStartCode(packet.Data.Span))
      throw new InvalidDataException("Each raw VC-1 packet must begin with an Annex E start code (00 00 01 0F/0E/0D/0C/0B).");

    this._muxer.WritePacket(packet);
  }

  public byte[] Finish() => this._muxer.Finish();

  private static bool _AcceptsStream(MediaStreamInfo stream) {
    foreach (var tag in _ACCEPTED_CODECS)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;

    return stream.CodecId is "V_VC1" or "vc1";
  }
}
