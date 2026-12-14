using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Pdv;

/// <summary>Writes a compact PDV index and copies compressed frame packets unchanged.</summary>
/// <remarks>Only the implicit single video stream is representable. The codec, not the muxer,
/// creates intra and XOR payloads. See SPEC.md.</remarks>
// No PDV encoder is registered, so the registry's generic container oracle has nothing to mux and the
// claim stays None; PdvContainerTests and EncoderOracleTests have FFmpeg decode this writer's output directly.
[VerifiedBy(ConformanceOracle.None)]
public sealed class PdvWriter : IVideoContainerWriter<PdvWriter> {

  private readonly MediaStreamInfo _stream;
  private readonly Rational _rate;
  private readonly float _fps;
  private readonly MemoryStream _payload = new();
  private readonly List<uint> _entries = [];
  private bool _finished;

  private PdvWriter(MediaStreamInfo stream) {
    this._stream = stream;
    if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video
        || !stream.Codec.EqualsIgnoringCase(PdvContainer.Tag))
      throw new NotSupportedException("PDV carries only stream zero, coded as PDV video.");
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue
        || stream.BitsPerPixel is not (0 or 1))
      throw new NotSupportedException("PDV needs positive 16-bit dimensions and one-bit monochrome video.");
    if (!stream.CodecPrivateData.IsEmpty || !stream.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("PDV has no stream private-data fields.");

    this._rate = stream.FrameRate.IsKnown ? stream.FrameRate
      : new(stream.TimeBase.Denominator, stream.TimeBase.Numerator);
    this._fps = (float)this._rate.ToDouble();
    if (this._rate.Numerator <= 0 || this._rate.Denominator <= 0
        || !PdvContainer.TryFrameRate(this._fps, out _))
      throw new NotSupportedException("PDV needs a positive representable binary32 frame rate.");
    if (stream.TimeBase.IsKnown && (stream.TimeBase.Numerator <= 0 || stream.TimeBase.Denominator <= 0))
      throw new NotSupportedException("PDV needs a positive input time base.");
  }

  public static string PrimaryExtension => ".pdv";
  public static string[] FileExtensions => [".pdv"];

  public static PdvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1)
      throw new NotSupportedException("PDV carries exactly one video stream; audio and other streams are not supported.");
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null
        || metadata.EncodedBy != null || metadata.CreationTime != null
        || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0
        || streams[0].Language != null || streams[0].Name != null)
      throw new NotSupportedException("PDV has no descriptive metadata fields.");
    foreach (var item in metadata.Streams)
      if (item.Language != null || item.Name != null)
        throw new NotSupportedException("PDV has no stream name or language fields.");
    return new(streams[0]);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The PDV writer has already been finished.");
    if (packet.StreamIndex != 0 || packet.Data.IsEmpty)
      throw new InvalidDataException("PDV packets must be nonempty and belong to stream zero.");
    if (this._entries.Count >= ushort.MaxValue || this._payload.Length + packet.Data.Length > PdvContainer.MaxOffset)
      throw new InvalidDataException("PDV frame count or payload offset exceeds its wire limit.");

    var type = packet.IsKeyFrame ? 1 : 2;
    if (!packet.ContainerPrivateData.IsEmpty) {
      if (packet.ContainerPrivateData.Length != 1)
        throw new InvalidDataException("PDV frame type must occupy one private byte.");
      type = packet.ContainerPrivateData.Span[0];
    }
    if (type is < 1 or > 3 || ((type & 1) != 0) != packet.IsKeyFrame)
      throw new InvalidDataException("PDV frame type disagrees with its key-frame flag.");
    if (packet.PresentationTimestamp is { } pts && !this._MatchesTime(pts, this._entries.Count)
        || packet.DecodeTimestamp is { } dts && !this._MatchesTime(dts, this._entries.Count)
        || packet.Duration is { } duration && !this._MatchesTime(duration, 1))
      throw new InvalidDataException("PDV can represent only consecutive constant-rate frame timestamps.");

    this._entries.Add(((uint)this._payload.Length << 2) | (uint)type);
    this._payload.Write(packet.Data.Span);
  }

  private bool _MatchesTime(long ticks, int frame) {
    var timeBase = this._stream.TimeBase;
    if (!timeBase.IsKnown)
      return ticks == frame;
    // BigInteger avoids overflow even for a malicious caller's 64-bit time base.
    return (System.Numerics.BigInteger)ticks * timeBase.Numerator * this._rate.Numerator
      == (System.Numerics.BigInteger)frame * timeBase.Denominator * this._rate.Denominator;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The PDV writer has already been finished.");
    this._finished = true;

    var headerSize = PdvContainer.HeaderSize + 4 * (this._entries.Count + 1);
    var result = new byte[headerSize + (int)this._payload.Length];
    var header = result.AsSpan();
    PdvContainer.Magic.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header[16..], (ushort)this._entries.Count);
    BinaryPrimitives.WriteInt32LittleEndian(header[20..], BitConverter.SingleToInt32Bits(this._fps));
    BinaryPrimitives.WriteUInt16LittleEndian(header[24..], (ushort)this._stream.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[26..], (ushort)this._stream.Height);
    for (var i = 0; i < this._entries.Count; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(header[(PdvContainer.HeaderSize + 4 * i)..], this._entries[i]);
    BinaryPrimitives.WriteUInt32LittleEndian(header[(headerSize - 4)..], (uint)this._payload.Length << 2);
    this._payload.GetBuffer().AsSpan(0, (int)this._payload.Length).CopyTo(header[headerSize..]);
    this._payload.Dispose();
    return result;
  }
}
