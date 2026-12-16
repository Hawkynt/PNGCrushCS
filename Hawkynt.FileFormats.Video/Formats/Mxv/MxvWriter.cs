using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mxv;

/// <summary>Rebuilds legacy MXV offset tables from a complete packet copy. Not a game-authoring encoder.</summary>
public sealed class MxvWriter : IVideoContainerWriter<MxvWriter> {

  private readonly byte[] _header;
  private readonly int _videoCount;
  private readonly int _audioCount;
  private readonly int _audioSize;
  private readonly List<CodedPacket> _video = [];
  private readonly List<CodedPacket> _audio = [];
  private long _length;
  private bool _finished;

  private MxvWriter(IReadOnlyList<MediaStreamInfo> streams) {
    if (streams.Count is < 1 or > 2 || streams[0].ContainerPrivateData.Length != 20)
      throw new NotSupportedException("MXV packet copy requires the original legacy stream header.");

    this._header = streams[0].ContainerPrivateData.ToArray();
    var header = this._header.AsSpan();
    var videoCount = BinaryPrimitives.ReadUInt32LittleEndian(header);
    var audioCount = BinaryPrimitives.ReadUInt32LittleEndian(header[11..]);
    this._length = MxvContainer.HeaderSize + (long)videoCount * MxvContainer.VideoRecordSize + (long)audioCount * 4;
    if (this._length > int.MaxValue || (videoCount == 0 && audioCount == 0))
      throw new NotSupportedException("MXV declares invalid or unrepresentable offset tables.");
    this._videoCount = (int)videoCount;
    this._audioCount = (int)audioCount;

    if (streams.Count != (videoCount == 0 ? 0 : 1) + (audioCount == 0 ? 0 : 1))
      throw new NotSupportedException("MXV packet copy requires every original stream.");

    for (var i = 0; i < streams.Count; ++i)
      if (streams[i].Index != i || !streams[i].ContainerPrivateData.Span.SequenceEqual(header))
        throw new NotSupportedException("MXV streams must share the original legacy header and retain their indices.");

    if (videoCount != 0) {
      var video = streams[0];
      var fps = BinaryPrimitives.ReadUInt16LittleEndian(header[9..]);
      if (video.Kind != MediaStreamKind.Video || video.Codec != MxvContainer.VideoCodec ||
          video.Width != BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) ||
          video.Height != BinaryPrimitives.ReadUInt16LittleEndian(header[6..]) ||
          video.BitsPerPixel != header[8] || fps == 0 ||
          video.TimeBase != new Rational(1, fps) || video.FrameRate != new Rational(fps, 1))
        throw new NotSupportedException("MXV video stream geometry, codec or timing differs from its original header.");
    }

    if (audioCount != 0) {
      var audio = streams[^1];
      var rate = BinaryPrimitives.ReadUInt16LittleEndian(header[15..]);
      var depth = header[17];
      var channels = header[18];
      if (depth is not (8 or 16) || rate == 0 || channels == 0 ||
          audio.Kind != MediaStreamKind.Audio || audio.SampleRate != rate ||
          audio.BitsPerSample != depth || audio.Channels != channels ||
          audio.Codec != CodecTag.FromCharacters(depth == 8 ? "raw " : "sowt") ||
          audio.TimeBase != new Rational(1, 1))
        throw new NotSupportedException("MXV PCM stream geometry, codec or timing differs from its original header.");
      this._audioSize = rate * channels * (depth / 8);
    }
  }

  public static string PrimaryExtension => ".mxv";
  public static string[] FileExtensions => [".mxv"];

  public static MxvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The MXV writer has finished.");

    var video = this._videoCount != 0 && packet.StreamIndex == 0;
    var audio = this._audioCount != 0 && packet.StreamIndex == (this._videoCount == 0 ? 0 : 1);
    if (!video && !audio)
      throw new InvalidDataException($"MXV has no stream {packet.StreamIndex}.");

    var packets = video ? this._video : this._audio;
    if (packets.Count >= (video ? this._videoCount : this._audioCount) ||
        packet.PresentationTimestamp != packets.Count || packet.DecodeTimestamp != packets.Count ||
        packet.Duration != 1)
      throw new InvalidDataException("MXV packet copy requires the original contiguous nominal packet clock and count.");
    if (video ? packet.ContainerPrivateData.Length != 9 :
        !packet.ContainerPrivateData.IsEmpty || packet.Data.Length != this._audioSize)
      throw new InvalidDataException("MXV requires the original video table fields or a complete one-second PCM chunk.");
    if (this._length + packet.Data.Length > int.MaxValue)
      throw new InvalidDataException("MXV output exceeds the supported file size.");

    this._length += packet.Data.Length;
    packets.Add(packet with { Data = packet.Data.ToArray(), ContainerPrivateData = packet.ContainerPrivateData.ToArray() });
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The MXV writer has finished.");
    if (this._video.Count != this._videoCount || this._audio.Count != this._audioCount)
      throw new InvalidDataException("MXV packet copy is missing packets declared by the original header.");

    var output = new byte[(int)this._length];
    MxvContainer.Signature.CopyTo(output);
    this._header.AsSpan().CopyTo(output.AsSpan(13));
    var tableAt = MxvContainer.HeaderSize;
    var dataAt = tableAt + this._videoCount * MxvContainer.VideoRecordSize + this._audioCount * 4;

    foreach (var packet in this._video) {
      var entry = output.AsSpan(tableAt, MxvContainer.VideoRecordSize);
      BinaryPrimitives.WriteUInt32LittleEndian(entry, (uint)dataAt);
      BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], (uint)packet.Data.Length);
      packet.ContainerPrivateData.Span.CopyTo(entry[8..]);
      packet.Data.Span.CopyTo(output.AsSpan(dataAt));
      tableAt += MxvContainer.VideoRecordSize;
      dataAt += packet.Data.Length;
    }

    foreach (var packet in this._audio) {
      BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(tableAt), (uint)dataAt);
      packet.Data.Span.CopyTo(output.AsSpan(dataAt));
      tableAt += 4;
      dataAt += packet.Data.Length;
    }

    this._finished = true;
    return output;
  }
}
