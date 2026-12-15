using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Q3;

/// <summary>Copies complete Q3 coded frame records into an ANIM container without encoding pictures.</summary>
/// <remarks>No external tool has verified this writer; see SPEC.md.</remarks>
public sealed class Q3Writer : IVideoContainerWriter<Q3Writer> {

  private readonly MemoryStream _output = new();
  private ushort _count;
  private bool _finished;

  private Q3Writer(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(Q3Container.VideoCodec))
      throw new NotSupportedException("Q3 accepts only a single Q3 video stream at index zero.");

    var stream = streams[0];
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue
        || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Q3 requires positive 16-bit dimensions and indexed 8-bit pictures.");

    if (stream.TimeBase.IsKnown || stream.FrameRate.IsKnown || !stream.CodecPrivateData.IsEmpty
        || stream.ContainerPrivateData.Length is not (0 or 2) || stream.Name != null || stream.Language != null)
      throw new NotSupportedException("Q3 cannot store explicit timing, codec configuration, names or language.");

    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null || metadata.EncodedBy != null
        || metadata.CreationTime != null || metadata.Duration != null || metadata.CoverArt.Count != 0
        || metadata.TextEntries.Count != 0 || metadata.Streams.Count > 1
        || (metadata.Streams.Count == 1 && metadata.Streams[0] != new MediaStreamMetadata(0, MediaStreamKind.Video, Q3Container.VideoCodec)))
      throw new NotSupportedException("Q3 cannot store the supplied metadata.");

    Span<byte> header = stackalloc byte[Q3Container.HeaderSize];
    header.Clear();
    "ANIM"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header[6..], (ushort)stream.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[8..], (ushort)stream.Height);
    stream.ContainerPrivateData.Span.CopyTo(header[10..]);
    this._output.Write(header);
  }

  public static string PrimaryExtension => ".q3";
  public static string[] FileExtensions => [".q3"];

  public static Q3Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Q3 writer has already been finished.");
    if (packet.StreamIndex != 0 || this._count == ushort.MaxValue)
      throw new InvalidDataException("Q3 cannot represent another frame of this stream.");
    if ((packet.PresentationTimestamp is { } pts && pts != this._count)
        || (packet.DecodeTimestamp is { } dts && dts != this._count)
        || packet.Duration != null || !packet.ContainerPrivateData.IsEmpty
        || packet.Fragments.Count != 1 || packet.Fragments[0] != 0)
      throw new NotSupportedException("Q3 cannot store explicit packet timing or additional framing.");

    if (Q3Container.RecordLength(packet.Data.Span) != packet.Data.Length)
      throw new InvalidDataException("A Q3 packet must contain exactly one complete frame record.");

    this._output.Write(packet.Data.Span);
    ++this._count;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Q3 writer has already been finished.");

    this._finished = true;
    BinaryPrimitives.WriteUInt16LittleEndian(this._output.GetBuffer().AsSpan(4, 2), this._count);
    return this._output.ToArray();
  }
}
