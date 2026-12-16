using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Gav;

/// <summary>Packet-copy fixture writer for the documented GAV frame profile.</summary>
/// <remarks>No external tool has yet read its output. Game-specific index sidecars are not generated.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class GavWriter : IVideoContainerWriter<GavWriter> {

  private readonly MemoryStream _output = new();
  private readonly bool _local;
  private uint _frameCount;
  private bool _finished;

  private GavWriter(MediaStreamInfo stream) {
    if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video || !stream.Codec.EqualsIgnoringCase(GavContainer.VideoCodec))
      throw new NotSupportedException("GAV carries only one GAV video stream at index zero.");
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue
        || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("GAV stores 16-bit picture dimensions and 8-bit palette indices.");
    var rate = stream.FrameRate;
    if (rate.Denominator <= 0 || rate.Numerator <= 0 || rate.Numerator % rate.Denominator != 0
        || rate.Numerator / rate.Denominator > ushort.MaxValue)
      throw new NotSupportedException("GAV needs a positive integer frame rate fitting in 16 bits.");
    var fps = (ushort)(rate.Numerator / rate.Denominator);
    if (stream.TimeBase.IsKnown && (stream.TimeBase.Numerator <= 0 || stream.TimeBase.Denominator <= 0
        || (Int128)stream.TimeBase.Numerator * fps != stream.TimeBase.Denominator))
      throw new NotSupportedException("GAV packet timestamps must count frames.");

    var configuration = stream.CodecPrivateData.Span;
    if (configuration.Length != GavContainer.PaletteSize + 1)
      throw new NotSupportedException("GAV needs the local palette flag and its 768-byte global palette.");
    if (stream.ContainerPrivateData.Length > 1)
      throw new NotSupportedException("GAV has only one container padding byte.");

    this._local = configuration[0] != 0;
    Span<byte> header = stackalloc byte[GavContainer.HeaderSize];
    header.Clear();
    "GAV "u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header[8..], fps);
    BinaryPrimitives.WriteUInt16LittleEndian(header[10..], (ushort)stream.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[12..], (ushort)stream.Height);
    header[14] = configuration[0];
    if (!stream.ContainerPrivateData.IsEmpty)
      header[15] = stream.ContainerPrivateData.Span[0];
    configuration[1..].CopyTo(header[16..]);
    this._output.Write(header);
  }

  public static string PrimaryExtension => ".gav";
  public static string[] FileExtensions => [".gav"];

  public static GavWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1)
      throw new NotSupportedException("GAV carries exactly one video stream; audio and other streams are not supported.");
    return new(streams[0]);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The GAV writer has already been finished.");
    if (packet.StreamIndex != 0)
      throw new InvalidDataException("GAV has only stream zero.");
    if (packet.PresentationTimestamp is { } pts && pts != this._frameCount
        || packet.DecodeTimestamp is { } dts && dts != this._frameCount
        || packet.Duration is { } duration && duration != 1)
      throw new NotSupportedException("GAV cannot store timestamps other than consecutive frame numbers.");
    if (!packet.ContainerPrivateData.IsEmpty || packet.Fragments.Count != 1 || packet.Fragments[0] != 0)
      throw new NotSupportedException("GAV has no packet side data or fragment table.");
    if (packet.Data.Length < (this._local ? GavContainer.PaletteSize + 1 : 1))
      throw new InvalidDataException("GAV frame is missing its palette or RLE data.");
    if (this._frameCount == uint.MaxValue)
      throw new InvalidDataException("GAV frame count exceeds 32 bits.");

    Span<byte> size = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)packet.Data.Length);
    this._output.Write(size);
    this._output.Write(packet.Data.Span);
    ++this._frameCount;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The GAV writer has already been finished.");
    this._finished = true;
    BinaryPrimitives.WriteUInt32LittleEndian(this._output.GetBuffer().AsSpan(4, 4), this._frameCount);
    return this._output.ToArray();
  }
}
