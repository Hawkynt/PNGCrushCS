using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Ubb2;

/// <summary>Copies UBB2 coded child packets into sequential frame groups; does not encode pictures or sound.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class Ubb2Writer : IVideoContainerWriter<Ubb2Writer> {

  private readonly MemoryStream _output = new();
  private readonly int _streamCount;
  private long _ordinal = -1;
  private int _groupStart;
  private byte _flags;
  private bool _finished;

  private Ubb2Writer(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0
        || streams[0].Kind != MediaStreamKind.Video || streams[0].Codec != Ubb2Container.VideoCodec)
      throw new NotSupportedException("UBB2 requires hnm5 video stream zero and optionally HNDA audio stream one.");
    if (streams.Count == 2 && (streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio
        || streams[1].Codec != Ubb2Container.AudioCodec))
      throw new NotSupportedException("UBB2 only supports its native HNDA audio stream.");

    var video = streams[0];
    var header = video.ContainerPrivateData.Span;
    if (header.Length != Ubb2Container.HeaderSize || Ubb2Container.MatchesSignature(header) != true
        || video.Width <= 0 || video.Height <= 0
        || BinaryPrimitives.ReadUInt16LittleEndian(header[8..]) != video.Width
        || BinaryPrimitives.ReadUInt16LittleEndian(header[10..]) != video.Height)
      throw new NotSupportedException("UBB2 packet copy needs its original 64-byte header and matching dimensions.");

    this._streamCount = streams.Count;
    this._output.Write(header);
  }

  public static string PrimaryExtension => ".ubb";
  public static string[] FileExtensions => [".ubb"];
  public static Ubb2Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("UBB2 writer has already been finished.");
    var framing = packet.ContainerPrivateData.Span;
    var timed = framing.Length == 14;
    var ordinal = timed ? BinaryPrimitives.ReadInt64LittleEndian(framing[6..]) : packet.PresentationTimestamp ?? -1;
    if (framing.Length is not (5 or 6 or 14) || packet.StreamIndex < 0 || packet.StreamIndex >= this._streamCount
        || Ubb2Container.StreamFor(framing.Slice(1, 2)) != packet.StreamIndex
        || packet.DecodeTimestamp != packet.PresentationTimestamp
        || packet.PresentationTimestamp is < 0 || packet.Duration is < 0
        || ordinal < 0 || ordinal > this._ordinal + 1 || ordinal < this._ordinal
        || packet.IsKeyFrame || (!timed && packet.Duration != null))
      throw new InvalidDataException("UBB2 packet requires valid child framing and a contiguous frame group ordinal.");

    var nextGroup = ordinal != this._ordinal;
    var groupSize = nextGroup ? 4L : this._output.Position - this._groupStart;
    if (groupSize + 8 + packet.Data.Length > Ubb2Container.MaximumGroupSize)
      throw new InvalidDataException("UBB2 frame group exceeds its 24-bit size.");
    if (!nextGroup && framing[0] != this._flags)
      throw new InvalidDataException("UBB2 packets in one group disagree on group flags.");

    if (nextGroup) {
      this._CloseGroup();
      this._groupStart = checked((int)this._output.Position);
      this._flags = framing[0];
      this._ordinal = ordinal;
      this._output.Write(new byte[4]);
    }

    Span<byte> child = stackalloc byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(child, (uint)(8 + packet.Data.Length));
    framing.Slice(1, 4).CopyTo(child[4..]);
    this._output.Write(child);
    this._output.Write(packet.Data.Span);
  }

  private void _CloseGroup() {
    if (this._ordinal < 0)
      return;
    var size = (uint)(this._output.Position - this._groupStart);
    BinaryPrimitives.WriteUInt32LittleEndian(this._output.GetBuffer().AsSpan(this._groupStart),
      size | ((uint)this._flags << 24));
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("UBB2 writer has already been finished.");
    this._finished = true;
    this._CloseGroup();
    this._output.Write(new byte[4]);

    var header = this._output.GetBuffer().AsSpan(0, Ubb2Container.HeaderSize);
    BinaryPrimitives.WriteUInt32LittleEndian(header[12..], checked((uint)this._output.Length));
    BinaryPrimitives.WriteUInt32LittleEndian(header[16..], checked((uint)(this._ordinal + 1)));
    BinaryPrimitives.WriteUInt32LittleEndian(header[20..], 0);
    return this._output.ToArray();
  }
}
