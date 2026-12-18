using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Lza;

/// <summary>Muxes LZANIM version 1 or 2 records behind the 17-byte header the original player reads.</summary>
/// <remarks>
/// Packets are complete palette or pixel records, as the demuxer and the encoder produce them. The
/// header states the pixel-frame count, filled in at the end, and the fixed pause between frames in
/// milliseconds; pixel records must follow each other at exactly that pause.
/// </remarks>
public sealed class LzaWriter : IVideoContainerWriter<LzaWriter> {

  private readonly MemoryStream _output = new();
  private readonly MediaStreamInfo _stream;
  private readonly byte _version;
  private readonly uint _delay;
  private int _frames;
  private bool _finished;

  private LzaWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("LZANIM carries exactly one video stream.");
    this._stream = streams[0];
    if (!this._stream.Codec.EqualsIgnoringCase(LzaContainer.Codec)
        && !string.Equals(this._stream.CodecId, "LZANIM", StringComparison.OrdinalIgnoreCase))
      throw new NotSupportedException($"LZANIM cannot mux codec '{this._stream.Codec}'.");
    if (this._stream.Width is <= 0 or > ushort.MaxValue || this._stream.Height is <= 0 or > ushort.MaxValue
        || this._stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("LZANIM needs 16-bit dimensions and eight-bit palette indices.");
    if (this._stream.CodecPrivateData.Length != 1 || this._stream.CodecPrivateData.Span[0] is not (1 or 2))
      throw new NotSupportedException("LZANIM streams name their version (1 or 2) in one codec configuration byte.");
    this._version = this._stream.CodecPrivateData.Span[0];

    var rate = this._stream.FrameRate;
    if (this._stream.TimeBase != new Rational(1, 1000) || !rate.IsKnown || rate.Numerator <= 0
        || 1000L * rate.Denominator % rate.Numerator != 0)
      throw new NotSupportedException("LZANIM needs a millisecond time base and a whole number of milliseconds per frame.");
    this._delay = (uint)(1000L * rate.Denominator / rate.Numerator);

    Span<byte> header = stackalloc byte[LzaContainer.HeaderSize];
    "LZANIM"u8.CopyTo(header);
    header[6] = this._version;
    BinaryPrimitives.WriteUInt16LittleEndian(header[9..], (ushort)this._stream.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[11..], (ushort)this._stream.Height);
    BinaryPrimitives.WriteUInt32LittleEndian(header[13..], this._delay);
    this._output.Write(header);
  }

  public static string PrimaryExtension => ".lza";
  public static string[] FileExtensions => [".lza"];

  public static LzaWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The LZANIM writer has already been finished.");
    if (packet.StreamIndex != this._stream.Index)
      throw new NotSupportedException($"LZANIM has no stream {packet.StreamIndex}.");
    var data = packet.Data.Span;
    if (LzaRecord.Measure(data, this._version) != data.Length)
      throw new InvalidDataException("LZANIM packets must be exactly one palette or pixel record.");
    if (data[0] == 1) {
      var expected = (long)this._frames * this._delay;
      if (packet.PresentationTimestamp is { } pts && pts != expected
          || packet.DecodeTimestamp is { } dts && dts != expected
          || packet.Duration is { } duration && duration != this._delay)
        throw new InvalidDataException("LZANIM pixel frames follow each other at the header's fixed pause.");
      if (this._frames == ushort.MaxValue)
        throw new InvalidDataException("LZANIM frame count is exhausted.");
      ++this._frames;
    }
    this._output.Write(data);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The LZANIM writer has already been finished.");
    this._finished = true;
    var result = this._output.ToArray();
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(7), (ushort)this._frames);
    return result;
  }
}
