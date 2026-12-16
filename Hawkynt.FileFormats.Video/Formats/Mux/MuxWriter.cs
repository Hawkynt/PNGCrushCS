using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mux;

/// <summary>Copies native Infogrames MUX packets using their original indexed header; does not encode new movies.</summary>
// No independent consumer has validated the output yet.
[VerifiedBy(ConformanceOracle.None)]
public sealed class MuxWriter : IVideoContainerWriter<MuxWriter> {

  private readonly MemoryStream _output = new();
  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private long _frame;
  private long _samples;
  private bool _ended;
  private bool _finished;

  private MuxWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0
        || streams[0].Kind != MediaStreamKind.Video || streams[0].Codec != MuxContainer.VideoCodec
        || streams[0].ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("MUX writing requires native MUX video packets and their original indexed header.");

    var header = streams[0].ContainerPrivateData;
    var native = MuxContainer.Streams(MuxContainer.FromSpan(header.Span));
    if (header.Length != native[0].ContainerPrivateData.Length || streams.Count != native.Count
        || streams[0].Width != native[0].Width || streams[0].Height != native[0].Height)
      throw new NotSupportedException("MUX stream geometry and original header must agree.");
    if (streams.Count == 2 && (streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio
        || streams[1].Codec != MuxContainer.AudioCodec || streams[1].SampleRate != native[1].SampleRate
        || streams[1].BitsPerSample != 8 || streams[1].Channels != 1))
      throw new NotSupportedException("MUX writing requires the original unsigned mono PCM stream.");

    this._streams = streams;
    this._output.Write(header.Span);
  }

  public static string PrimaryExtension => ".mux";
  public static string[] FileExtensions => [".mux"];

  public static MuxWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished || this._ended)
      throw new InvalidOperationException("MUX writer cannot write past EOF.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new NotSupportedException("MUX packet names an undeclared stream.");
    var audio = packet.StreamIndex == 1;
    var data = packet.Data.Span;
    byte type;
    if (audio) {
      if (packet.ContainerPrivateData.Length != 2)
        throw new NotSupportedException("MUX audio needs its original chunk type and subtype.");
      type = packet.ContainerPrivateData.Span[0];
      if (type is not (0x06 or 0x07))
        throw new NotSupportedException($"MUX audio chunk 0x{type:X2} is unsupported.");
    } else {
      if (!packet.ContainerPrivateData.IsEmpty || data.Length < 6
          || BinaryPrimitives.ReadUInt32LittleEndian(data[2..]) != data.Length - 6)
        throw new InvalidDataException("MUX video needs a complete native command chunk.");
      type = data[0];
      if (type is not (0x65 or 0x70 or 0x64 or 0x6F or 0x05 or 0x04))
        throw new NotSupportedException($"MUX video chunk 0x{type:X2} is unsupported.");
    }

    var timestamp = audio ? this._samples : this._frame;
    var duration = audio ? data.Length : type == 0x05 ? 1 : 0;
    if (packet.PresentationTimestamp != timestamp || packet.DecodeTimestamp != timestamp || packet.Duration != duration)
      throw new NotSupportedException("MUX exact-layout copy cannot change packet timestamps or durations.");

    if (audio) {
      Span<byte> header = stackalloc byte[6];
      packet.ContainerPrivateData.Span.CopyTo(header);
      BinaryPrimitives.WriteUInt32LittleEndian(header[2..], (uint)data.Length);
      this._output.Write(header);
    }
    this._output.Write(data);
    if (audio)
      this._samples += packet.Data.Length;
    else if (type == 0x05)
      ++this._frame;
    else if (type == 0x04)
      this._ended = true;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("MUX writer has already been finished.");
    if (!this._ended)
      throw new InvalidDataException("MUX packet copy requires the original EOF chunk.");

    this._finished = true;
    var result = this._output.ToArray();
    // Reject edits that invalidate the retained frame offsets or chunk layout.
    foreach (var packet in MuxContainer.ReadPackets(MuxContainer.FromBytes(result))) {
      // Walking the entire result validates the index and chunk boundaries.
    }
    return result;
  }
}
