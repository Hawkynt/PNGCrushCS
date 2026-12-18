using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.J2v;

/// <summary>Re-interleaves coded J2V packets without changing their frame instructions.</summary>
/// <remarks>Each frame's four fragments go out as one group of four chunks, as the key frame of the
/// original cutscenes does, and a final group ends the four zlib streams. Each chunk is one
/// dynamic-Huffman block and a sync flush, like the originals' (see <see cref="J2vDeflater"/>).</remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class J2vWriter : IVideoContainerWriter<J2vWriter> {
  private readonly MediaStreamInfo _stream;
  private readonly ushort _delay;
  private readonly byte[] _crc;
  private readonly MemoryStream _output = new();
  private readonly J2vDeflater[] _zlib = [new(), new(), new(), new()];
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
      this._WriteChunk(this._zlib[i].Flush(frame.Parts[i]));
    }
    ++this._count;
  }

  private void _WriteChunk(byte[] compressed) {
    this._maxCompressed = Math.Max(this._maxCompressed, compressed.Length);
    Span<byte> length = stackalloc byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(length, compressed.Length);
    this._output.Write(length);
    this._output.Write(compressed);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("J2V writer is finished.");
    this._finished = true;
    foreach (var stream in this._zlib)
      this._WriteChunk(stream.Finish());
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
