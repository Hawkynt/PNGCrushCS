using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Jam;

/// <summary>Packet-copy and fixture writer for JAM video, not a picture encoder.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class JamWriter : IVideoContainerWriter<JamWriter> {
  private readonly MediaStreamInfo _stream;
  private readonly MemoryStream _output = new();
  private uint _pictures;
  private bool _finished;

  private JamWriter(MediaStreamInfo stream) {
    this._stream = stream;
    this._output.SetLength(JamContainer.HeaderSize);
    this._output.Position = JamContainer.HeaderSize;
  }

  public static string PrimaryExtension => ".jam";
  public static string[] FileExtensions => [".jam"];

  public static JamWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(JamContainer.Tag))
      throw new NotSupportedException("JAM requires exactly one JAM video stream at index zero.");
    var stream = streams[0];
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > int.MaxValue / 3
        || stream.DeclaredFrameCount is < 0 or > uint.MaxValue)
      throw new NotSupportedException("JAM dimensions or declared frame count are invalid.");
    if ((stream.TimeBase.IsKnown && stream.TimeBase != new Rational(1, 15))
        || (stream.FrameRate.IsKnown && stream.FrameRate != new Rational(15, 1)))
      throw new NotSupportedException("JAM cannot store an explicit frame rate or time base.");
    return new(stream);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("JAM writer already finished.");
    var data = packet.Data.Span;
    if (packet.StreamIndex != 0 || JamContainer.ChunkLength(data) != data.Length)
      throw new InvalidDataException("JAM requires one complete chunk on stream zero per packet.");
    var picture = JamContainer.Word(data, 0) == 0;
    long? expected = picture ? this._pictures : null;
    if ((packet.PresentationTimestamp is not null && packet.PresentationTimestamp != expected)
        || (packet.DecodeTimestamp is not null && packet.DecodeTimestamp != expected)
        || !packet.ContainerPrivateData.IsEmpty)
      throw new InvalidDataException("JAM cannot represent the supplied packet timing or private data.");
    if (picture)
      this._pictures = checked(this._pictures + 1);
    this._output.Write(data);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("JAM writer already finished.");
    this._finished = true;
    var header = this._output.GetBuffer().AsSpan(0, JamContainer.HeaderSize);
    "JAM\0"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)this._stream.Width);
    BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)this._stream.Height);
    BinaryPrimitives.WriteUInt32LittleEndian(header[12..], (uint)(this._stream.DeclaredFrameCount ?? this._pictures));
    return this._output.ToArray();
  }
}
