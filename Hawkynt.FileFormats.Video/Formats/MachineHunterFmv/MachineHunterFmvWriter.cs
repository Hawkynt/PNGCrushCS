using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.MachineHunterFmv;

/// <summary>Packet-copy writer for documented AFMV framing; no picture encoding or external verification.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class MachineHunterFmvWriter : IVideoContainerWriter<MachineHunterFmvWriter> {

  private readonly MemoryStream _output = new();
  private int _frameCount;
  private bool _finished;

  private MachineHunterFmvWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Machine Hunter FMV supports exactly one video stream and no audio or other streams.");

    var stream = streams[0];
    if (stream.Codec != MachineHunterFmvContainer.Codec || stream.CodecId is not (null or "mh-fmv"))
      throw new NotSupportedException("Machine Hunter FMV requires coded AFMV (mh-fmv) packets.");

    if (stream.CodecPrivateData.Length != MachineHunterFmvContainer.PrivateHeaderSize)
      throw new NotSupportedException("Machine Hunter FMV requires its original background, palette and padding bytes.");

    if (stream.Width != 0 || stream.Height != 0 || stream.TimeBase.IsKnown || stream.FrameRate.IsKnown
        || stream.BitsPerPixel is not (0 or 8) || !stream.ContainerPrivateData.IsEmpty
        || stream.Language != null || stream.Name != null)
      throw new NotSupportedException("Machine Hunter FMV cannot store dimensions, physical timing, other bit depths or additional stream metadata.");

    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null || metadata.EncodedBy != null
        || metadata.CreationTime != null || metadata.Duration != null || metadata.CoverArt.Count != 0
        || metadata.TextEntries.Count != 0 || metadata.Streams.Count > 1
        || (metadata.Streams.Count == 1 && metadata.Streams[0] != new MediaStreamMetadata(0, MediaStreamKind.Video, MachineHunterFmvContainer.Codec)))
      throw new NotSupportedException("Machine Hunter FMV cannot store additional metadata.");

    this._output.Write("AFMV"u8);
    this._output.WriteByte(0);
    this._output.WriteByte(0);
    this._output.Write(stream.CodecPrivateData.Span);
  }

  public static string PrimaryExtension => ".fmv";
  public static string[] FileExtensions => [".fmv"];
  public static MachineHunterFmvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Machine Hunter FMV writer is finished.");
    if (packet.StreamIndex != 0)
      throw new NotSupportedException("Machine Hunter FMV has only video stream zero.");
    if (this._frameCount == ushort.MaxValue)
      throw new InvalidDataException("Machine Hunter FMV cannot store more than 65535 frames.");
    if ((packet.PresentationTimestamp is { } pts && pts != this._frameCount)
        || (packet.DecodeTimestamp is { } dts && dts != this._frameCount)
        || (packet.Duration is { } duration && duration != 1)
        || !packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("Machine Hunter FMV stores only sequential frames without extra packet metadata.");
    if (MachineHunterFmvFrameCoding.PacketLength(packet.Data.Span) != packet.Data.Length)
      throw new InvalidDataException("A Machine Hunter FMV packet must contain exactly one complete frame.");

    this._output.Write(packet.Data.Span);
    ++this._frameCount;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Machine Hunter FMV writer is finished.");

    this._finished = true;
    var bytes = this._output.ToArray();
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), (ushort)this._frameCount);
    this._output.Dispose();
    return bytes;
  }
}
