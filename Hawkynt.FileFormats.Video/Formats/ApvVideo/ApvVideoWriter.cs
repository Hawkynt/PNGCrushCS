using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.ApvVideo;

/// <summary>Writes Samsung APV access-unit payloads (<c>"aPv1"</c> + PBUs) with 4-byte big-endian <c>au_size</c> prefixes.</summary>
public sealed class ApvVideoWriter : IVideoContainerWriter<ApvVideoWriter> {

  private static readonly CodecTag[] _ACCEPTED_CODECS = [
    CodecTag.FromCharacters("apv1"),
    CodecTag.FromCharacters("APV1"),
  ];

  private readonly ElementaryStreamMuxer _muxer;

  private ApvVideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "Samsung APV raw bitstream", _AcceptsStream);

  public static string PrimaryExtension => ".apv";
  public static string[] FileExtensions => [".apv"];

  public static ApvVideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    var span = packet.Data.Span;
    if (!ApvVideoReader.IsValidAccessUnitPayload(span))
      throw new InvalidDataException("Each APV packet must be a valid access unit payload starting with 'aPv1' and at least one PBU.");

    var framed = new byte[4 + span.Length];
    BinaryPrimitives.WriteUInt32BigEndian(framed, (uint)span.Length);
    span.CopyTo(framed.AsSpan(4));
    this._muxer.WritePacket(packet with { Data = framed });
  }

  public byte[] Finish() => this._muxer.Finish();

  private static bool _AcceptsStream(MediaStreamInfo stream) {
    foreach (var tag in _ACCEPTED_CODECS)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;

    return stream.CodecId is "apv" or "APV1" or "V_APV";
  }
}
