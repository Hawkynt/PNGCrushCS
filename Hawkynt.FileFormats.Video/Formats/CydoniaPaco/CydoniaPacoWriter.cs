using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CydoniaPaco;

/// <summary>Packet-copy muxer for existing Cydonia Paco records. No picture encoder is implied.</summary>
/// <remarks>No external oracle has verified the output; only the documented chunk layout is implemented.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class CydoniaPacoWriter : IVideoContainerWriter<CydoniaPacoWriter> {

  private readonly MemoryStream _output = new();
  private readonly bool _hasAudio;
  private readonly int _controlIndex;
  private bool _finished;

  private CydoniaPacoWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count == 0)
      throw new NotSupportedException("Cydonia Paco requires an existing video stream.");
    var video = streams[0];
    if (video.Index != 0 || video.Kind != MediaStreamKind.Video || video.CodecId != "cydonia"
        || video.Width is <= 0 or > ushort.MaxValue || video.Height is <= 0 or > ushort.MaxValue
        || video.DeclaredFrameCount is not (>= 0 and <= ushort.MaxValue)
        || video.ContainerPrivateData.Length != 1)
      throw new NotSupportedException("Cydonia Paco packet copy requires the original video initialization fields.");

    var flag = video.ContainerPrivateData.Span[0];
    this._hasAudio = flag != 0;
    var next = 1;
    if (this._hasAudio) {
      if (streams.Count <= next || streams[next].Index != next || streams[next].Kind != MediaStreamKind.Audio
          || streams[next].CodecId != "cydonia-audio")
        throw new NotSupportedException("Cydonia Paco audio stream is missing or incompatible.");
      ++next;
    }
    this._controlIndex = -1;
    if (streams.Count > next) {
      if (streams[next].Index != next || streams[next].Kind != MediaStreamKind.Data
          || streams[next].CodecId != "cydonia-control")
        throw new NotSupportedException("Cydonia Paco control stream is incompatible.");
      this._controlIndex = next++;
    }
    if (streams.Count != next)
      throw new NotSupportedException("Cydonia Paco cannot carry additional streams.");

    Span<byte> header = stackalloc byte[16];
    "Paco"u8.CopyTo(header);
    header[4] = 1;
    BinaryPrimitives.WriteUInt32LittleEndian(header[5..], 7);
    BinaryPrimitives.WriteUInt16LittleEndian(header[9..], (ushort)video.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[11..], (ushort)video.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(header[13..], (ushort)video.DeclaredFrameCount.Value);
    header[15] = flag;
    this._output.Write(header);
  }

  public static string PrimaryExtension => ".pac";
  public static string[] FileExtensions => [".pac"];

  public static CydoniaPacoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Cydonia Paco writer has already been finished.");
    if (packet.ContainerPrivateData.Length != 1)
      throw new InvalidDataException("Cydonia Paco packet is missing its original chunk type.");
    var type = packet.ContainerPrivateData.Span[0];
    if (type == 1 || (type == 20 && packet.Data.Length != 4))
      throw new InvalidDataException($"Invalid Cydonia Paco chunk type or length: {type}.");
    var expected = type is 2 or 3 ? 0 : this._hasAudio && type is 5 or 20 ? 1 : this._controlIndex;
    if (expected < 0 || packet.StreamIndex != expected)
      throw new InvalidDataException($"Cydonia Paco chunk {type} does not belong to stream {packet.StreamIndex}.");

    Span<byte> header = stackalloc byte[5];
    header[0] = type;
    BinaryPrimitives.WriteUInt32LittleEndian(header[1..], (uint)packet.Data.Length);
    this._output.Write(header);
    this._output.Write(packet.Data.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Cydonia Paco writer has already been finished.");
    this._finished = true;
    return this._output.ToArray();
  }
}
