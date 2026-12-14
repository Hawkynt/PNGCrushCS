using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.CreatureShockAvs;

/// <summary>Muxes video-only Creature Shock AVS packets into their native frame envelopes.</summary>
/// <remarks>VOC audio muxing is not supported. The writer has not yet been verified externally.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class CreatureShockAvsWriter : IVideoContainerWriter<CreatureShockAvsWriter> {
  private readonly MemoryStream _output = new();
  private readonly int _streamIndex;
  private uint _frameCount;
  private bool _finished;

  private CreatureShockAvsWriter(IReadOnlyList<MediaStreamInfo> streams) {
    if (streams.Count != 1 || !CreatureShockAvsVideoDecoder.Accepts(streams[0]))
      throw new NotSupportedException("Creature Shock AVS muxing requires exactly one AVS video stream; VOC audio muxing is not supported.");
    var stream = streams[0];
    CreatureShockAvsVideoDecoder.ValidateGeometry(stream);
    this._streamIndex = stream.Index;
    var rate = stream.FrameRate;
    if (!rate.IsKnown || rate.Numerator <= 0 || rate.Denominator <= 0
        || rate.Numerator % rate.Denominator != 0 || rate.Numerator / rate.Denominator > ushort.MaxValue)
      throw new NotSupportedException("Creature Shock AVS requires a positive integer frame rate fitting in 16 bits.");

    Span<byte> header = stackalloc byte[16];
    header.Clear();
    header[0] = 0x77;
    header[1] = 0x57;
    header[2] = 0x10;
    BinaryPrimitives.WriteUInt16LittleEndian(header[4..], CreatureShockAvsVideoDecoder.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[6..], CreatureShockAvsVideoDecoder.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(header[8..], 8);
    BinaryPrimitives.WriteUInt16LittleEndian(header[10..], (ushort)(rate.Numerator / rate.Denominator));
    this._output.Write(header);
  }

  public static string PrimaryExtension => ".avs";
  public static string[] FileExtensions => [".avs"];
  public static CreatureShockAvsWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Creature Shock AVS writer is already finished.");
    if (packet.StreamIndex != this._streamIndex)
      throw new NotSupportedException("Creature Shock AVS writer accepts only its video stream.");
    var data = packet.Data.Span;
    if (data.Length > ushort.MaxValue - 4)
      throw new InvalidDataException("AVS frame exceeds its 16-bit envelope.");
    var remaining = data;
    var video = false;
    while (!remaining.IsEmpty) {
      if (remaining.Length < 4)
        throw new InvalidDataException("Truncated AVS block header.");
      var length = BinaryPrimitives.ReadUInt16LittleEndian(remaining[2..]);
      if (length < 4 || length > remaining.Length || video || remaining[1] is not (1 or 3))
        throw new InvalidDataException("AVS packet must contain palette blocks followed by one video block.");
      video = remaining[1] == 1;
      remaining = remaining[length..];
    }
    if (!video)
      throw new InvalidDataException("AVS muxing requires a video block; an empty repeat packet has no native representation.");
    Span<byte> envelope = stackalloc byte[4];
    BinaryPrimitives.WriteUInt16LittleEndian(envelope, 1);
    BinaryPrimitives.WriteUInt16LittleEndian(envelope[2..], (ushort)(data.Length + 4));
    this._output.Write(envelope);
    this._output.Write(data);
    ++this._frameCount;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Creature Shock AVS writer is already finished.");
    this._finished = true;
    this._output.Write(new byte[4]);
    var result = this._output.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), this._frameCount);
    this._output.Dispose();
    return result;
  }
}
