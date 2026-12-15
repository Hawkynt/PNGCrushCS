using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Xanth;

/// <summary>Packet-copy writer for indexed Legend VGA PIC records.</summary>
/// <remarks>No external tool has verified this writer's output; it does not encode pictures.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class XanthWriter : IVideoContainerWriter<XanthWriter> {

  private readonly List<byte[]> _attributes = [];
  private readonly List<int> _offsets = [];
  private readonly MemoryStream _records = new();
  private readonly int _terminatorSize;
  private bool _finished;

  private XanthWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || streams[0].Codec != XanthContainer.Tag)
      throw new NotSupportedException("Xanth PIC packet copy requires one XANT video stream at index zero.");
    if (streams[0].TimeBase.IsKnown || streams[0].FrameRate.IsKnown)
      throw new NotSupportedException("Xanth PIC does not store a documented time base or frame rate.");
    if (!XanthContainer.IsIndexTerminator(streams[0].ContainerPrivateData.Span) || !streams[0].CodecPrivateData.IsEmpty
        || streams[0].Name != null || streams[0].Language != null)
      throw new NotSupportedException("Xanth PIC cannot represent foreign stream-level private data, names or language metadata.");
    this._terminatorSize = streams[0].ContainerPrivateData.Length;
  }

  public static string PrimaryExtension => ".pic";
  public static string[] FileExtensions => [".pic"];

  public static XanthWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    if (!metadata.IsEmpty)
      throw new NotSupportedException("Xanth PIC has no documented container-level metadata fields.");
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Xanth PIC writer has already finished.");
    if (packet.StreamIndex != 0 || packet.PresentationTimestamp.HasValue || packet.DecodeTimestamp.HasValue
        || packet.Duration.HasValue || packet.IsKeyFrame || packet.FragmentOffsets != null)
      throw new InvalidDataException("Xanth PIC requires untimed, unfragmented picture records without keyframe claims.");

    var framing = packet.ContainerPrivateData.Span;
    if (framing.Length < XanthContainer.AttributeSize
        || framing.Length != XanthContainer.AttributeSize + XanthContainer.PrefixSize(framing)
        || XanthContainer.PictureWidth(framing) == 0 || XanthContainer.PictureHeight(framing) == 0
        || !XanthContainer.HasDclHeader(packet.Data.Span))
      throw new InvalidDataException("Xanth PIC packet lacks valid record attributes or a DCL picture header.");

    _ = XanthDcl.Validate(packet.Data.Span);

    var indexLength = ((long)this._attributes.Count + 1) * XanthContainer.IndexEntrySize + this._terminatorSize;
    if (indexLength + this._records.Length + framing.Length - XanthContainer.AttributeSize + packet.Data.Length > int.MaxValue)
      throw new InvalidDataException("Xanth PIC exceeds the maximum supported file size.");

    this._offsets.Add((int)this._records.Length);
    this._attributes.Add(framing[..XanthContainer.AttributeSize].ToArray());
    this._records.Write(framing[XanthContainer.AttributeSize..]);
    this._records.Write(packet.Data.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Xanth PIC writer has already finished.");
    if (this._attributes.Count == 0)
      throw new InvalidDataException("Xanth PIC requires at least one picture record.");

    var indexLength = this._attributes.Count * XanthContainer.IndexEntrySize + this._terminatorSize;
    var file = new byte[indexLength + (int)this._records.Length];
    for (var i = 0; i < this._attributes.Count; ++i) {
      var entry = file.AsSpan(i * XanthContainer.IndexEntrySize, XanthContainer.IndexEntrySize);
      BinaryPrimitives.WriteUInt32LittleEndian(entry, (uint)(indexLength + this._offsets[i]));
      this._attributes[i].AsSpan().CopyTo(entry[4..]);
    }

    this._records.GetBuffer().AsSpan(0, (int)this._records.Length).CopyTo(file.AsSpan(indexLength));
    this._finished = true;
    return file;
  }
}
