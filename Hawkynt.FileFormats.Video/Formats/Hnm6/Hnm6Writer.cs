using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Hnm6;

/// <summary>Reassembles existing HNM6 coded packets for remuxing and fixture construction.</summary>
/// <remarks>No external tool has verified this writer. It does not encode compressed pictures or sound.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class Hnm6Writer : IVideoContainerWriter<Hnm6Writer> {

  private readonly MemoryStream _output = new();
  private readonly byte[] _header;
  private readonly bool _riverworld;
  private readonly bool _terminator;
  private readonly bool _audio;
  private readonly int _rate;
  private long _group = -1;
  private uint _frameCount;
  private long _groupStart;
  private byte _groupFlag;
  private bool _hasSound;
  private bool _hasPicture;
  private bool _finished;

  private Hnm6Writer(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0
        || streams[0].Kind != MediaStreamKind.Video || streams[0].Codec != CodecTag.FromCharacters("hnm6"))
      throw new NotSupportedException("HNM6 requires a coded hnm6 video stream at index zero.");

    var video = streams[0];
    var privateHeader = video.ContainerPrivateData.Span;
    this._terminator = privateHeader.Length is (Hnm6Container.HeaderSize + 4) or (Hnm6Container.RiverworldHeaderSize + 4);
    if (this._terminator) {
      if (BinaryPrimitives.ReadUInt32LittleEndian(privateHeader[^4..]) != 0)
        throw new NotSupportedException("HNM6 private header has an invalid end marker.");
      privateHeader = privateHeader[..^4];
    }

    this._header = privateHeader.ToArray();
    if (this._header.Length is not (Hnm6Container.HeaderSize or Hnm6Container.RiverworldHeaderSize)
        || Hnm6Container.MatchesSignature(this._header) != true)
      throw new NotSupportedException("HNM6 packet copy requires the original 64- or 128-byte HNM6 header.");

    this._riverworld = Hnm6Container.IsRiverworld(this._header);
    if (this._riverworld != (this._header.Length == Hnm6Container.RiverworldHeaderSize))
      throw new NotSupportedException("HNM6 Riverworld descriptor does not match the header length.");

    this._rate = Hnm6Container.NominalRate(this._header);
    if (video.Width <= 0 || video.Height <= 0
        || video.Width != BinaryPrimitives.ReadUInt16LittleEndian(this._header.AsSpan(8))
        || video.Height != BinaryPrimitives.ReadUInt16LittleEndian(this._header.AsSpan(10))
        || video.BitsPerPixel != this._header[7] || video.TimeBase != new Rational(1, this._rate))
      throw new NotSupportedException("HNM6 stream geometry or nominal timing does not match its header.");

    this._audio = streams.Count == 2;
    if (this._riverworld && !this._audio)
      throw new NotSupportedException("HNM6 Riverworld requires a SOUN audio stream.");

    if (this._audio) {
      var audio = streams[1];
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio
          || audio.Codec != CodecTag.FromCharacters(this._riverworld ? "SOUN" : "APC ")
          || audio.TimeBase != video.TimeBase)
        throw new NotSupportedException("HNM6 requires matching APC or Riverworld SOUN audio at index one.");
    }

    this._output.Write(this._header);
  }

  public static string PrimaryExtension => ".hnm";

  public static string[] FileExtensions => [".hnm", ".hns"];

  public static Hnm6Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The HNM6 writer has already been finished.");
    var framing = packet.ContainerPrivateData.Span;
    if (framing.Length < 5 || packet.PresentationTimestamp is not { } group
        || group < 0 || packet.DecodeTimestamp != group)
      throw new NotSupportedException("HNM6 packet copy requires the member framing and group timestamps.");

    var sound = framing[..4].SequenceEqual("SOUN"u8);
    var id = Encoding.ASCII.GetString(framing[..2]);
    var video = !sound && Hnm6Container.IsVideo(id);
    if (video ? packet.StreamIndex != 0 : packet.StreamIndex != 1 || !this._audio)
      throw new NotSupportedException($"HNM6 member '{id}' does not belong to stream {packet.StreamIndex}.");

    if (!video && (this._riverworld ? !sound : sound || !Hnm6Container.IsAudio(id)))
      throw new NotSupportedException($"Unsupported HNM6 member '{id}'.");

    if (group != this._group) {
      if (group != this._group + 1)
        throw new NotSupportedException("HNM6 frame group timestamps must be consecutive, starting at zero.");
      this._FinishGroup();
      this._group = group;
      this._groupFlag = framing[4];
      this._groupStart = this._output.Position;
      this._output.Write(new byte[4]);
      this._hasSound = false;
      this._hasPicture = false;
    }

    if (framing[4] != this._groupFlag || this._hasSound)
      throw new InvalidDataException("Inconsistent HNM6 group flags or member after Riverworld sound.");

    if (sound) {
      if (!this._hasPicture || framing.Length != 5)
        throw new InvalidDataException("Riverworld SOUN must follow a picture group.");
      this._PatchGroupSize();
      this._output.Write("SOUN"u8);
      this._WriteUInt32(checked((uint)packet.Data.Length + 8));
      this._output.Write(packet.Data.Span);
      this._hasSound = true;
      return;
    }

    var padding = (4 - (packet.Data.Length & 3)) & 3;
    if (framing.Length != 5 + padding)
      throw new InvalidDataException("HNM6 member padding does not match its payload length.");

    if (video) {
      if (packet.Data.Length < 24)
        throw new InvalidDataException("Truncated HNM6 picture header.");
      var key = Hnm6Container.IsKeyFrame(id, packet.Data.Span);
      if (key != packet.IsKeyFrame || packet.Duration != 1)
        throw new NotSupportedException("HNM6 picture flags or duration do not match its coded packet.");
      this._hasPicture = true;
      ++this._frameCount;
    }

    if (this._output.Position - this._groupStart + 8L + packet.Data.Length + padding > Hnm6Container.GroupSizeMask)
      throw new InvalidDataException("HNM6 frame group exceeds its 24-bit size field.");

    this._WriteUInt32(checked((uint)packet.Data.Length + 8));
    this._output.Write(framing[..4]);
    this._output.Write(packet.Data.Span);
    this._output.Write(framing[5..]);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The HNM6 writer has already been finished.");

    this._FinishGroup();
    if (this._terminator)
      this._WriteUInt32(0);
    this._finished = true;
    BinaryPrimitives.WriteUInt32LittleEndian(this._header.AsSpan(12), checked((uint)this._output.Length));
    BinaryPrimitives.WriteUInt32LittleEndian(this._header.AsSpan(16), this._frameCount);
    this._header.CopyTo(this._output.GetBuffer(), 0);
    return this._output.ToArray();
  }

  private void _FinishGroup() {
    if (this._group < 0)
      return;
    if (this._riverworld) {
      if (!this._hasSound)
        throw new InvalidDataException("HNM6 Riverworld frame group is missing its SOUN chunk.");
    } else
      this._PatchGroupSize();
  }

  private void _PatchGroupSize() {
    var end = this._output.Position;
    var size = end - this._groupStart;
    if (size > Hnm6Container.GroupSizeMask)
      throw new InvalidDataException("HNM6 frame group exceeds its 24-bit size field.");
    this._output.Position = this._groupStart;
    this._WriteUInt32((uint)size | ((uint)this._groupFlag << 24));
    this._output.Position = end;
  }

  private void _WriteUInt32(uint value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
    this._output.Write(bytes);
  }
}
