using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.Nuv;

/// <summary>Muxes a video-only NuppelVideo RTJPEG stream.</summary>
public sealed class NuvWriter : IVideoContainerWriter<NuvWriter> {
  private readonly MemoryStream _output = new();
  private readonly MediaStreamInfo _video;
  private int _frames;
  private bool _finished;

  public static string PrimaryExtension => ".nuv";
  public static string[] FileExtensions => [".nuv"];

  public static NuvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams);

  private NuvWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1 || streams[0].Index != 0 || !NuvVideoDecoder.Accepts(streams[0]))
      throw new NotSupportedException("NUV writer requires one RTJPEG video stream; audio and text muxing are not supported.");
    this._video = streams[0];
    if (this._video.Codec.EqualsIgnoringCase(NuvVideoDecoder.MythTag))
      throw new NotSupportedException("NUV writer emits original NuppelVideo, not MythTV RJPG secondary headers.");
    var (width, height) = NuvVideoDecoder.Geometry(this._video.Width, this._video.Height);
    var fps = this._video.FrameRate.ToDouble();
    if (fps <= 0 && this._video.TimeBase.ToDouble() > 0)
      fps = 1 / this._video.TimeBase.ToDouble();
    if (!double.IsFinite(fps) || fps <= 0 || fps > 10000)
      throw new NotSupportedException("NUV writer requires a positive frame rate.");
    Span<byte> header = stackalloc byte[NuvContainer.HeaderSize];
    header.Clear();
    "NuppelVideo\0"u8.CopyTo(header);
    "0.05\0"u8.CopyTo(header[12..]);
    BinaryPrimitives.WriteInt32LittleEndian(header[20..], width);
    BinaryPrimitives.WriteInt32LittleEndian(header[24..], height);
    BinaryPrimitives.WriteInt32LittleEndian(header[28..], width);
    BinaryPrimitives.WriteInt32LittleEndian(header[32..], height);
    header[36] = (byte)'P';
    BinaryPrimitives.WriteInt64LittleEndian(header[40..], BitConverter.DoubleToInt64Bits((double)width / height));
    BinaryPrimitives.WriteInt64LittleEndian(header[48..], BitConverter.DoubleToInt64Bits(fps));
    BinaryPrimitives.WriteInt32LittleEndian(header[56..], -1);
    BinaryPrimitives.WriteInt32LittleEndian(header[68..], 1);
    this._output.Write(header);

    var tables = this._video.CodecPrivateData;
    if (tables.IsEmpty || tables.Length > 0xFFFFFF || tables.Length < 512)
      throw new NotSupportedException("NUV writer requires initial RTJPEG quantization tables.");
    Span<byte> record = stackalloc byte[12];
    record.Clear();
    record[0] = (byte)'D';
    record[1] = (byte)'R';
    BinaryPrimitives.WriteInt32LittleEndian(record[8..], tables.Length);
    this._output.Write(record);
    this._output.Write(tables.Span);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("NUV writer is finished.");
    var data = packet.Data.Span;
    if (packet.StreamIndex != 0 || data.Length < 12
        || NuvVideoDecoder.PayloadLength(data) != data.Length - 12
        || !(data[0] == (byte)'V' || data[0] == (byte)'D' && data[1] == (byte)'R'))
      throw new InvalidDataException("Invalid NUV video or quantizer record.");
    Span<byte> header = stackalloc byte[12];
    data[..12].CopyTo(header);
    if (packet.PresentationTimestamp is { } pts) {
      var ms = pts * this._video.TimeBase.ToDouble() * 1000;
      if (!this._video.TimeBase.IsKnown || !double.IsFinite(ms) || ms < 0 || ms > uint.MaxValue)
        throw new InvalidDataException("NUV timestamp must fit in unsigned 32-bit milliseconds.");
      BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)Math.Round(ms));
    }
    this._output.Write(header);
    this._output.Write(data[12..]);
    if (data[0] == (byte)'V')
      ++this._frames;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("NUV writer is finished.");
    this._finished = true;
    if (this._frames == 0)
      throw new InvalidDataException("NUV requires at least one video frame.");
    var data = this._output.ToArray();
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(56), this._frames);
    return data;
  }
}
