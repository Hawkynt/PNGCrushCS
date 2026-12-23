using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mods;

/// <summary>Packet-copy writer for already coded Nintendo DS Mobiclip records.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class ModsWriter : IVideoContainerWriter<ModsWriter> {

  private readonly MemoryStream _output = new();
  private readonly List<(uint Frame, uint Offset)> _keys = [];
  private readonly MediaStreamInfo _stream;
  private readonly uint _fps;
  private readonly byte _version;
  private readonly ReadOnlyMemory<byte> _audioHeader;
  private readonly ReadOnlyMemory<byte> _codebooks;
  private uint _frameCount;
  private uint _maxRecord;
  private bool _finished;

  private ModsWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    // A second, audio stream is accepted only as the reader's view of the audio inside the records.
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || (streams.Count == 2 && (streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio || streams[0].ContainerPrivateData.IsEmpty)))
      throw new NotSupportedException("MODS requires one combined Mobiclip stream; independent audio or other streams cannot be muxed.");
    this._stream = streams[0];
    if (this._stream.Codec != ModsContainer.Codec)
      throw new NotSupportedException($"MODS requires Mobiclip (MOBI), not {this._stream.Codec}.");
    if (!this._stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("MODS has no representation for separate Mobiclip codec configuration.");
    if (this._stream.Width <= 0 || this._stream.Height <= 0)
      throw new NotSupportedException("MODS requires positive picture dimensions.");

    var rate = this._stream.FrameRate.IsKnown ? this._stream.FrameRate
      : new Rational(this._stream.TimeBase.Denominator, this._stream.TimeBase.Numerator);
    if (rate.Numerator <= 0 || rate.Denominator <= 0)
      throw new NotSupportedException("MODS requires a positive frame rate.");
    var scaled = (Int128)rate.Numerator * ModsContainer.FpsScale;
    if (scaled % rate.Denominator != 0 || scaled / rate.Denominator > uint.MaxValue)
      throw new NotSupportedException("MODS frame rate must be exactly representable in unsigned 8.24 fixed point.");
    this._fps = (uint)(scaled / rate.Denominator);
    var timeBase = this._stream.TimeBase;
    if (timeBase.IsKnown && (Int128)timeBase.Numerator * this._fps != (Int128)timeBase.Denominator * ModsContainer.FpsScale)
      throw new NotSupportedException("MODS timestamps must be expressed in frame ticks.");

    this._output.SetLength(ModsContainer.HeaderSize);
    this._output.Position = ModsContainer.HeaderSize;
    var state = this._stream.ContainerPrivateData;
    if (state.IsEmpty) {
      this._audioHeader = new byte[8];
      this._version = (byte)'3';
      this._output.Write("HE\0\0"u8);
    } else {
      if (state.Length < 13)
        throw new InvalidDataException("Invalid MODS stream private data.");
      var prefixSize = ModsContainer.Read32(state.Span, 8);
      if (prefixSize > state.Length - 13)
        throw new InvalidDataException("Invalid MODS private header length.");
      this._audioHeader = state[..8];
      this._version = state.Span[12];
      if (this._version != (byte)'2' && this._version != (byte)'3')
        throw new InvalidDataException("Invalid MODS private version.");
      this._output.Write(state.Span.Slice(13, (int)prefixSize));
      this._codebooks = state[(13 + (int)prefixSize)..];
    }

    if ((this._output.Position & 3) != 0)
      throw new NotSupportedException("MODS first frame must start on a four-byte boundary.");
  }

  public static string PrimaryExtension => ".mods";
  public static string[] FileExtensions => [".mods"];

  public static ModsWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The MODS writer has already been finished.");
    if (packet.StreamIndex != 0)
      throw new InvalidDataException("MODS cannot write independent audio or other streams; its audio travels inside the stream-0 records.");
    if (packet.FragmentOffsets is { } fragments && (fragments.Count != 1 || fragments[0] != 0))
      throw new InvalidDataException("MODS has no representation for fragmented packets.");
    if (packet.Data.Length is <= 0 or > 0x3FFFF || (packet.Data.Length & 3) != 0)
      throw new InvalidDataException("MODS packet size must be nonzero, four-byte aligned and fit in 18 bits.");
    if ((packet.PresentationTimestamp is { } pts && pts != this._frameCount)
        || (packet.DecodeTimestamp is { } dts && dts != this._frameCount)
        || (packet.Duration is { } duration && duration != 1))
      throw new InvalidDataException("MODS packets must have contiguous frame timestamps starting at zero.");
    if (this._frameCount == 0 && !packet.IsKeyFrame)
      throw new InvalidDataException("MODS must start with an indexed keyframe.");

    var blocks = packet.ContainerPrivateData.IsEmpty ? 0
      : packet.ContainerPrivateData.Length == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(packet.ContainerPrivateData.Span)
      : throw new InvalidDataException("MODS packet private data must be a two-byte audio block count.");
    if (blocks > 0x3FFF || (blocks != 0 && BinaryPrimitives.ReadUInt16LittleEndian(this._audioHeader.Span) == 0))
      throw new InvalidDataException("Invalid MODS audio block count for this stream.");

    if (packet.IsKeyFrame)
      this._keys.Add((this._frameCount, (uint)this._output.Position));
    this._Write32(((uint)packet.Data.Length << 14) | (uint)blocks);
    this._output.Write(packet.Data.Span);
    this._maxRecord = Math.Max(this._maxRecord, (uint)packet.Data.Length + 4);
    ++this._frameCount;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The MODS writer has already been finished.");
    if (this._frameCount == 0)
      throw new InvalidDataException("MODS needs at least one frame.");

    this._finished = true;
    var audioAt = this._codebooks.IsEmpty ? 0u : (uint)this._output.Position;
    this._output.Write(this._codebooks.Span);
    var indexAt = (uint)this._output.Position;
    foreach (var (frame, offset) in this._keys) {
      this._Write32(frame);
      this._Write32(offset);
    }

    var header = this._output.GetBuffer().AsSpan(0, ModsContainer.HeaderSize);
    "MODSN3\x0A\0"u8.CopyTo(header);
    header[5] = this._version;
    BinaryPrimitives.WriteUInt32LittleEndian(header[8..], this._frameCount);
    BinaryPrimitives.WriteUInt32LittleEndian(header[12..], (uint)this._stream.Width);
    BinaryPrimitives.WriteUInt32LittleEndian(header[16..], (uint)this._stream.Height);
    BinaryPrimitives.WriteUInt32LittleEndian(header[20..], this._fps);
    this._audioHeader.Span.CopyTo(header[24..]);
    BinaryPrimitives.WriteUInt32LittleEndian(header[32..], this._maxRecord);
    BinaryPrimitives.WriteUInt32LittleEndian(header[36..], audioAt);
    BinaryPrimitives.WriteUInt32LittleEndian(header[40..], indexAt);
    BinaryPrimitives.WriteUInt32LittleEndian(header[44..], (uint)this._keys.Count);
    return this._output.ToArray();
  }

  private void _Write32(uint value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
    this._output.Write(bytes);
  }
}
