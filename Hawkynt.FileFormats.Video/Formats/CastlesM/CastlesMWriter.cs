using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CastlesM;

/// <summary>Packet-copy fixture writer for Castles II M; not a picture encoder.</summary>
/// <remarks>No external tool has verified this provisional framing profile.</remarks>
[VerifiedBy]
public sealed class CastlesMWriter : IVideoContainerWriter<CastlesMWriter> {

  private readonly MemoryStream _output = new();
  private bool _finished;

  private CastlesMWriter(MediaStreamInfo stream) {
    Span<byte> header = stackalloc byte[16];
    "BYON PIZZA"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header[10..], (ushort)stream.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(header[12..], (ushort)stream.Width);
    stream.ContainerPrivateData.Span.CopyTo(header[14..]);
    this._output.Write(header);
  }

  public static string PrimaryExtension => ".m";
  public static string[] FileExtensions => [".m"];

  public static CastlesMWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1)
      throw new NotSupportedException("Castles II M carries exactly one video stream, without audio.");

    var stream = streams[0];
    if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video || stream.Codec != CastlesMContainer.Tag
        || stream.CodecId != CastlesMContainer.CodecId)
      throw new NotSupportedException("Castles II M requires video stream zero coded as byon-m.");
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue)
      throw new NotSupportedException("Castles II M dimensions must fit nonzero unsigned 16-bit words.");
    if (stream.ContainerPrivateData.Length != 2 || !stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("Castles II M requires the original two unknown header bytes.");
    if (stream.TimeBase.IsKnown || stream.FrameRate.IsKnown || stream.DeclaredFrameCount != null
        || stream.Language != null || stream.Name != null)
      throw new NotSupportedException("Castles II M has no documented timing, frame count or stream labels.");
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null
        || metadata.EncodedBy != null || metadata.CreationTime != null || metadata.Duration != null
        || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0)
      throw new NotSupportedException("Castles II M has no documented descriptive metadata.");

    return new(stream);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Castles II M writer has already been finished.");
    if (packet.StreamIndex != 0 || packet.Data.Length > ushort.MaxValue)
      throw new InvalidDataException("Castles II M requires stream zero and a 16-bit payload length.");
    if (packet.PresentationTimestamp != null || packet.DecodeTimestamp != null || packet.Duration != null
        || packet.FragmentOffsets != null || !packet.ContainerPrivateData.IsEmpty)
      throw new InvalidDataException("Castles II M has no documented packet timing, fragmentation or extra fields.");

    Span<byte> length = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)packet.Data.Length);
    this._output.Write(length);
    this._output.Write(packet.Data.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Castles II M writer has already been finished.");

    this._finished = true;
    return this._output.ToArray();
  }
}
