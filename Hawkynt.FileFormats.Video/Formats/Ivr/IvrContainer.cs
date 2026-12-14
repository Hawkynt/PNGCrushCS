using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.RealMedia;

namespace FileFormat.Ivr;

/// <summary>A typed recording or stream property, retaining its original value bytes.</summary>
public sealed record IvrProperty(byte Type, string Key, ReadOnlyMemory<byte> Value, ReadOnlyMemory<byte>? KeyBytes = null);

/// <summary>Reads RealPlayer IVR recording headers and lazily walks their RealMedia packets.</summary>
[FormatMagicBytes([0x2E, 0x52, 0x45, 0x43])]
[FormatMagicBytes([0x2E, 0x52, 0x31, 0x4D, 0, 1, 1])]
public sealed class IvrContainer : IVideoContainerReader<IvrContainer> {

  private readonly RealMediaContainer _media;

  private IvrContainer(RealMediaContainer media, IvrProperty[] properties, IvrProperty[][] streamProperties) {
    this._media = media;
    this.Properties = properties;
    this.StreamProperties = streamProperties;
  }

  /// <summary>Recording-level properties in wire order, including unrecognized types.</summary>
  public IReadOnlyList<IvrProperty> Properties { get; }

  /// <summary>The original properties of each stream, in declaration order.</summary>
  public IReadOnlyList<IReadOnlyList<IvrProperty>> StreamProperties { get; }

  public static string PrimaryExtension => ".ivr";
  public static string[] FileExtensions => [".ivr"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.StartsWith(".REC"u8) || header.StartsWith(".R1M\0\x01\x01"u8) ? true : null;

  public static IvrContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static IvrContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var reader = new _Cursor(data);
    if (reader.Take(4).Span.SequenceEqual(".R1M"u8)) {
      if (!reader.Take(3).Span.SequenceEqual(new byte[] { 0, 1, 1 }))
        throw new InvalidDataException("Unsupported IVR collection version.");
      reader.Take(reader.U32());
      reader.Take(5);
      ulong last = 0;
      while (reader.U64() is var offset && offset != 0) {
        if (offset >= (ulong)data.Length)
          throw new InvalidDataException("IVR collection entry offset is outside the file.");
        last = offset;
      }
      if (last == 0)
        throw new InvalidDataException("IVR collection has no recording.");
      reader.Seek(last);
      reader.Expect(1);
      reader.Take(reader.U32());
      reader.Expect(2);
      reader.Take(16);
    } else
      reader.Seek(0);

    var recordStart = reader.Position;
    if (!reader.Take(4).Span.SequenceEqual(".REC"u8))
      throw new InvalidDataException("Missing IVR recording signature.");
    reader.Expect(0);
    var properties = reader.Properties();
    var count = _Integer(properties, "StreamCount");
    if (count is null or 0 or > 65536 || count > (uint)(data.Length - reader.Position) / 5)
      throw new InvalidDataException("Invalid IVR StreamCount.");

    var streams = new MediaStreamInfo[(int)count.Value];
    var streamProperties = new IvrProperty[streams.Length][];
    var streamMetadata = new MediaStreamMetadata[streams.Length];
    var numbers = new int[streams.Length];
    var video = new bool[streams.Length];
    uint maxDuration = 0;

    for (var i = 0; i < streams.Length; ++i) {
      reader.Expect(1);
      var entries = streamProperties[i] = reader.Properties();
      var opaque = entries.FirstOrDefault(p => p.Type == 4 && p.Key == "OpaqueData")?.Value ?? default;
      if (opaque.Span.StartsWith("MLTI"u8))
        opaque = _SingleDescription(opaque, i);
      var mime = _String(entries, "MimeType") ?? "";
      if (opaque.Length >= 8 && opaque.Span[4..8].SequenceEqual("VIDO"u8))
        mime = "video/x-pn-realvideo";
      else if (opaque.Length >= 4 && opaque.Span[..3].SequenceEqual(".ra"u8) && opaque.Span[3] == 0xFD)
        mime = "audio/x-pn-realaudio";
      var stream = streams[i] = RealMediaReader.DescribeStream(i, _String(entries, "StreamName"), mime, opaque);
      streamMetadata[i] = new(i, stream.Kind, stream.Codec, stream.Language, stream.Name);
      numbers[i] = i;
      video[i] = stream.Kind == MediaStreamKind.Video;
      maxDuration = Math.Max(maxDuration, _Integer(entries, "Duration") ?? 0);
    }

    reader.Expect(6);
    reader.Take(12);
    var relative = reader.U64();
    if (relative > (ulong)(data.Length - recordStart) || relative < (ulong)(reader.Position - recordStart))
      throw new InvalidDataException("Invalid IVR packet section offset.");
    reader.Seek((ulong)recordStart + relative);
    reader.Expect(8);
    reader.Take(8);
    var duration = _Integer(properties, "Duration") ?? maxDuration;
    var media = new RealMediaContainer {
      File = data,
      DataStart = reader.Position,
      DataEnd = data.Length,
      StreamInfos = streams,
      StreamIndexByNumber = numbers,
      IsVideoByNumber = video,
      FileMetadata = new() {
        Title = _String(properties, "Title"),
        Artist = _String(properties, "Author"),
        Duration = duration == 0 ? null : TimeSpan.FromMilliseconds(duration),
        Streams = streamMetadata,
        TextEntries = properties.Where(p => p.Type == 5).Select(p => new TextMetadataEntry(p.Key, _Text(p.Value))).ToArray(),
      },
    };
    return new(media, properties, streamProperties);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(IvrContainer container) => container._media.StreamInfos;
  public static VideoMetadata Metadata(IvrContainer container) => container._media.FileMetadata;

  public static IEnumerable<CodedPacket> ReadPackets(IvrContainer container)
    => _MarkKeyFrames(container, RealMediaContainer.WalkPackets(container._media, _Packets(container._media), null, strict: true));

  public static IEnumerable<CodedPacket> ReadPackets(IvrContainer container, int streamIndex)
    => _MarkKeyFrames(container, RealMediaContainer.WalkPackets(container._media, _Packets(container._media), streamIndex, strict: true));

  /// <summary>Marks RealVideo 3/4 intra pictures as key frames from their picture header.</summary>
  /// <remarks>
  /// The IVR packet record has no documented key-frame flag (its four flag bytes are skipped by
  /// FFmpeg as well), so the picture type is taken from the frame itself the way FFmpeg's
  /// <c>rv34_parser.c</c> does: two bits at bit 3 (RV30) or bit 5 (RV40) of the first slice header
  /// byte, where 0 and 1 are intra pictures. A recording that starts or ends mid-picture loses
  /// that picture, as FFmpeg's demuxer does. FFmpeg's IVR demuxer returns only the first picture of
  /// a multi-picture (type 3) element and skips the rest of the record; this reader returns them all.
  /// </remarks>
  private static IEnumerable<CodedPacket> _MarkKeyFrames(IvrContainer container, IEnumerable<CodedPacket> rawPackets) {
    var streams = container._media.StreamInfos;
    var last = new long?[streams.Count];
    foreach (var raw in rawPackets) {
      // The second and later pictures of a multi-picture element share their record's timestamp,
      // which is the one FFmpeg gives the first of them as well.
      var packet = raw.PresentationTimestamp is null ? raw with { PresentationTimestamp = last[raw.StreamIndex] } : raw;
      last[raw.StreamIndex] = packet.PresentationTimestamp;
      var codec = streams[packet.StreamIndex].Codec;
      var shift = codec == _RV40 ? 5 : codec == _RV30 ? 3 : -1;
      if (shift < 0 || packet.Data.IsEmpty) {
        yield return packet;
        continue;
      }
      yield return packet with { IsKeyFrame = ((packet.Data.Span[0] >> shift) & 3) <= 1 };
    }
  }

  private static readonly CodecTag _RV30 = CodecTag.FromCharacters("RV30");
  private static readonly CodecTag _RV40 = CodecTag.FromCharacters("RV40");

  private static IEnumerable<RealMediaPacket> _Packets(RealMediaContainer media) {
    var reader = new _Cursor(media.File);
    reader.Seek((ulong)media.DataStart);
    while (true) {
      switch (reader.Byte()) {
        case 7:
          if (reader.U64() == 0)
            yield break;
          continue;
        case 2:
          var timestamp = reader.U32();
          var index = reader.U16();
          if (index >= media.StreamInfos.Count)
            throw new InvalidDataException($"IVR packet references undeclared stream {index}.");
          reader.Take(4); // undocumented packet flags; FFmpeg passes zero to the RealMedia parser
          var size = reader.U32();
          reader.Take(4);
          if (size == 0 || size > int.MaxValue / 4)
            throw new InvalidDataException("Invalid IVR packet length.");
          var start = reader.Position;
          var payload = reader.Take(size);
          yield return new(index, timestamp, false, payload, start, true);
          continue;
        default:
          throw new InvalidDataException($"Unsupported IVR packet opcode at {reader.Position - 1}.");
      }
    }
  }

  private static ReadOnlyMemory<byte> _SingleDescription(ReadOnlyMemory<byte> opaque, int streamIndex) {
    var reader = new _Cursor(opaque);
    reader.Take(4);
    var ruleCount = reader.U16();
    for (var i = 0; i < ruleCount; ++i)
      if (reader.U16() != 0)
        throw new NotSupportedException($"IVR stream {streamIndex} selects an MLTI alternative other than zero.");
    if (reader.U16() != 1)
      throw new NotSupportedException($"IVR stream {streamIndex} uses multiple MLTI alternative codec descriptions.");
    var description = reader.Take(reader.U32());
    if (reader.Position != opaque.Length)
      throw new InvalidDataException("Unexpected bytes after the IVR MLTI description.");
    return description;
  }

  private static string _Text(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span).TrimEnd('\0');

  private static string? _String(IEnumerable<IvrProperty> entries, string key)
    => entries.FirstOrDefault(p => p.Type == 5 && p.Key == key) is { } p ? _Text(p.Value) : null;

  private static uint? _Integer(IEnumerable<IvrProperty> entries, string key)
    => entries.FirstOrDefault(p => p.Type == 3 && p.Key == key && p.Value.Length == 4) is { } p
      ? BinaryPrimitives.ReadUInt32BigEndian(p.Value.Span) : null;

  private sealed class _Cursor(ReadOnlyMemory<byte> file) {
    internal int Position { get; private set; }

    internal ReadOnlyMemory<byte> Take(uint count) {
      if (count > (uint)(file.Length - this.Position))
        throw new InvalidDataException($"Truncated IVR field at {this.Position}.");
      var result = file.Slice(this.Position, (int)count);
      this.Position += (int)count;
      return result;
    }

    internal void Seek(ulong offset) {
      if (offset > (ulong)file.Length)
        throw new InvalidDataException("IVR offset is outside the file.");
      this.Position = (int)offset;
    }

    internal byte Byte() => this.Take(1).Span[0];
    internal ushort U16() => BinaryPrimitives.ReadUInt16BigEndian(this.Take(2).Span);
    internal uint U32() => BinaryPrimitives.ReadUInt32BigEndian(this.Take(4).Span);
    internal ulong U64() => BinaryPrimitives.ReadUInt64BigEndian(this.Take(8).Span);

    internal void Expect(byte value) {
      if (this.Byte() != value)
        throw new InvalidDataException($"Expected IVR opcode {value} at {this.Position - 1}.");
    }

    internal IvrProperty[] Properties() {
      var count = this.U32();
      if (count > (uint)(file.Length - this.Position) / 9)
        throw new InvalidDataException("Invalid IVR property count.");
      var result = new List<IvrProperty>();
      for (uint i = 0; i < count; ++i) {
        var type = this.Byte();
        var keyBytes = this.Take(this.U32());
        var value = this.Take(this.U32());
        result.Add(new(type, _Text(keyBytes), value, keyBytes));
      }
      return result.ToArray();
    }
  }
}
