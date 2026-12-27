using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using FileFormat.Core;

namespace FileFormat.Mcraw;

/// <summary>MotionCam version-three camera recording, with indexed independent Bayer frames.</summary>
[FormatMimeType("video/x-mcraw")]
public sealed class McrawContainer : IVideoContainerReader<McrawContainer> {

  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("MCRW");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("sowt");
  // Little-endian IEEE float PCM, item 7 (AUDIO_DATA_F32).
  internal static readonly CodecTag FloatAudioCodec = CodecTag.FromCharacters("fl32");
  // The segment table trimming and joining tools write after the camera JSON (telemetry-parser segment_table.rs).
  internal const uint SegmentTableKind = 0x4D52544D;
  internal const string SegmentTableKeyword = "MotionCam segment table (MTRM)";
  internal static readonly Rational Nanoseconds = new(1, 1_000_000_000);
  internal const uint IndexMagic = 0x8A905612;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly ReadOnlyMemory<byte> _camera;
  private readonly ReadOnlyMemory<byte> _segmentTable;
  private readonly MediaStreamInfo[] _streams;
  private readonly List<_Packet> _packets = [];
  private readonly Dictionary<long, int> _frames = new();

  private readonly record struct _Item(uint Kind, int Offset, int Size) {
    internal int End => this.Offset + this.Size;
  }

  private readonly record struct _Packet(int Stream, _Item Payload, _Item Metadata, long? Timestamp, long? AudioIndexTimestamp = null);

  public static string PrimaryExtension => ".mcraw";
  public static string[] FileExtensions => [".mcraw"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 12 && header[..7].SequenceEqual("MOTION "u8)
       && header[7] == 3 && _U32(header[8..]) == 3 ? true : null;

  public static McrawContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static McrawContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static McrawContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(McrawContainer container) => container._streams;

  public static IEnumerable<CodedPacket> ReadPackets(McrawContainer container) {
    foreach (var packet in container._packets)
      yield return container._Read(packet);
  }

  public static IEnumerable<CodedPacket> ReadPackets(McrawContainer container, int streamIndex) {
    // Capture threads may finish frames out of timestamp order. The reference
    // reader's frame list is sorted by the video index timestamp, not file offset.
    if (container._frames.Count != 0 && streamIndex == 0) {
      foreach (var frame in container._frames.OrderBy(static frame => frame.Key))
        yield return container._Read(container._packets[frame.Value]);
      yield break;
    }
    foreach (var packet in container._packets)
      if (packet.Stream == streamIndex)
        yield return container._Read(packet);
  }

  /// <summary>Looks up an exact video timestamp without walking or decoding other frames.</summary>
  public CodedPacket ReadFrame(long timestamp)
    => this._frames.TryGetValue(timestamp, out var index)
      ? this._Read(this._packets[index])
      : throw new ArgumentOutOfRangeException(nameof(timestamp), "No MotionCam frame has that timestamp.");

  public static VideoMetadata Metadata(McrawContainer container)
    => new() {
      Streams = [.. container._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec))],
      TextEntries = container._segmentTable.IsEmpty
        ? [new("MotionCam camera JSON", Encoding.UTF8.GetString(container._camera.Span))]
        : [new("MotionCam camera JSON", Encoding.UTF8.GetString(container._camera.Span)),
          new(SegmentTableKeyword, Encoding.UTF8.GetString(container._segmentTable.Span))],
    };

  private CodedPacket _Read(_Packet packet) {
    var privateData = this._data.Slice(packet.Metadata.Offset, packet.Metadata.Size);
    if (packet.AudioIndexTimestamp is { } indexTime && indexTime != (packet.Timestamp ?? -1)) {
      var combined = new byte[privateData.Length + 8];
      privateData.Span.CopyTo(combined);
      BinaryPrimitives.WriteInt64LittleEndian(combined.AsSpan(privateData.Length), indexTime);
      privateData = combined;
    }
    return new(packet.Stream, this._data.Slice(packet.Payload.Offset, packet.Payload.Size),
      PresentationTimestamp: packet.Timestamp, DecodeTimestamp: packet.Timestamp,
      IsKeyFrame: true, ContainerPrivateData: privateData);
  }

  private McrawContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    var span = data.Span;
    if (span.Length < 8 || !span[..7].SequenceEqual("MOTION "u8))
      throw new InvalidDataException("Missing MotionCam RAW signature.");
    if (span[7] != 3)
      throw new NotSupportedException($"MotionCam container version {span[7]} is not supported.");
    if (span.Length < 40)
      throw new InvalidDataException("Truncated MotionCam header or index.");

    var footerAt = span.Length - 24;
    var footer = _ReadItem(span, footerAt, span.Length);
    if (footer.Kind != 0 || footer.Size != 16 || _U32(span[footer.Offset..]) != IndexMagic)
      throw new InvalidDataException("Missing or damaged MotionCam video index footer.");
    var count = _U32(span[(footer.Offset + 4)..]);
    var indexOffset = _I64(span[(footer.Offset + 8)..]);
    if (indexOffset < 16 || indexOffset > footerAt || count * 16L != footerAt - indexOffset)
      throw new InvalidDataException("MotionCam video index count or offset is outside the file.");
    var indexAt = (int)indexOffset;
    var camera = _ReadItem(span, 8, indexAt);
    if (camera.Kind != 3)
      throw new InvalidDataException("MotionCam camera JSON must be the first item.");
    this._camera = data.Slice(camera.Offset, camera.Size);
    using var cameraJson = _Json(this._camera);
    var root = cameraJson.RootElement;
    var extra = root.TryGetProperty("extraData", out var extraData) && extraData.ValueKind == JsonValueKind.Object
      ? extraData : root;
    var sampleRate = _Number(extra, "audioSampleRate");
    var channels = _Number(extra, "audioChannels");

    var frameIndex = new Dictionary<int, long>();
    for (var at = indexAt; at < footerAt; at += 16) {
      var offset = _I64(span[at..]);
      var timestamp = _I64(span[(at + 8)..]);
      if (offset < camera.End || offset >= indexAt || !frameIndex.TryAdd((int)offset, timestamp))
        throw new InvalidDataException("MotionCam video index contains an invalid or duplicate offset.");
    }

    var audioOffsets = new Dictionary<int, int>();
    var motionOffsets = new Dictionary<int, (uint Kind, long Timestamp)>();
    var motionKinds = new HashSet<uint>();
    var motionIndexes = new HashSet<uint>();
    var audioIndexSeen = false;
    uint audioKind = 0;
    ReadOnlyMemory<byte> audioStart = default;
    var width = 0;
    var height = 0;
    for (var at = camera.End; at < indexAt;) {
      // Some producers wrap the raw index entries in a type-1 item.
      if (at == indexAt - 8 && _U32(span[at..]) == 1 && _U32(span[(at + 4)..]) == count * 16L)
        break;
      var item = _ReadItem(span, at, indexAt);
      switch (item.Kind) {
        case 2: {
          if (!frameIndex.Remove(at, out var timestamp))
            throw new InvalidDataException("MotionCam frame has no matching video index entry.");
          var metadata = _ReadItem(span, item.End, indexAt);
          if (metadata.Kind != 3 || item.Size == 0)
            throw new InvalidDataException("MotionCam frame must have a payload and adjacent JSON.");
          using var json = _Json(data.Slice(metadata.Offset, metadata.Size));
          var frame = json.RootElement;
          var w = _Number(frame, "width");
          var h = _Number(frame, "height");
          if (w < 0 || h < 0 || (w == 0) != (h == 0))
            throw new InvalidDataException("MotionCam frame has invalid dimensions.");
          if (width == 0) {
            width = w;
            height = h;
          }
          if (frame.TryGetProperty("timestamp", out var ts) && (!_Integer(ts, out var stated) || stated != timestamp))
            throw new InvalidDataException("MotionCam frame timestamp disagrees with its index.");
          if (!this._frames.TryAdd(timestamp, this._packets.Count))
            throw new InvalidDataException("MotionCam video index contains duplicate timestamps.");
          this._packets.Add(new(0, item, metadata, timestamp));
          at = metadata.End;
          continue;
        }
        case SegmentTableKind when at == camera.End:
          this._segmentTable = data.Slice(item.Offset, item.Size);
          break;
        case 5 or 7: {
          // Item 7 holds interleaved little-endian float32 samples, read like the int16 chunks of item 5:
          // telemetry-parser (MIT OR Apache-2.0) sizes it as four bytes per sample and channel and finds the
          // same trailing item-6 timestamp. The reference decoder indexes but does not play it, and no
          // recording with it was available, so the layout is a hypothesis resting on that one reader.
          if (audioKind != 0 && audioKind != item.Kind)
            throw new NotSupportedException("MotionCam recording mixes int16 and float32 audio chunks.");
          audioKind = item.Kind;
          var sampleBytes = item.Kind == 5 ? 2L : 4L;
          if (item.Size == 0 || item.Size % (sampleBytes * Math.Max(1, channels)) != 0)
            throw new InvalidDataException("MotionCam PCM chunk has invalid sample geometry.");
          var metadata = default(_Item);
          long? timestamp = null;
          if (item.End < indexAt && indexAt - item.End >= 8 && _U32(span[item.End..]) == 6) {
            metadata = _ReadItem(span, item.End, indexAt);
            if (metadata.Size != 8)
              throw new InvalidDataException("MotionCam PCM timestamp must be eight bytes.");
            timestamp = _I64(span[metadata.Offset..]);
          }
          audioOffsets.Add(at, this._packets.Count);
          this._packets.Add(new(1, item, metadata, timestamp));
          at = metadata.Size == 0 ? item.End : metadata.End;
          continue;
        }
        case 4: {
          if (audioIndexSeen || item.Size < 16)
            throw new InvalidDataException("Invalid MotionCam audio index.");
          audioIndexSeen = true;
          var audioCount = _I64(span[item.Offset..]);
          if (audioCount < 0 || audioCount != (item.Size - 16) / 16 || (item.Size - 16) % 16 != 0)
            throw new InvalidDataException("Invalid MotionCam audio index count.");
          audioStart = data.Slice(item.Offset + 8, 8);
          for (var entry = item.Offset + 16; entry < item.End; entry += 16) {
            var offset = _I64(span[entry..]);
            var timestamp = _I64(span[(entry + 8)..]);
            if (offset < camera.End || offset >= at || !audioOffsets.Remove((int)offset, out var packetIndex))
              throw new InvalidDataException("MotionCam audio index does not match the PCM chunks.");
            this._packets[packetIndex] = this._packets[packetIndex] with { AudioIndexTimestamp = timestamp };
          }
          break;
        }
        case 9 or 11 or 13: {
          var timestamp = MotionTimestamp(item.Kind, span.Slice(item.Offset, item.Size));
          motionKinds.Add(item.Kind);
          motionOffsets.Add(at, (item.Kind, timestamp));
          this._packets.Add(new((int)item.Kind, item, default, timestamp));
          break;
        }
        case 8 or 10 or 12: {
          var kind = item.Kind + 1;
          if (!motionIndexes.Add(kind) || item.Size < 8)
            throw new InvalidDataException($"Invalid MotionCam {MotionId(kind)} index.");
          var payload = span.Slice(item.Offset, item.Size);
          var version = _U32(payload);
          if (version != 1)
            throw new NotSupportedException($"MotionCam {MotionId(kind)} index version {version} is not supported.");
          var entries = _U32(payload[4..]);
          if (8 + 16L * entries != item.Size)
            throw new InvalidDataException($"Invalid MotionCam {MotionId(kind)} index count.");
          for (var entry = item.Offset + 8; entry < item.End; entry += 16) {
            var offset = _I64(span[entry..]);
            var timestamp = _I64(span[(entry + 8)..]);
            if (offset < camera.End || offset >= at || !motionOffsets.Remove((int)offset, out var actual)
                || actual != (kind, timestamp))
              throw new InvalidDataException($"MotionCam {MotionId(kind)} index does not match its chunks.");
          }
          motionKinds.Add(kind);
          break;
        }
        default:
          throw new NotSupportedException($"MotionCam item {item.Kind} is not supported.");
      }
      at = item.End;
    }

    if (frameIndex.Count != 0 || audioOffsets.Count != 0 || motionOffsets.Count != 0)
      throw new InvalidDataException("MotionCam indexes do not describe every frame, audio or motion chunk.");

    var streams = new List<MediaStreamInfo>();
    var streamByKind = new Dictionary<int, int>();
    if (count != 0) {
      streamByKind.Add(0, streams.Count);
      streams.Add(new() {
        Index = streams.Count, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "mcraw",
        Width = width, Height = height, TimeBase = Nanoseconds, DeclaredFrameCount = count,
        FrameRate = _FrameRate(this._frames.Keys), ContainerPrivateData = this._camera,
      });
    }
    if (audioIndexSeen || sampleRate > 0 && channels > 0) {
      streamByKind.Add(1, streams.Count);
      streams.Add(new() {
        Index = streams.Count, Kind = MediaStreamKind.Audio,
        Codec = audioKind == 7 ? FloatAudioCodec : AudioCodec, CodecId = audioKind == 7 ? "pcm_f32le" : "pcm_s16le",
        SampleRate = sampleRate, Channels = channels, BitsPerSample = audioKind == 7 ? 32 : 16, TimeBase = Nanoseconds,
        ContainerPrivateData = audioStart,
      });
    }
    foreach (var kind in motionKinds.OrderBy(static kind => kind)) {
      streamByKind.Add((int)kind, streams.Count);
      streams.Add(new() {
        Index = streams.Count, Kind = MediaStreamKind.Data, Codec = MotionCodec(kind),
        CodecId = MotionId(kind), TimeBase = Nanoseconds,
      });
    }
    for (var i = 0; i < this._packets.Count; ++i)
      this._packets[i] = this._packets[i] with { Stream = streamByKind[this._packets[i].Stream] };
    this._streams = [.. streams];
  }

  private static Rational _FrameRate(IEnumerable<long> timestamps) {
    var values = timestamps.ToArray();
    if (values.Length < 2)
      return default;
    var span = (Int128)values.Max() - values.Min();
    var intervals = (long)(values.Length - 1) * 1_000_000_000;
    if (span <= 0 || span > long.MaxValue)
      return Rational.Unknown;
    var denominator = (long)span;
    var a = intervals;
    var b = denominator;
    while (b != 0)
      (a, b) = (b, a % b);
    return new(intervals / a, denominator / a);
  }

  internal static CodecTag MotionCodec(uint kind) => CodecTag.FromCharacters(kind switch {
    9 => "MGYR", 11 => "MOIS", 13 => "MACC",
    _ => throw new ArgumentOutOfRangeException(nameof(kind)),
  });

  internal static string MotionId(uint kind) => kind switch {
    9 => "mcraw/gyro", 11 => "mcraw/ois", 13 => "mcraw/accelerometer",
    _ => throw new ArgumentOutOfRangeException(nameof(kind)),
  };

  internal static long MotionTimestamp(uint kind, ReadOnlySpan<byte> payload) {
    if (payload.Length < 8)
      throw new InvalidDataException($"Truncated MotionCam {MotionId(kind)} chunk.");
    var version = _U32(payload);
    if (version != 1)
      throw new NotSupportedException($"MotionCam {MotionId(kind)} data version {version} is not supported.");
    var count = _U32(payload[4..]);
    if (count == 0 || 8 + count * (kind == 11 ? 16L : 24L) != payload.Length)
      throw new InvalidDataException($"Invalid MotionCam {MotionId(kind)} sample count.");
    return _I64(payload[8..]);
  }

  private static _Item _ReadItem(ReadOnlySpan<byte> data, int at, int limit) {
    if (at < 0 || at > limit - 8)
      throw new InvalidDataException("Truncated MotionCam item header.");
    var size = _U32(data[(at + 4)..]);
    if (size > limit - at - 8)
      throw new InvalidDataException($"MotionCam item at byte {at} extends beyond its containing region.");
    return new(_U32(data[at..]), at + 8, (int)size);
  }

  internal static JsonDocument _Json(ReadOnlyMemory<byte> bytes) {
    try {
      var result = JsonDocument.Parse(bytes);
      if (result.RootElement.ValueKind == JsonValueKind.Object)
        return result;
      result.Dispose();
      throw new InvalidDataException("MotionCam metadata must be a JSON object.");
    } catch (JsonException error) {
      throw new InvalidDataException("Invalid MotionCam JSON metadata.", error);
    }
  }

  internal static int _Number(JsonElement json, string name)
    => json.TryGetProperty(name, out var value) && _Integer(value, out var number)
       && number is >= int.MinValue and <= int.MaxValue ? (int)number : 0;

  internal static bool _Integer(JsonElement value, out long number) {
    if (value.ValueKind == JsonValueKind.Number)
      return value.TryGetInt64(out number);
    if (value.ValueKind == JsonValueKind.String)
      return long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number);
    number = 0;
    return false;
  }

  private static uint _U32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32LittleEndian(data);
  private static long _I64(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt64LittleEndian(data);
}
