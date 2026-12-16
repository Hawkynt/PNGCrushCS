using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Amf;

/// <summary>Copies AMF coded pictures, palette records, PCM and opaque records without re-encoding.</summary>
// No external decoder has yet read this writer's output.
[VerifiedBy]
public sealed class AmfWriter : IVideoContainerWriter<AmfWriter> {

  private readonly MemoryStream _output = new();
  private readonly ReadOnlyMemory<byte> _trailer;
  private readonly int _audioIndex = -1, _dataIndex = -1;
  private int _frames;
  private bool _finished, _wroteAudio, _wroteData;
  private long _samples;

  private AmfWriter(IReadOnlyList<MediaStreamInfo> streams) {
    if (streams.Count is < 1 or > 3 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(AmfContainer.VideoTag))
      throw new NotSupportedException("AMF requires AMF video at stream 0.");
    var video = streams[0];
    if (!video.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("AMF palette records must be supplied as packets, not codec private data.");
    if (video.Width is < 1 or > 4096 || video.Height is < 1 or > 4096
        || video.TimeBase.IsKnown && video.TimeBase != new Rational(1, AmfContainer.FrameRate)
        || video.FrameRate.IsKnown && video.FrameRate != new Rational(AmfContainer.FrameRate, 1))
      throw new NotSupportedException("AMF requires bounded dimensions and nominal 10 fps.");
    this._trailer = video.ContainerPrivateData;
    if (!this._trailer.IsEmpty && !this._trailer.Span.StartsWith("BM"u8))
      throw new NotSupportedException("AMF only preserves a BMP attachment trailer.");
    for (var i = 1; i < streams.Count; ++i) {
      var stream = streams[i];
      if (!stream.CodecPrivateData.IsEmpty || !stream.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException($"AMF cannot preserve private data for stream {i}.");
      if (stream.Index != i)
        throw new NotSupportedException("AMF streams must have consecutive indices.");
      if (i == 1 && stream.Kind == MediaStreamKind.Audio && stream.Codec == AmfContainer.AudioTag
          && stream.SampleRate == AmfContainer.SampleRate && stream.Channels == 1 && stream.BitsPerSample == 8
          && (!stream.TimeBase.IsKnown || stream.TimeBase == new Rational(1, AmfContainer.SampleRate)))
        this._audioIndex = i;
      else if (i == streams.Count - 1 && stream.Kind == MediaStreamKind.Data && stream.Codec == AmfContainer.DataTag)
        this._dataIndex = i;
      else
        throw new NotSupportedException($"AMF cannot carry stream {i} ({stream.Kind}, {stream.Codec}).");
    }
    this._WriteU16(0);
    this._WriteU16(video.Width);
    this._WriteU16(video.Height);
    this._WriteU16(2);
  }

  public static string PrimaryExtension => ".amf";
  public static string[] FileExtensions => [".amf"];
  public static AmfWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("AMF writer has finished.");
    var data = packet.Data.Span;
    if (this._output.Length == 8 && (packet.StreamIndex != 0 || data.IsEmpty || data[0] != AmfContainer.Palette))
      throw new InvalidDataException("AMF must begin with a palette record.");
    if (packet.StreamIndex == 0 || packet.StreamIndex == this._dataIndex && this._dataIndex >= 0) {
      if (!AmfContainer.TryRecord(data, out var size) || size != data.Length)
        throw new InvalidDataException("AMF packet must contain exactly one complete record.");
      if (!packet.ContainerPrivateData.IsEmpty)
        throw new InvalidDataException("AMF video and opaque records cannot carry additional packet headers.");
      var type = data[0];
      if (packet.StreamIndex == 0) {
        if (type == AmfContainer.Palette) {
          if (!AmfContainer.IsPalette(data[3..]))
            throw new InvalidDataException("Invalid AMF palette.");
        } else if (type == AmfContainer.Picture) {
          if (this._frames == ushort.MaxValue || packet.PresentationTimestamp is long pts && pts != this._frames)
            throw new InvalidDataException("Invalid AMF picture count or timestamp.");
          ++this._frames;
        } else
          throw new InvalidDataException($"AMF video cannot carry record {type:X2}.");
      } else if (type is AmfContainer.Audio or AmfContainer.Palette or AmfContainer.Picture)
        throw new InvalidDataException("AMF opaque stream cannot carry a known record.");
      if (packet.StreamIndex == this._dataIndex)
        this._wroteData = true;
      this._output.Write(data);
    } else if (packet.StreamIndex == this._audioIndex && this._audioIndex >= 0) {
      if (packet.ContainerPrivateData.Length != 6 || data.Length > ushort.MaxValue - 6
          || packet.PresentationTimestamp is long pts && pts != this._samples)
        throw new InvalidDataException("Invalid AMF PCM packet header, size or timestamp.");
      this._output.WriteByte(AmfContainer.Audio);
      this._WriteU16(data.Length + 6);
      this._output.Write(packet.ContainerPrivateData.Span);
      this._output.Write(data);
      this._samples += data.Length;
      this._wroteAudio = true;
    } else
      throw new NotSupportedException($"AMF cannot carry packet on stream {packet.StreamIndex}.");
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("AMF writer has finished.");
    if (this._frames == 0)
      throw new InvalidDataException("AMF needs at least one picture.");
    if (this._audioIndex >= 0 && !this._wroteAudio || this._dataIndex >= 0 && !this._wroteData)
      throw new InvalidDataException("AMF declared audio or opaque stream without any records.");
    this._output.Write(this._trailer.Span);
    this._output.Position = 0;
    this._WriteU16(this._frames);
    this._finished = true;
    return this._output.ToArray();
  }

  private void _WriteU16(int value) {
    Span<byte> bytes = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(bytes, checked((ushort)value));
    this._output.Write(bytes);
  }
}
