using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.DiracVideo;

/// <summary>Writes Dirac / VC-2 <c>BBCD</c> parse-unit packets as a raw elementary stream.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class DiracVideoWriter : IVideoContainerWriter<DiracVideoWriter> {

  private static readonly CodecTag[] _ACCEPTED_CODECS = [
    CodecTag.FromCharacters("drac"),
    CodecTag.FromCharacters("BBCD"),
    CodecTag.FromCharacters("vc-2"),
  ];

  private readonly ElementaryStreamMuxer _muxer;

  private DiracVideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "Dirac/VC-2 elementary stream", _AcceptsStream);

  public static string PrimaryExtension => ".drc";
  public static string[] FileExtensions => [".drc", ".vc2"];

  public static DiracVideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    var span = packet.Data.Span;
    if (span.Length < DiracVideoReader.ParseInfoSize
        || BinaryPrimitives.ReadUInt32BigEndian(span) != DiracVideoReader.MagicBbcd)
      throw new InvalidDataException("Each raw Dirac/VC-2 packet must begin with a 13-byte 'BBCD' parse-info header.");

    this._muxer.WritePacket(packet);
  }

  public byte[] Finish() => this._muxer.Finish();

  private static bool _AcceptsStream(MediaStreamInfo stream) {
    foreach (var tag in _ACCEPTED_CODECS)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;

    return stream.CodecId is "dirac" or "vc2" or "V_DIRAC";
  }
}
