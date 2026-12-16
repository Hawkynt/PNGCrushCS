using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Fla;

/// <summary>Packet-copy muxer for V1.3 FLA; does not encode pictures or embed external sound.</summary>
public sealed class FlaWriter : IVideoContainerWriter<FlaWriter> {

  private readonly MemoryStream _output = new();
  private readonly bool _standardGeometry;
  private uint _frameCount;
  private bool _finished;

  private FlaWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("FLA carries one video stream; external sound and other streams cannot be embedded.");
    var stream = streams[0];
    if (stream.Codec != FlaContainer.Codec)
      throw new NotSupportedException($"FLA cannot mux codec '{stream.Codec}'.");
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue
        || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("FLA requires positive 16-bit dimensions and indexed 8-bit pictures.");

    var rate = stream.FrameRate.IsKnown ? stream.FrameRate : new Rational(stream.TimeBase.Denominator, stream.TimeBase.Numerator);
    if (!rate.IsKnown || rate.Numerator <= 0 || rate.Denominator <= 0
        || rate.Numerator % rate.Denominator != 0 || rate.Numerator / rate.Denominator > byte.MaxValue)
      throw new NotSupportedException("FLA requires an integral cadence from 1 to 255 fps.");
    var fps = (byte)(rate.Numerator / rate.Denominator);
    if (stream.TimeBase.IsKnown && stream.TimeBase != new Rational(1, fps))
      throw new NotSupportedException("FLA timestamps must be in frame units.");

    if (!stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("FLA has no separate codec configuration.");

    byte[] header;
    if (stream.ContainerPrivateData.IsEmpty) {
      header = new byte[FlaContainer.HeaderSize];
      "V1.3"u8.CopyTo(header);
      header[10] = fps;
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (ushort)stream.Width);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), (ushort)stream.Height);
    } else {
      header = stream.ContainerPrivateData.ToArray();
      if (FlaContainer.ValidateHeader(header) != header.Length || header[10] != fps
          || BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(12)) != stream.Width
          || BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(14)) != stream.Height)
        throw new InvalidDataException("FLA source header does not match the stream declaration.");
    }

    this._standardGeometry = stream.Width == 320 && stream.Height == 200;
    this._output.Write(header);
  }

  public static string PrimaryExtension => ".fla";
  public static string[] FileExtensions => [".fla"];

  public static FlaWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The FLA writer has already been finished.");
    if (packet.StreamIndex != 0)
      throw new NotSupportedException($"FLA cannot mux stream {packet.StreamIndex}.");
    if ((packet.PresentationTimestamp is { } pts && pts != this._frameCount)
        || (packet.DecodeTimestamp is { } dts && dts != this._frameCount)
        || (packet.Duration is { } duration && duration != 1))
      throw new InvalidDataException("FLA stores consecutive frames with one tick per frame.");
    if (this._frameCount == uint.MaxValue)
      throw new InvalidDataException("FLA frame count is exhausted.");
    if (packet.ContainerPrivateData.Length != 2)
      throw new InvalidDataException("FLA packets require the two original opcode-count and alignment bytes.");

    FlaContainer.ValidateOpcodes(packet.Data.Span, packet.ContainerPrivateData.Span[0], this._standardGeometry);
    Span<byte> header = stackalloc byte[FlaContainer.FrameHeaderSize];
    packet.ContainerPrivateData.Span.CopyTo(header);
    BinaryPrimitives.WriteUInt32LittleEndian(header[2..], (uint)packet.Data.Length);
    this._output.Write(header);
    this._output.Write(packet.Data.Span);
    ++this._frameCount;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The FLA writer has already been finished.");
    this._finished = true;
    BinaryPrimitives.WriteUInt32LittleEndian(this._output.GetBuffer().AsSpan(6, 4), this._frameCount);
    return this._output.ToArray();
  }
}
