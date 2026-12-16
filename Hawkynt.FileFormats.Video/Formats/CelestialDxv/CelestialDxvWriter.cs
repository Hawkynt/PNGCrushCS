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
  private uint _count;
  private bool _finished;

  private CelestialDxvWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1)
      throw new NotSupportedException("DXV packet copy requires exactly one video stream.");
    var stream = streams[0];
    if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video || stream.Codec != CelestialDxvContainer.Tag
        || stream.Width != 400 || stream.Height != 300 || stream.BitsPerPixel != 8
        || stream.TimeBase.IsKnown || stream.FrameRate.IsKnown || !stream.CodecPrivateData.IsEmpty
        || !stream.ContainerPrivateData.IsEmpty || stream.Language != null || stream.Name != null)
      throw new NotSupportedException("DXV packet copy requires an untimed 400x300 indexed DXV stream.");
    this._output.SetLength(4);
    this._output.Position = 4;
  }

  public static string PrimaryExtension => ".dxv";
  public static string[] FileExtensions => [".dxv"];

  public static CelestialDxvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null || metadata.EncodedBy != null
        || metadata.CreationTime.HasValue || metadata.Duration.HasValue || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0)
      throw new NotSupportedException("DXV has no documented container metadata fields.");
    foreach (var stream in metadata.Streams)
      if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video || stream.Codec != CelestialDxvContainer.Tag
          || stream.Language != null || stream.Name != null)
        throw new NotSupportedException("DXV cannot preserve foreign stream metadata.");
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The DXV writer has already finished.");
    if (packet.StreamIndex != 0 || packet.Data.IsEmpty || packet.Data.Length > CelestialDxvContainer.MaximumCompressedFrameSize
        || packet.PresentationTimestamp.HasValue
        || packet.DecodeTimestamp.HasValue || packet.Duration.HasValue || !packet.IsKeyFrame
        || packet.FragmentOffsets != null || !packet.ContainerPrivateData.IsEmpty)
      throw new InvalidDataException("DXV requires a nonempty independent frame without timing or extra packet metadata.");
    if (this._count == uint.MaxValue)
      throw new InvalidDataException("DXV cannot represent another frame.");

    Span<byte> size = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)packet.Data.Length);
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
    BinaryPrimitives.WriteUInt32LittleEndian(this._output.GetBuffer().AsSpan(0, 4), this._count);
    return this._output.ToArray();
  }
}
