using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Sks;

/// <summary>Writes the documented SK10 index layout for native SKS packets and test fixtures.</summary>
/// <remarks>na_game_tool 0.6.0 reads its output (SksNativePacketFixtureDecodesInNihav). No generic
/// JPEG encoder or non-SKS stream is accepted.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class SksWriter : IVideoContainerWriter<SksWriter> {

  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("sks ");
  private const uint _INDEX_PADDING = 0xCDCDCDCD;
  private readonly MediaStreamInfo _stream;
  private readonly uint _rate;
  private readonly byte[] _privateData;
  private readonly MemoryStream _payload = new();
  private readonly List<int> _sizes = [];
  private bool _finished;

  private SksWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("SKS carries exactly one video stream at index zero.");

    var stream = streams[0];
    if (!stream.Codec.EqualsIgnoringCase(_CODEC))
      throw new NotSupportedException("SKS requires native SKS packets, not ordinary Motion JPEG or other codecs.");
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue)
      throw new NotSupportedException("SKS requires positive JPEG dimensions fitting in 16 bits.");
    if (!stream.CodecPrivateData.IsEmpty || stream.Language != null || stream.Name != null)
      throw new NotSupportedException("SKS has no documented codec-private data, language or stream name field.");
    if (stream.ContainerPrivateData.Length is not (0 or 20))
      throw new NotSupportedException("SKS container-private data must be the 20 bytes from its header and index trailer.");
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null || metadata.EncodedBy != null
        || metadata.CreationTime != null || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0
        || metadata.Streams.Count > 1)
      throw new NotSupportedException("SKS has no documented descriptive metadata or additional stream fields.");
    if (metadata.Streams.Count == 1) {
      var entry = metadata.Streams[0];
      if (entry.Index != 0 || entry.Kind != MediaStreamKind.Video || !entry.Codec.EqualsIgnoringCase(_CODEC)
          || entry.Language != null || entry.Name != null)
        throw new NotSupportedException("SKS cannot represent the supplied stream metadata.");
    }

    var rate = stream.FrameRate.IsKnown ? stream.FrameRate
      : new Rational(stream.TimeBase.Denominator, stream.TimeBase.Numerator);
    if (rate.Numerator <= 0 || rate.Denominator <= 0 || rate.Numerator % rate.Denominator != 0
        || rate.Numerator / rate.Denominator > uint.MaxValue)
      throw new NotSupportedException("SKS requires a positive integer frame rate fitting in 32 bits.");
    this._rate = (uint)(rate.Numerator / rate.Denominator);
    if (stream.TimeBase.IsKnown && (stream.TimeBase.Numerator <= 0 || stream.TimeBase.Denominator <= 0
        || (Int128)stream.TimeBase.Numerator * this._rate != stream.TimeBase.Denominator))
      throw new NotSupportedException("SKS timestamps use one tick per frame.");

    this._stream = stream;
    this._privateData = stream.ContainerPrivateData.ToArray();
  }

  public static string PrimaryExtension => ".sks";
  public static string[] FileExtensions => [".sks"];

  public static SksWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The SKS writer has already been finished.");
    if (packet.StreamIndex != 0)
      throw new InvalidDataException("SKS has only video stream zero.");
    var index = this._sizes.Count;
    if ((packet.PresentationTimestamp is { } pts && pts != index)
        || (packet.DecodeTimestamp is { } dts && dts != index)
        || (packet.Duration is { } duration && duration != 1) || !packet.IsKeyFrame)
      throw new InvalidDataException("SKS requires sequential independent frames of one tick each.");
    if (!packet.ContainerPrivateData.IsEmpty || packet.Fragments.Count != 1 || packet.Fragments[0] != 0)
      throw new NotSupportedException("SKS has no documented packet-private data or fragment table.");
    if (packet.Data.Length < 4 || packet.Data.Span[0] != 0xFF || packet.Data.Span[1] != 0xD8)
      throw new InvalidDataException("SKS requires a JPEG-coded picture.");
    if (40L + 8L * (index + 1L) + this._payload.Length + packet.Data.Length > int.MaxValue)
      throw new InvalidDataException("The SKS file would exceed the supported in-memory size.");

    this._payload.Write(packet.Data.Span);
    this._sizes.Add(packet.Data.Length);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The SKS writer has already been finished.");
    this._finished = true;

    var headerSize = checked(40 + 8 * this._sizes.Count);
    var totalSize = checked(headerSize + (int)this._payload.Length);
    if (this._privateData.Length != 0 && BinaryPrimitives.ReadUInt32LittleEndian(this._privateData.AsSpan(12)) != (uint)totalSize)
      throw new NotSupportedException("SKS original total-size field does not match canonical packed file size; its convention is unverified.");

    var file = new byte[totalSize];
    "SK10"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)this._stream.Width);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), (uint)this._stream.Height);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), this._rate);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), (uint)this._sizes.Count);
    if (this._privateData.Length != 0) {
      this._privateData.AsSpan(0, 12).CopyTo(file.AsSpan(20));
      this._privateData.AsSpan(16, 4).CopyTo(file.AsSpan(headerSize - 4));
    } else
      // The index padding of the original files; na_game_tool refuses a file without it.
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(headerSize - 4), _INDEX_PADDING);

    var offset = headerSize;
    for (var i = 0; i < this._sizes.Count; ++i) {
      var entry = file.AsSpan(32 + 8 * i, 8);
      BinaryPrimitives.WriteUInt32LittleEndian(entry, (uint)offset);
      BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], (uint)this._sizes[i]);
      offset += this._sizes[i];
    }
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(headerSize - 8), (uint)totalSize);
    this._payload.GetBuffer().AsSpan(0, (int)this._payload.Length).CopyTo(file.AsSpan(headerSize));
    return file;
  }
}
