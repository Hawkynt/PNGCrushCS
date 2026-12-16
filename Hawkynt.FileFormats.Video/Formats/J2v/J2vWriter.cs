using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.J2v;

/// <summary>Re-interleaves coded J2V packets without changing their frame instructions.</summary>
// No independent writer validation has yet been performed.
[VerifiedBy(ConformanceOracle.None)]
public sealed class J2vWriter : IVideoContainerWriter<J2vWriter> {
  private readonly MediaStreamInfo _stream;
  private readonly ushort _delay;
  private readonly byte[] _crc;
  private readonly MemoryStream _output = new();
  private readonly MemoryStream[] _compressed = [new(), new(), new(), new()];
  private readonly ZLibStream[] _zlib;
  private readonly int[] _maxInflated = new int[4];
  private int _maxCompressed;
  private uint _count;
  private bool _finished;

  private J2vWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("J2V carries only one video stream, not embedded audio or other tracks.");
    var stream = streams[0];
    if (stream.Codec != J2vFrame.Tag || stream.BitsPerPixel != 8)
      throw new NotSupportedException("J2V muxing requires coded jazz2 palette packets.");
    J2vFrame.ValidateGeometry(stream.Width, stream.Height);
    var timing = stream.TimeBase;
    if (!timing.IsKnown || timing.Numerator <= 0 || timing.Denominator <= 0
        || timing.Numerator > long.MaxValue / 1000)
      throw new NotSupportedException("J2V needs an exact positive millisecond time base.");
    var milliseconds = timing.Numerator * 1000;
    if (milliseconds % timing.Denominator != 0 || milliseconds / timing.Denominator is <= 0 or > ushort.MaxValue)
      throw new NotSupportedException("J2V frame delay must fit a positive 16-bit millisecond value.");
    if (stream.ContainerPrivateData.Length is not (0 or 4))
      throw new NotSupportedException("J2V filename CRC metadata must have four bytes.");
    this._stream = stream;
    this._delay = (ushort)(milliseconds / timing.Denominator);
    this._crc = stream.ContainerPrivateData.IsEmpty ? new byte[4] : stream.ContainerPrivateData.ToArray();
    this._output.SetLength(J2vContainer.HeaderSize);
    this._output.Position = J2vContainer.HeaderSize;
    this._zlib = Array.ConvertAll(this._compressed, static buffer => new ZLibStream(buffer, CompressionLevel.Optimal, true));
  }

  public static string PrimaryExtension => ".j2v";
  public static string[] FileExtensions => [".j2v"];
  public static J2vWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("J2V writer is finished.");
    if (this._count == uint.MaxValue || packet.PresentationTimestamp != this._count || packet.DecodeTimestamp != this._count
        || packet.Duration != 1)
      throw new InvalidDataException("J2V requires sequential frame timestamps and unit durations.");
    var frame = J2vFrame.FromPacket(packet, this._stream.Width, this._stream.Height);
    if (packet.IsKeyFrame != frame.Key)
      throw new InvalidDataException("J2V packet key flag disagrees with its instructions.");
    for (var i = 0; i < 4; ++i) {
      this._maxInflated[i] = Math.Max(this._maxInflated[i], frame.Parts[i].Length);
      this._zlib[i].Write(frame.Parts[i]);
      this._zlib[i].Flush();
      this._WriteChunk(i);
    }
    ++this._count;
  }

  private void _WriteChunk(int index) {
    var compressed = this._compressed[index];
    var size = checked((int)compressed.Length);
    this._maxCompressed = Math.Max(this._maxCompressed, size);
    Span<byte> length = stackalloc byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(length, size);
    this._output.Write(length);
    compressed.WriteTo(this._output);
    compressed.SetLength(0);
    compressed.Position = 0;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("J2V writer is finished.");
    this._finished = true;
    for (var i = 0; i < 4; ++i) {
      this._zlib[i].Dispose();
      this._WriteChunk(i);
      this._compressed[i].Dispose();
    }
    var file = this._output.ToArray();
    var header = file.AsSpan();
    "CineFeed"u8.CopyTo(header);
    BinaryPrimitives.WriteInt32LittleEndian(header[8..], file.Length);
    this._crc.AsSpan().CopyTo(header[12..]);
    BinaryPrimitives.WriteInt32LittleEndian(header[16..], this._stream.Width);
    BinaryPrimitives.WriteInt32LittleEndian(header[20..], this._stream.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(header[24..], 8);
    BinaryPrimitives.WriteUInt16LittleEndian(header[26..], this._delay);
    BinaryPrimitives.WriteUInt32LittleEndian(header[28..], this._count);
    for (var i = 0; i < 4; ++i)
      BinaryPrimitives.WriteInt32LittleEndian(header[(32 + 4 * i)..], this._maxInflated[i]);
    BinaryPrimitives.WriteInt32LittleEndian(header[48..], this._maxCompressed);
    return file;
  }
}
