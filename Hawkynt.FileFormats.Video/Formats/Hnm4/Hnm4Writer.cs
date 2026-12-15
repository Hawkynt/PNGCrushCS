using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using FileFormat.Core;

namespace FileFormat.Hnm4;

/// <summary>Packet-copy muxer for Cryo HNM4; does not encode pictures or sound.</summary>
public sealed class Hnm4Writer : IVideoContainerWriter<Hnm4Writer> {

  private readonly MemoryStream _output = new();
  private long _superchunkStart = -1;
  private byte _flags;
  private uint _frameCount;
  private bool _hasFrame;
  private bool _finished;
  private readonly bool _audio;
  private readonly ReadOnlyMemory<byte> _index;
  private readonly ReadOnlyMemory<byte> _indexDigest;
  private readonly uint _tableOffset;

  private Hnm4Writer(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 ||
        streams[0].Kind != MediaStreamKind.Video || streams[0].Codec != Hnm4Container.VideoCodec)
      throw new NotSupportedException("HNM4 requires an HNM4 video stream and optional HNMS audio.");
    var video = streams[0];
    if (video.Width is < 256 or > 640 || video.Height is < 150 or > 480)
      throw new NotSupportedException("HNM4 picture dimensions are unsupported.");
    if (video.TimeBase != new Rational(1, 24))
      throw new NotSupportedException("HNM4 packet copying requires its 24 fps time base.");
    if (video.ContainerPrivateData.Length < Hnm4Container.HeaderSize ||
        Hnm4Container.MatchesSignature(video.ContainerPrivateData.Span) != true)
      throw new NotSupportedException("HNM4 packet copying requires an original HNM4 header.");
    this._audio = streams.Count == 2;
    if (this._audio && (streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio ||
        streams[1].Codec != Hnm4Container.AudioCodec || streams[1].TimeBase != new Rational(1, 24)))
      throw new NotSupportedException("HNM4 supports only its original HNMS sound stream.");
    var header = video.ContainerPrivateData[..Hnm4Container.HeaderSize].ToArray();
    this._tableOffset = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20));
    if (this._tableOffset != 0) {
      var indexStart = Hnm4Container.HeaderSize + Hnm4Container.IndexDigestSize;
      if (video.ContainerPrivateData.Length <= indexStart || this._tableOffset < Hnm4Container.HeaderSize)
        throw new NotSupportedException("HNM4 indexed packet copying requires the original TAB and layout digest.");
      this._indexDigest = video.ContainerPrivateData.Slice(Hnm4Container.HeaderSize, Hnm4Container.IndexDigestSize);
      this._index = video.ContainerPrivateData[indexStart..];
    } else if (video.ContainerPrivateData.Length != Hnm4Container.HeaderSize)
      throw new NotSupportedException("Unrecognized HNM4 stream private data.");
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)video.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)video.Height);
    this._output.Write(header);
  }

  public static string PrimaryExtension => ".hnm";
  public static string[] FileExtensions => [".hnm"];

  public static Hnm4Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The HNM4 writer has already finished.");
    var bytes = packet.Data.Span;
    var framing = packet.ContainerPrivateData.Span;
    if (bytes.Length < Hnm4Container.ChunkHeaderSize || bytes.Length != Hnm4Container.Length(bytes) ||
        framing.Length != 2 || framing[1] > 1)
      throw new InvalidDataException("HNM4 packet requires its original chunk header and superchunk framing.");
    var type = Hnm4Container.Type(bytes);
    var isFrame = type is 0x5a49 or 0x5549 or 0x5649;
    if (type == 0x4453 ? !this._audio || packet.StreamIndex != 1 :
        packet.StreamIndex != 0 || type is not (0x4c50 or 0x5a49 or 0x5549 or 0x5649))
      throw new NotSupportedException($"Unsupported HNM4 packet type 0x{type:X4} or stream index.");
    if (packet.PresentationTimestamp != this._frameCount || packet.DecodeTimestamp != this._frameCount)
      throw new InvalidDataException("HNM4 packets must keep their original consecutive frame slots.");
    if (isFrame && this._hasFrame)
      throw new InvalidDataException("Multiple pictures in an HNM4 superchunk.");
    if (this._superchunkStart < 0) {
      this._superchunkStart = this._output.Position;
      this._flags = framing[0];
      this._output.Write(new byte[4]);
    }
    if (this._flags != framing[0] ||
        this._output.Position - this._superchunkStart + bytes.Length > Hnm4Container.MaximumChunkSize)
      throw new InvalidDataException("Invalid HNM4 superchunk flags or length.");
    this._hasFrame |= isFrame;
    this._output.Write(bytes);
    if (framing[1] == 1) {
      var end = this._output.Position;
      var size = (uint)(end - this._superchunkStart);
      var header = this._output.GetBuffer().AsSpan((int)this._superchunkStart, 4);
      BinaryPrimitives.WriteUInt32LittleEndian(header, size | ((uint)this._flags << 24));
      if (this._hasFrame)
        ++this._frameCount;
      this._hasFrame = false;
      this._superchunkStart = -1;
    }
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The HNM4 writer has already finished.");
    if (this._superchunkStart >= 0)
      throw new InvalidDataException("Unfinished HNM4 superchunk.");
    this._finished = true;
    var header = this._output.GetBuffer().AsSpan(0, Hnm4Container.HeaderSize);
    if (this._tableOffset != 0) {
      if (this._output.Length != this._tableOffset ||
          this._frameCount != BinaryPrimitives.ReadUInt32LittleEndian(header[16..]) ||
          !SHA256.HashData(this._output.GetBuffer().AsSpan(0, (int)this._output.Length)).AsSpan().SequenceEqual(this._indexDigest.Span))
        throw new NotSupportedException("HNM4 TAB cannot be safely reused after changing the indexed bytes.");
      this._output.Write(this._index.Span);
    } else {
      BinaryPrimitives.WriteUInt32LittleEndian(header[12..], (uint)this._output.Length);
      BinaryPrimitives.WriteUInt32LittleEndian(header[16..], this._frameCount);
    }
    return this._output.ToArray();
  }
}
