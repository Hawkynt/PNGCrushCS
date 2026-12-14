using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Cine;

/// <summary>Writes indexed Cine images, preserving original camera metadata on packet-copy remux.</summary>
// No successful independent writer validation has yet been recorded.
[VerifiedBy(ConformanceOracle.None)]
public sealed class CineWriter : IVideoContainerWriter<CineWriter> {

  private readonly byte[] _prefix;
  private readonly int _indexEntrySize;
  private readonly int? _originalCount;
  private readonly long? _rawFrameLength;
  private readonly MemoryStream _body = new();
  private readonly List<long> _offsets = [];
  private bool _finished;

  private CineWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Cine requires exactly one video stream at index zero.");

    var stream = streams[0];
    if (stream.Codec != CineContainer.RawCodec && stream.Codec != CineContainer.LeadCodec)
      throw new NotSupportedException($"Cine cannot carry codec '{stream.Codec}'.");

    if (!stream.ContainerPrivateData.IsEmpty) {
      var original = CineContainer.ReadHeader(stream.ContainerPrivateData);
      var originalStream = CineContainer.Streams(original)[0];
      if (originalStream.Width != stream.Width || originalStream.Height != stream.Height
          || originalStream.Codec != stream.Codec || originalStream.BitsPerPixel != stream.BitsPerPixel
          || originalStream.TimeBase != stream.TimeBase
          || !originalStream.CodecPrivateData.Span.SequenceEqual(stream.CodecPrivateData.Span))
        throw new NotSupportedException("Cine packet-copy remux requires unchanged stream geometry, timing and codec configuration.");

      this._prefix = stream.ContainerPrivateData.ToArray();
      this._indexEntrySize = original.Version == 0 ? 4 : 8;
      this._originalCount = original.FrameCount;
      return;
    }

    var description = stream.CodecPrivateData.Span;
    if (stream.Codec != CineContainer.RawCodec || description.Length != 20
        || CineContainer._U32(description, 4) != 0)
      throw new NotSupportedException("New Cine streams require uncompressed mono or Bayer pixels (CreateRawStream).");
    var depth = CineContainer._U16(description, 2);
    var cfa = CineContainer._U32(description, 8);
    var compression = CineContainer._U16(description, 0);
    if (depth is not (8 or 16) || cfa is not (0 or 3 or 4 or 5 or 6)
        || compression != (cfa == 0 ? 0 : 2) || stream.BitsPerPixel != depth
        || stream.Width <= 0 || stream.Height <= 0
        || stream.TimeBase.Numerator != 1 || stream.TimeBase.Denominator is <= 0 or > uint.MaxValue)
      throw new NotSupportedException("New Cine streams require valid 8/16-bit mono/Bayer geometry and integer frame rate.");

    this._rawFrameLength = (long)stream.Width * stream.Height * (depth / 8);
    if (this._rawFrameLength > int.MaxValue)
      throw new NotSupportedException("A Cine frame exceeds the managed packet size limit.");
    this._prefix = _BuildHeader(stream, metadata, (uint)this._rawFrameLength.Value);
    this._indexEntrySize = 8;
  }

  public static string PrimaryExtension => ".cine";
  public static string[] FileExtensions => [".cine"];

  public static CineWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Cine writer has already been finished.");
    var frame = this._offsets.Count;
    if (packet.StreamIndex != 0 || (packet.PresentationTimestamp is { } pts && pts != frame)
        || (packet.DecodeTimestamp is { } dts && dts != frame))
      throw new InvalidDataException("Cine packets must be in consecutive frame order in stream zero.");
    if (this._originalCount is { } count && frame >= count)
      throw new InvalidDataException("Cine packet-copy remux cannot add frames to camera metadata.");
    if (packet.Data.IsEmpty || this._rawFrameLength is { } expected && packet.Data.Length != expected)
      throw new InvalidDataException("Invalid Cine frame payload length.");

    this._offsets.Add(this._body.Position);
    ContainerWriterTools.WriteUInt32LittleEndian(this._body, checked((uint)packet.ContainerPrivateData.Length + 8));
    this._body.Write(packet.ContainerPrivateData.Span);
    ContainerWriterTools.WriteUInt32LittleEndian(this._body, (uint)packet.Data.Length);
    this._body.Write(packet.Data.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Cine writer has already been finished.");
    this._finished = true;
    var count = this._offsets.Count;
    if (count == 0 || this._originalCount is { } original && count != original)
      throw new InvalidDataException("Cine needs at least one frame and remux must retain the original frame count.");
    if (this._originalCount == null) {
      BinaryPrimitives.WriteUInt32LittleEndian(this._prefix.AsSpan(12), (uint)count);
      BinaryPrimitives.WriteUInt32LittleEndian(this._prefix.AsSpan(20), (uint)count);
    }
    var imageStart = checked(this._prefix.Length + count * this._indexEntrySize);
    using var output = new MemoryStream(checked(imageStart + (int)this._body.Length));
    output.Write(this._prefix);
    foreach (var relative in this._offsets) {
      var absolute = (ulong)(imageStart + relative);
      if (this._indexEntrySize == 4)
        ContainerWriterTools.WriteUInt32LittleEndian(output, checked((uint)absolute));
      else
        ContainerWriterTools.WriteUInt64LittleEndian(output, absolute);
    }
    this._body.Position = 0;
    this._body.CopyTo(output);
    return output.ToArray();
  }

  private static byte[] _BuildHeader(MediaStreamInfo stream, VideoMetadata metadata, uint frameLength) {
    const int bitmap = 44;
    const int setup = bitmap + 40;
    // Include all fields traversed by FFmpeg's Cine demuxer, even those it treats as optional metadata.
    const int setupLength = 0x1B00;
    var result = new byte[setup + setupLength];
    var description = stream.CodecPrivateData.Span;
    var compression = CineContainer._U16(description, 0);
    var depth = CineContainer._U16(description, 2);
    var rate = (uint)stream.TimeBase.Denominator;

    "CI"u8.CopyTo(result);
    _U16(result, 2, 44);
    _U16(result, 4, compression);
    _U16(result, 6, 1);
    _U32(result, 24, bitmap);
    _U32(result, 28, setup);
    _U32(result, 32, (uint)result.Length);
    if (metadata.CreationTime is { } creation) {
      var seconds = creation.ToUnixTimeSeconds();
      if (seconds < 0 || seconds > uint.MaxValue)
        throw new NotSupportedException("Cine TIME64 cannot represent the supplied creation time.");
      var fraction = ((ulong)(creation.UtcDateTime.Ticks % TimeSpan.TicksPerSecond) << 32)
        / (ulong)TimeSpan.TicksPerSecond;
      _U32(result, 36, (uint)fraction & 0xFFFFFFFCu);
      _U32(result, 40, (uint)seconds);
    }
    _U32(result, bitmap, 40);
    _U32(result, bitmap + 4, (uint)stream.Width);
    _U32(result, bitmap + 8, (uint)stream.Height);
    _U16(result, bitmap + 12, 1);
    _U16(result, bitmap + 14, depth);
    _U32(result, bitmap + 20, frameLength);

    _U16(result, setup, (ushort)Math.Min(rate, ushort.MaxValue));
    _U16(result, setup + 140, 0x5453);
    _U16(result, setup + 142, setupLength);
    _U32(result, setup + 0x2F8, CineContainer._U32(description, 16));
    _U32(result, setup + 0x300, rate);
    _U32(result, setup + 0x328, CineContainer._U32(description, 8));
    _U32(result, setup + 0x354, 0x3F800000);
    _U32(result, setup + 0x358, 0x3F800000);
    _U32(result, setup + 0x380, CineContainer._U32(description, 12));
    return result;
  }

  private static void _U16(Span<byte> data, int offset, ushort value)
    => BinaryPrimitives.WriteUInt16LittleEndian(data[offset..], value);

  private static void _U32(Span<byte> data, int offset, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
}
