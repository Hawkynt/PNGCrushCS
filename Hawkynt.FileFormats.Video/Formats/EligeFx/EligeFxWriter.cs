using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.EligeFx;

/// <summary>Reassembles ordinary FX coded packets without re-encoding the animation.</summary>
/// <remarks>No external tool has verified the output. Update masks and pixel encoding are unsupported.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class EligeFxWriter : IVideoContainerWriter<EligeFxWriter> {

  private readonly MemoryStream _output = new();
  private bool _finished;

  private EligeFxWriter(MediaStreamInfo stream) {
    if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video || stream.Codec != EligeFxContainer.Codec)
      throw new NotSupportedException("FX requires one video stream, index zero, coded as fx.");
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue
        || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("FX requires positive 16-bit dimensions and indexed 8-bit video.");
    if (stream.TimeBase.IsKnown || stream.FrameRate.IsKnown || !stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("FX has no documented representation for explicit timing or codec configuration.");

    var header = new byte[EligeFxContainer.HeaderSize];
    if (!stream.ContainerPrivateData.IsEmpty) {
      if (stream.ContainerPrivateData.Length != header.Length)
        throw new InvalidDataException("FX container-private data must hold its original 32-byte header.");
      stream.ContainerPrivateData.Span.CopyTo(header);
      if (!EligeFxContainer.MatchesSignature(header).GetValueOrDefault()
          || BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6)) != stream.Width
          || BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8)) != stream.Height)
        throw new InvalidDataException("FX container-private header disagrees with the stream.");
    } else {
      "FX"u8.CopyTo(header);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)stream.Width);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)stream.Height);
    }

    this._output.Write(header);
  }

  public static string PrimaryExtension => ".mov";
  public static string[] FileExtensions => [".mov"];

  public static EligeFxWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1)
      throw new NotSupportedException("FX carries exactly one indexed video stream.");

    return new(streams[0]);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The FX writer has already been finished.");
    if (packet.StreamIndex != 0)
      throw new InvalidDataException("FX has only stream zero.");
    if (packet.PresentationTimestamp.HasValue || packet.DecodeTimestamp.HasValue || packet.Duration.HasValue
        || packet.IsKeyFrame || packet.Fragments.Count != 1 || packet.Fragments[0] != 0
        || !packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("FX cannot store explicit packet timing, key-frame flags or additional framing metadata.");
    if (EligeFxFraming.FrameLength(packet.Data.Span) != packet.Data.Length)
      throw new InvalidDataException("An FX packet must contain exactly one complete frame.");

    this._output.Write(packet.Data.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The FX writer has already been finished.");

    this._finished = true;
    BinaryPrimitives.WriteUInt32LittleEndian(this._output.GetBuffer().AsSpan(16), (uint)this._output.Length);
    return this._output.ToArray();
  }
}
