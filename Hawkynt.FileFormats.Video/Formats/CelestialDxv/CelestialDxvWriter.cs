using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CelestialDxv;

/// <summary>Copies already coded Celestial Impact DXV records without interpreting their RLE payloads.</summary>
// No successful independent writer validation has been recorded.
[VerifiedBy(ConformanceOracle.None)]
public sealed class CelestialDxvWriter : IVideoContainerWriter<CelestialDxvWriter> {

  private readonly MemoryStream _output = new();
  private readonly bool _bigEndian;
  private uint _count;
  private bool _finished;

  private CelestialDxvWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1)
      throw new NotSupportedException("DXV packet copy requires exactly one video stream.");
    var stream = streams[0];
    if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video || stream.Codec != CelestialDxvContainer.Tag
        || stream.Width != 400 || stream.Height != 300 || stream.BitsPerPixel != 8
        || stream.TimeBase.IsKnown || stream.FrameRate.IsKnown || !stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("DXV packet copy requires an untimed 400x300 indexed DXV stream.");
    var marker = stream.ContainerPrivateData.Span;
    if (marker.Length != 1 || marker[0] > 1)
      throw new NotSupportedException("DXV packet copy requires the original byte-order marker.");
    this._bigEndian = marker[0] == 1;
    this._output.SetLength(4);
    this._output.Position = 4;
  }

  public static string PrimaryExtension => ".dxv";
  public static string[] FileExtensions => [".dxv"];

  public static CelestialDxvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The DXV writer has already finished.");
    if (packet.StreamIndex != 0 || packet.Data.IsEmpty || packet.PresentationTimestamp.HasValue
        || packet.DecodeTimestamp.HasValue || packet.Duration.HasValue || !packet.IsKeyFrame
        || packet.FragmentOffsets != null || !packet.ContainerPrivateData.IsEmpty)
      throw new InvalidDataException("DXV requires a nonempty independent frame without timing or extra packet metadata.");
    if (this._count == uint.MaxValue)
      throw new InvalidDataException("DXV cannot represent another frame.");

    Span<byte> size = stackalloc byte[4];
    this._WriteSize(size, (uint)packet.Data.Length);
    this._output.Write(size);
    this._output.Write(packet.Data.Span);
    ++this._count;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The DXV writer has already finished.");
    if (this._count == 0)
      throw new InvalidDataException("DXV needs at least one frame.");

    this._finished = true;
    this._WriteSize(this._output.GetBuffer().AsSpan(0, 4), this._count);
    return this._output.ToArray();
  }

  private void _WriteSize(Span<byte> bytes, uint value) {
    if (this._bigEndian)
      BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
    else
      BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
  }
}
