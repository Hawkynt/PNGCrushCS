using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using FileFormat.Core;
using static FileFormat.Wtv.WtvFileSystem;

namespace FileFormat.Wtv;

/// <summary>Windows Media Center recording, with a sector-allocated SBE timeline.</summary>
[FormatMimeType("video/x-ms-wtv")]
public sealed class WtvContainer : IVideoContainerReader<WtvContainer> {

  internal static readonly Guid StreamDescription = new("2313a4ed-bf2d-454f-ad8a-d95ba7f91fee");
  internal static readonly Guid StreamUpdate = new("c2d2c3a2-9a7e-11da-8bf7-0007e95ead8d");
  internal static readonly Guid Timestamp = new("1be6055b-a997-4349-8817-1a655a298a97");
  internal static readonly Guid Packet = new("c2d2c395-9a7e-11da-8bf7-0007e95ead8d");
  internal static readonly Guid MetadataGuid = new("6dd7fe5a-1dc8-4a8f-9922-fab11c381453");
  internal static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
  internal static readonly Guid Audio = new("73647561-0000-0010-8000-00aa00389b71");
  internal static readonly Guid Mpeg2 = new("e06d8026-db46-11cf-b4d1-00805f6cbbea");
  internal static readonly Guid Mp2 = new("e06d802b-db46-11cf-b4d1-00805f6cbbea");
  internal static readonly Guid Ac3 = new("e06d802c-db46-11cf-b4d1-00805f6cbbea");
  internal static readonly Guid Mpeg2Format = new("e06d80e3-db46-11cf-b4d1-00805f6cbbea");
  internal static readonly Guid VideoFormat2 = new("f72a76a0-eb0a-11d0-ace4-0000c0cc16ba");
  internal static readonly Guid WaveFormat = new("05589f81-c356-11ce-bf01-00aa0055595a");
  internal static readonly Guid ProcessedSubtype = new("46adbd28-6fd0-4796-93b2-155c51dc048d");
  internal static readonly Guid ProcessedFormat = new("6739b36f-1d5f-4ac2-8192-28bb0e73d16a");
  private static readonly Guid _SYNC = new("c2d2c397-9a7e-11da-8bf7-0007e95ead8d");
  private static readonly Guid _DRM = new("40749583-6b9d-4eec-b43c-67a1801e1a9b");
  private static readonly Guid _SCRAMBLED = new("4bd4e1c4-90a1-4109-8236-27f00e7dcc5b");
  private static readonly Guid _LANGUAGE = new("e292666d-9c02-448d-aa8d-781a93fdc395");
  private static readonly Guid _DVB = new("34ffcbc3-d5b3-4171-9002-d4c60301697f");
  private static readonly Guid _TELETEXT = new("f72a76e3-eb0a-11d0-ace4-0000c0cc16ba");
  private static readonly Guid _MPEG1_PAYLOAD = new("e436eb81-524f-11ce-9f53-0020af0ba770");
  private static readonly Guid _EAC3 = new("a7fb87af-2d02-42fb-a4d4-05cd93843bdd");
  private static readonly Guid _CAPTION = new("f52addaa-36f0-43f5-95ea-6d866484262a");
  private static readonly byte[] _BASE_GUID = new Guid("00000000-0000-0010-8000-00aa00389b71").ToByteArray();

  private readonly LogicalFile _timeline;
  private readonly Dictionary<int, int> _indexes = new();
  private readonly List<MediaStreamInfo> _streams = [];
  private readonly VideoMetadata _metadata;
  private readonly List<SeekPoint> _keyFrames = [];
  private readonly List<CoarsePoint> _coarsePoints = [];
  private readonly record struct CoarsePoint(long Timestamp, int Offset, bool Key);
  private readonly record struct SeekPoint(int StreamIndex, long Timestamp, int Offset);

  private WtvContainer(ReadOnlyMemory<byte> data) {
    var fs = new WtvFileSystem(data);
    this._timeline = fs.Open("timeline") ?? throw new InvalidDataException("WTV timeline is missing.");
    var seenPackets = new HashSet<int>();
    var languages = new Dictionary<int, string>();

    var syncPoints = new Dictionary<int, CoarsePoint>();
    var timestampOffset = 0;
    long? timestamp = null;
    var keyFrame = false;
    var timestampStream = -1;
    foreach (var chunk in this._Chunks()) {
      if (chunk.Id == _DRM || chunk.Id == _SCRAMBLED && chunk.Size >= 16 && U32(this._timeline.Read(chunk.Offset + 12, 4).Span) != 0)
        throw new NotSupportedException($"WTV protected recording: stream {chunk.StreamId} contains DRM or DVB scrambling.");
      if (chunk.Id == StreamDescription || chunk.Id == StreamUpdate && this._indexes.ContainsKey(chunk.StreamId) && !seenPackets.Contains(chunk.StreamId)) {
        if (chunk.Id == StreamDescription && this._indexes.ContainsKey(chunk.StreamId))
          continue;
        var index = this._indexes.GetValueOrDefault(chunk.StreamId, this._streams.Count);
        var info = this._Describe(chunk, index);
        if (index == this._streams.Count) {
          this._indexes.Add(chunk.StreamId, index);
          this._streams.Add(info);
        } else
          this._streams[index] = info;
      } else if (chunk.Id == Timestamp) {
        if (chunk.Size < 16)
          throw new InvalidDataException("Truncated WTV timestamp.");
        var time = I64(this._timeline.Read(chunk.Offset + 8, 8).Span);
        timestamp = time == -1 ? null : time;
        timestampOffset = chunk.Offset - 32;
        timestampStream = chunk.StreamId;
        keyFrame = chunk.Size >= 48 && I64(this._timeline.Read(chunk.Offset + 40, 8).Span) == 1;
      } else if (chunk.Id == Packet && chunk.Size > 0) {
        seenPackets.Add(chunk.StreamId);
        if (timestampStream == chunk.StreamId && keyFrame && timestamp is { } pts
            && this._indexes.TryGetValue(chunk.StreamId, out var streamIndex)
            && this._streams[streamIndex].Kind == MediaStreamKind.Video)
          this._keyFrames.Add(new(streamIndex, pts, timestampOffset));
      } else if (chunk.Id == _SYNC && timestamp is { } syncPts) {
        syncPoints.TryAdd(chunk.Offset - 32, new(syncPts, chunk.Offset - 32, keyFrame));
      } else if (chunk.Id == _LANGUAGE && chunk.Size >= 15) {
        languages[chunk.StreamId] = Encoding.ASCII.GetString(this._timeline.Read(chunk.Offset + 12, 3).Span);
      }
    }

    foreach (var sid in seenPackets)
      if (!this._indexes.ContainsKey(sid))
        throw new InvalidDataException($"WTV packet references undeclared stream {sid}.");

    this._metadata = this._ReadMetadata(fs, languages, syncPoints);
  }

  public static string PrimaryExtension => ".wtv";
  public static string[] FileExtensions => [".wtv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 16 && new Guid(header[..16]) == Signature ? true : null;

  public static WtvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static WtvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static WtvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(WtvContainer container) => container._streams.AsReadOnly();
  public static VideoMetadata Metadata(WtvContainer container) => container._metadata;

  public static IEnumerable<CodedPacket> ReadPackets(WtvContainer container) => container._ReadPackets(0);

  /// <summary>Starts at the latest marked video key frame at or before the requested timestamp, in 100 ns units.
  /// If no such marker exists, walks from the start. The index is recovered from timeline headers.</summary>
  public static IEnumerable<CodedPacket> ReadPacketsFromKeyFrame(WtvContainer container, int streamIndex, long timestamp) {
    if ((uint)streamIndex >= (uint)container._streams.Count)
      throw new ArgumentOutOfRangeException(nameof(streamIndex));
    var offset = 0;
    var best = long.MinValue;
    foreach (var point in container._keyFrames)
      if (point.StreamIndex == streamIndex && point.Timestamp <= timestamp && point.Timestamp >= best) {
        best = point.Timestamp;
        offset = point.Offset;
      }
    return container._ReadPackets(offset).Where(p => p.StreamIndex == streamIndex);
  }

  /// <summary>Starts a coarse packet walk at a native time/event index position at or before the
  /// requested absolute timestamp (100 ns units). Missing or invalid indexes fall back to the start.
  /// This is not a guarantee of a video key frame; use ReadPacketsFromKeyFrame for that.</summary>
  public static IEnumerable<CodedPacket> ReadPacketsFromIndex(WtvContainer container, long timestamp) {
    CoarsePoint? best = null;
    foreach (var point in container._coarsePoints)
      if (point.Timestamp <= timestamp && (best == null || point.Timestamp >= best.Value.Timestamp))
        best = point;
    return best is { } selected ? container._ReadPackets(selected.Offset, selected.Timestamp, selected.Key)
      : container._ReadPackets(0);
  }

  private IEnumerable<CodedPacket> _ReadPackets(int offset, long? pts = null, bool key = false) {
    foreach (var chunk in this._Chunks(offset)) {
      if (chunk.Id == Timestamp) {
        if (chunk.Size < 16)
          throw new InvalidDataException("Truncated WTV timestamp.");
        var time = I64(this._timeline.Read(chunk.Offset + 8, 8).Span);
        pts = time == -1 ? null : time;
        key = chunk.Size >= 48 && I64(this._timeline.Read(chunk.Offset + 40, 8).Span) == 1;
      } else if (chunk.Id == Packet && chunk.Size > 0) {
        var index = this._indexes[chunk.StreamId];
        yield return new(index, this._timeline.Read(chunk.Offset, chunk.Size), pts, IsKeyFrame: key);
      }
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(WtvContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  private readonly record struct Chunk(Guid Id, int StreamId, int Offset, int Size);

  private IEnumerable<Chunk> _Chunks(int offset = 0) {
    for (var at = offset; at < this._timeline.Length;) {
      // A recording cut short ends inside its last chunk; like FFmpeg, read up to there.
      if (this._timeline.Length - at < 32)
        yield break;
      var header = this._timeline.Read(at, 32).Span;
      var length = U32(header[16..]);
      var padded = ((long)length + 7) & ~7L;
      if (length < 32)
        throw new InvalidDataException($"Invalid WTV timeline chunk length at {at}.");
      if (length > this._timeline.Length - at)
        yield break;
      padded = Math.Min(padded, this._timeline.Length - at);
      yield return new(new Guid(header[..16]), (int)(U32(header[20..]) & 0x7FFF), at + 32, (int)length - 32);
      at += (int)padded;
    }
  }

  private MediaStreamInfo _Describe(Chunk chunk, int index) {
    var prefix = chunk.Id == StreamDescription ? 28 : 12;
    if (chunk.Size < prefix + 64)
      throw new InvalidDataException("Truncated WTV stream description.");
    var header = this._timeline.Read(chunk.Offset + prefix, 64).Span;
    var major = new Guid(header[..16]);
    var subtype = new Guid(header[16..32]);
    var format = new Guid(header[44..60]);
    var size = U32(header[60..]);
    if (size > chunk.Size - prefix - 64)
      throw new InvalidDataException("WTV media format exceeds its stream description.");

    var body = this._timeline.Read(chunk.Offset + prefix + 64, (int)size).Span;
    if (subtype == ProcessedSubtype && format == ProcessedFormat) {
      if (body.Length < 32)
        throw new InvalidDataException("Truncated WTV CPFilters media format.");
      subtype = new Guid(body[^32..^16]);
      format = new Guid(body[^16..]);
      body = body[..^32];
    }

    var kind = major == Video ? MediaStreamKind.Video : major == Audio ? MediaStreamKind.Audio
      : subtype == _DVB || subtype == _TELETEXT || subtype == _CAPTION ? MediaStreamKind.Subtitle : MediaStreamKind.Data;
    var raw = subtype.ToByteArray();
    var code = raw.AsSpan(4).SequenceEqual(_BASE_GUID.AsSpan(4)) ? new CodecTag(U32(raw)) : CodecTag.None;
    string? codecId = subtype.ToString();
    if (subtype == Mpeg2) { code = CodecTag.FromCharacters("MPG2"); codecId = "mpeg2video"; }
    else if (subtype == Mp2) { code = CodecTag.FromCharacters("mpga"); codecId = "mp2"; }
    else if (subtype == Ac3 || kind == MediaStreamKind.Audio && code.Value == 0x2000) { code = CodecTag.FromCharacters("ac-3"); codecId = "ac3"; }
    else if (kind == MediaStreamKind.Audio && code.Value is 0x50 or 0x55) { codecId = code.Value == 0x50 ? "mp2" : "mp3"; code = CodecTag.FromCharacters("mpga"); }
    else if (kind == MediaStreamKind.Audio && code.Value is 0xFF or 0x1600 or 0x1610) { code = CodecTag.FromCharacters("mp4a"); codecId = "aac"; }
    else if (subtype == _EAC3) { code = CodecTag.FromCharacters("ec-3"); codecId = "eac3"; }
    else if (kind == MediaStreamKind.Video && (code == CodecTag.FromCharacters("H264") || code == CodecTag.FromCharacters("h264") || code == CodecTag.FromCharacters("AVC1"))) {
      code = CodecTag.FromCharacters("H264"); codecId = "h264";
    }
    else if (subtype == _DVB) codecId = "dvb_subtitle";
    else if (subtype == _TELETEXT) codecId = "dvb_teletext";
    else if (subtype == _CAPTION) codecId = "eia_608";

    var width = 0;
    var height = 0;
    var sampleRate = 0;
    var channels = 0;
    var bits = 0;
    var frameRate = Rational.Unknown;
    ReadOnlyMemory<byte> extra = default;
    if (kind == MediaStreamKind.Video && (format == Mpeg2Format || format == VideoFormat2)) {
      if (body.Length < 112)
        throw new InvalidDataException("Truncated WTV VIDEOINFOHEADER2.");
      width = BinaryPrimitives.ReadInt32LittleEndian(body[76..]);
      height = BinaryPrimitives.ReadInt32LittleEndian(body[80..]);
      if (width < 0 || height == int.MinValue)
        throw new InvalidDataException("Invalid WTV picture geometry.");
      height = Math.Abs(height);
      bits = U16(body[86..]);
      var period = I64(body[40..]);
      if (period > 0)
        frameRate = new(10000000, period);
    } else if (kind == MediaStreamKind.Audio && format == WaveFormat) {
      if (body.Length < 16)
        throw new InvalidDataException("Truncated WTV WAVEFORMATEX.");
      channels = U16(body[2..]);
      var rate = U32(body[4..]);
      if (rate > int.MaxValue)
        throw new InvalidDataException("Invalid WTV audio sample rate.");
      sampleRate = (int)rate;
      bits = U16(body[14..]);
      if (body.Length >= 18) {
        var extraLength = U16(body[16..]);
        if (extraLength > body.Length - 18)
          throw new InvalidDataException("Truncated WTV WAVEFORMATEX extension.");
        extra = body.Slice(18, extraLength).ToArray();
      }
    }

    if (kind == MediaStreamKind.Audio && subtype == _MPEG1_PAYLOAD && extra.Length >= 22) {
      codecId = U16(extra.Span) switch { 1 => "mp1", 2 => "mp2", 4 => "mp3", _ => subtype.ToString() };
      if (codecId is "mp1" or "mp2" or "mp3")
        code = CodecTag.FromCharacters("mpga");
      channels = U16(extra.Span[6..]) switch { 1 or 2 or 4 => 2, 8 => 1, _ => channels };
    }

    return new() {
      Index = index, Kind = kind, Codec = code, CodecId = codecId,
      TimeBase = new(1, 10000000), FrameRate = frameRate,
      Width = width, Height = height, BitsPerPixel = kind == MediaStreamKind.Video ? bits : 0,
      Channels = channels, SampleRate = sampleRate, BitsPerSample = kind == MediaStreamKind.Audio ? bits : 0,
      CodecPrivateData = extra,
    };
  }

  private VideoMetadata _ReadMetadata(WtvFileSystem fs, Dictionary<int, string> languages, Dictionary<int, CoarsePoint> syncPoints) {
    var file = fs.Open("table.0.entries.legacy_attrib");
    var texts = new List<TextMetadataEntry>();
    var pictures = new List<CoverArt>();
    string? title = null;
    DateTimeOffset? creation = null;
    if (file != null) {
      // FFmpeg's parse_legacy_attrib stops at a zero length or a foreign GUID and ignores what
      // follows; recordings carry such tails, and the attributes are advisory, so do the same.
      for (var at = 0; file.Length - at >= 24;) {
        var header = file.Read(at, 24).Span;
        var type = U32(header[16..]);
        var size = U32(header[20..]);
        if (size == 0 || size > int.MaxValue || new Guid(header[..16]) != MetadataGuid)
          break;
        at += 24;
        var name = _ReadString(file, ref at);
        if (size > file.Length - at)
          break;
        var value = file.Read(at, (int)size).Span;
        at += (int)size;
        if (name == "WM/MediaThumbType")
          continue;
        if (type == 1 && (value.Length & 1) == 0) {
          var text = Encoding.Unicode.GetString(value).TrimEnd('\0');
          if (name == "Title")
            title = text;
          texts.Add(new(name, text));
        } else if (type == 4 && size == 8 && name is "WM/MediaOriginalBroadcastDateTime" or "WM/EncodingTime") {
          var ticks = I64(value);
          if (ticks >= 0 && ticks <= DateTime.MaxValue.Ticks - DateTime.FromFileTimeUtc(0).Ticks) {
            var date = new DateTimeOffset(DateTime.FromFileTimeUtc(ticks));
            texts.Add(new(name, date.ToString("O")));
            if (name == "WM/EncodingTime")
              creation = date;
          }
        } else if (type == 0 && size == 4) {
          texts.Add(new(name, U32(value).ToString(CultureInfo.InvariantCulture)));
        } else if (type == 3 && size == 4) {
          texts.Add(new(name, U32(value) != 0 ? "true" : "false"));
        } else if (type == 4 && size == 8) {
          var number = I64(value);
          string text;
          if (name is "WM/WMRVEncodeTime" or "WM/WMRVEndTime" && number >= 0 && number <= DateTime.MaxValue.Ticks)
            text = new DateTimeOffset(number, TimeSpan.Zero).ToString("O", CultureInfo.InvariantCulture);
          else if (name == "WM/WMRVBitrate")
            text = BitConverter.Int64BitsToDouble(number).ToString("R", CultureInfo.InvariantCulture);
          else if (name == "WM/WMRVExpirationDate") {
            try {
              text = DateTime.SpecifyKind(DateTime.FromOADate(BitConverter.Int64BitsToDouble(number)), DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);
            } catch (ArgumentException) {
              text = number.ToString(CultureInfo.InvariantCulture);
            }
          } else
            text = number.ToString(CultureInfo.InvariantCulture);
          texts.Add(new(name, text));
        } else if (type == 5 && size == 2) {
          texts.Add(new(name, U16(value).ToString(CultureInfo.InvariantCulture)));
        } else if (type == 6 && size == 16) {
          texts.Add(new(name, new Guid(value).ToString()));
        } else if (type == 2 && name == "WM/Picture") {
          var pos = 0;
          var mime = _ReadString(value, ref pos);
          if (pos >= value.Length)
            throw new InvalidDataException("Truncated WTV picture.");
          ++pos;
          var description = _ReadString(value, ref pos);
          if (value.Length - pos < 4 || U32(value[pos..]) > value.Length - pos - 4)
            throw new InvalidDataException("Truncated WTV picture payload.");
          pictures.Add(new(value.Slice(pos + 4, (int)U32(value[pos..])).ToArray(), mime, description, "thumbnail"));
        }
      }
    }

    TimeSpan? duration = null;
    // Time and event indexes are advisory. A corrupt index must not prevent a timeline walk.
    try {
      var times = fs.Open("table.0.entries.time");
      var events = fs.Open("timeline.table.0.entries.Events");
      if (times != null && events != null && times.Length >= 16 && times.Length % 16 == 0
          && events.Length >= 16 && events.Length % 16 == 0) {
        long previous = -1;
        var valid = true;
        var eventPositions = new List<(long Serial, int Position)>();
        for (var at = 0; at < events.Length; at += 16) {
          var entry = events.Read(at, 16).Span;
          var serial = I64(entry);
          var position = I64(entry[8..]);
          if (serial < previous || position < 0 || position > this._timeline.Length - 32 || (position & 7) != 0
              || new Guid(this._timeline.Read((int)position, 16).Span) != _SYNC) {
            valid = false;
            break;
          }
          eventPositions.Add((serial, (int)position));
          previous = serial;
        }

        long previousTime = -1;
        var eventIndex = -1;
        var points = new List<CoarsePoint>();
        for (var at = 0; valid && at < times.Length; at += 16) {
          var entry = times.Read(at, 16).Span;
          var time = I64(entry);
          var serial = I64(entry[8..]);
          if (time < previousTime || serial < 0) {
            valid = false;
            break;
          }
          // The recorded times may be relative to the recording's epoch or absolute.
          // Map by serial and use the actual preceding timestamp from the timeline.
          while (eventIndex + 1 < eventPositions.Count && eventPositions[eventIndex + 1].Serial <= serial)
            ++eventIndex;
          if (eventIndex >= 0 && syncPoints.TryGetValue(eventPositions[eventIndex].Position, out var point)
              && (points.Count == 0 || points[^1].Offset != point.Offset))
            points.Add(point);
          previousTime = time;
        }

        if (valid && previousTime >= 0) {
          duration = TimeSpan.FromTicks(previousTime);
          this._coarsePoints.AddRange(points);
        }
      }
    } catch (InvalidDataException) {
      // The key-frame index was recovered from the actual timeline instead.
    } catch (NotSupportedException) {
      // An unsupported advisory allocation depth does not affect packet data.
    }

    return new() {
      Title = title, CreationTime = creation, Duration = duration, TextEntries = texts, CoverArt = pictures,
      Streams = this._indexes.OrderBy(p => p.Value).Select(p => new MediaStreamMetadata(p.Value,
        this._streams[p.Value].Kind, this._streams[p.Value].Codec, languages.GetValueOrDefault(p.Key))).ToArray(),
    };
  }

  private static string _ReadString(LogicalFile file, ref int at) {
    using var bytes = new MemoryStream();
    while (at <= file.Length - 2) {
      var pair = file.Read(at, 2).Span;
      at += 2;
      if (U16(pair) == 0)
        return Encoding.Unicode.GetString(bytes.ToArray());
      if (bytes.Length >= 65536)
        throw new InvalidDataException("WTV metadata key is too long.");
      bytes.Write(pair);
    }
    throw new InvalidDataException("Unterminated WTV metadata key.");
  }

  private static string _ReadString(ReadOnlySpan<byte> value, ref int at) {
    var start = at;
    while (at <= value.Length - 2) {
      if (U16(value[at..]) == 0) {
        var text = Encoding.Unicode.GetString(value[start..at]);
        at += 2;
        return text;
      }
      at += 2;
    }
    throw new InvalidDataException("Unterminated WTV picture string.");
  }
}
