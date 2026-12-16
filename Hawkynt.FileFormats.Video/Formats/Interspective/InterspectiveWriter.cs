using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Interspective;

/// <summary>Packet-copy muxer for Interspective animations; not a picture encoder.</summary>
/// <remarks>No external tool has yet verified its output.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class InterspectiveWriter : IVideoContainerWriter<InterspectiveWriter> {

  private readonly MemoryStream _output = new();
  private readonly MemoryStream _block = new();
  private byte[]? _originalHeader;
  private int _count;
  private bool _finished;

  private InterspectiveWriter() { }

  public static string PrimaryExtension => InterspectiveContainer.PrimaryExtension;
  public static string[] FileExtensions => InterspectiveContainer.FileExtensions;

  public static InterspectiveWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1)
      throw new NotSupportedException("Interspective carries exactly one video stream.");
    var stream = streams[0];
    if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video
        || stream.Codec != CodecTag.None || stream.CodecId != InterspectiveContainer.CodecId
        || stream.Width != InterspectivePicture.Width || stream.Height != InterspectivePicture.Height
        || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Interspective needs one 320x200 indexed guilty video stream at index zero.");
    if (stream.TimeBase.IsKnown || stream.FrameRate.IsKnown || !stream.CodecPrivateData.IsEmpty
        || !stream.ContainerPrivateData.IsEmpty || stream.Language != null || stream.Name != null)
      throw new NotSupportedException("Interspective has no documented stream timing, names or private stream header.");
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null
        || metadata.EncodedBy != null || metadata.CreationTime != null || metadata.Duration != null
        || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0
        || metadata.Streams.Count > 1
        || metadata.Streams.Count == 1 && metadata.Streams[0] != new MediaStreamMetadata(0, MediaStreamKind.Video, CodecTag.None))
      throw new NotSupportedException("Interspective has no documented global metadata fields.");
    return new();
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Interspective writer has already finished.");
    if (packet.StreamIndex != 0 || packet.Data.Length is < 2 or > ushort.MaxValue
        || packet.PresentationTimestamp != null || packet.DecodeTimestamp != null || packet.Duration != null
        || packet.FragmentOffsets != null && (packet.FragmentOffsets.Count != 1 || packet.FragmentOffsets[0] != 0))
      throw new InvalidDataException("Interspective requires one untimed, unfragmented video picture fitting a 16-bit length.");
    if (packet.IsKeyFrame) {
      InterspectivePicture.ReadIntra(packet.Data.Span, Span<byte>.Empty);
      if (!packet.ContainerPrivateData.IsEmpty && packet.ContainerPrivateData.Length != 6)
        throw new InvalidDataException("Interspective original block header must be six bytes.");
      this._FlushBlock();
      this._originalHeader = packet.ContainerPrivateData.IsEmpty ? null : packet.ContainerPrivateData.ToArray();
    } else {
      if (this._count == 0 || !packet.ContainerPrivateData.IsEmpty)
        throw new InvalidDataException("Interspective predicted picture must follow an intra picture in its block.");
      InterspectivePicture.ReadDelta(packet.Data.Span, Span<byte>.Empty);
    }

    if (this._count == ushort.MaxValue)
      throw new InvalidDataException("Interspective block cannot hold another picture.");
    ContainerWriterTools.WriteUInt16LittleEndian(this._block, (ushort)packet.Data.Length);
    this._block.Write(packet.Data.Span);
    ++this._count;
  }

  private void _FlushBlock() {
    if (this._count == 0)
      return;
    var total = checked((uint)(this._block.Length + 6));
    if (this._originalHeader is { } original) {
      var originalSize = BinaryPrimitives.ReadUInt32LittleEndian(original);
      var originalCount = BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(4));
      if (originalCount != this._count || originalSize != total && originalSize != total - 4)
        throw new InvalidDataException("Interspective packet-copy block no longer matches its original header.");
      this._output.Write(original);
    } else {
      // Fixture-only convention: total block bytes. Not yet verified against the game or oracle.
      ContainerWriterTools.WriteUInt32LittleEndian(this._output, total);
      ContainerWriterTools.WriteUInt16LittleEndian(this._output, (ushort)this._count);
    }
    this._block.Position = 0;
    this._block.CopyTo(this._output);
    this._block.SetLength(0);
    this._count = 0;
    this._originalHeader = null;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Interspective writer has already finished.");
    this._FlushBlock();
    if (this._output.Length == 0)
      throw new InvalidDataException("Interspective requires at least one intra picture.");
    this._finished = true;
    return this._output.ToArray();
  }
}
