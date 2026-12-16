using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Pmv;

/// <summary>Packet-copy PMV writer; no external oracle has verified its output yet.</summary>
public sealed class PmvWriter : IVideoContainerWriter<PmvWriter> {

  private readonly MemoryStream _output = new();
  private readonly bool _hasAudio;
  private ReadOnlyMemory<byte> _expectedAudio;
  private uint _frames;
  private bool _finished;

  private PmvWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(PmvContainer.VideoCodec))
      throw new NotSupportedException("PMV packet copy requires PMV video at stream 0.");
    var video = streams[0];
    var header = video.ContainerPrivateData;
    if (header.Length < 826 || video.CodecPrivateData.Length != 768
        || !header.Span.Slice(58, 768).SequenceEqual(video.CodecPrivateData.Span))
      throw new NotSupportedException("PMV packet copy requires the original MHED and initial palette.");
    this._hasAudio = streams.Count == 2;
    if (this._hasAudio && (streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio
        || !streams[1].Codec.EqualsIgnoringCase(PmvContainer.AudioCodec)
        || streams[1].SampleRate != PmvContainer.U16(header.Span, 12)))
      throw new NotSupportedException("PMV supports only its original embedded coded audio.");
    this._output.Write("MOVE"u8);
    this._output.Write(new byte[4]);
    this._output.Write("MHED"u8);
    Span<byte> size = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)header.Length);
    this._output.Write(size);
    this._output.Write(header.Span);
  }

  public static string PrimaryExtension => ".pmv";
  public static string[] FileExtensions => [".pmv", ".mmv", ".lmv"];

  public static PmvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The PMV writer has finished.");
    if (packet.StreamIndex == 1 && this._hasAudio) {
      if (this._expectedAudio.IsEmpty || !packet.Data.Span.SequenceEqual(this._expectedAudio.Span))
        throw new InvalidDataException("PMV audio packet does not match the preceding embedded audio part.");
      this._expectedAudio = default;
      return;
    }
    if (packet.StreamIndex != 0)
      throw new NotSupportedException($"PMV cannot carry stream {packet.StreamIndex}.");
    if (!this._expectedAudio.IsEmpty)
      throw new InvalidDataException("PMV audio packet missing before the next video packet.");
    var parts = PmvContainer.ParseFrame(packet.Data);
    if (!parts.Audio.IsEmpty && !this._hasAudio)
      throw new NotSupportedException("PMV video contains audio but no audio stream was supplied.");
    this._expectedAudio = parts.Audio;
    this._output.Write(packet.Data.Span);
    this._frames = checked(this._frames + 1);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The PMV writer has finished.");
    if (!this._expectedAudio.IsEmpty)
      throw new InvalidDataException("PMV final audio packet is missing.");
    this._finished = true;
    var file = this._output.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)(file.Length - 8));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(22), this._frames);
    this._output.Dispose();
    return file;
  }
}
