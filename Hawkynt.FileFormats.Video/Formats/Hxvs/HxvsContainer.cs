using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Hxvs;

/// <summary>Reads HXVS (AVC) and HXVT (HEVC) camera recordings with optional G.711 A-law sound.</summary>
/// <remarks>
/// Record framing and random-access index adapted from FFmpeg libavformat/hxvs.c
/// (Copyright 2025 Zhao Zhili, LGPL-2.1-or-later). See FORMAT.md and the third-party notice.
/// </remarks>
[FormatDetectionPriority(63)]
[FormatMimeType("video/x-hxvs")]
public sealed class HxvsContainer : IVideoContainerReader<HxvsContainer> {

  private const int _HEADER_SIZE = 16;
  private const int _INDEX_SIZE = 200000;
  private const uint _HXVS = 0x53565848;
  private const uint _HXVT = 0x54565848;
  private const uint _HXVF = 0x46565848;
  private const uint _HXAF = 0x46415848;
  private const uint _HXFI = 0x49465848;

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;
  private readonly (int Offset, long Timestamp)[] _index;
  private readonly int _end;

  private HxvsContainer(ReadOnlyMemory<byte> data, uint tag, int width, int height) {
    this.Data = data;
    var footer = data.Length - _HEADER_SIZE - _INDEX_SIZE;
    this._end = footer >= _HEADER_SIZE && _U32(data.Span, footer) == _HXFI ? footer : data.Length;
    this._index = this._ReadIndex(out var duration);

    var streams = new List<MediaStreamInfo> {
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters(tag == _HXVS ? "avc1" : "hvc1"),
        Width = width,
        Height = height,
        TimeBase = new Rational(1, 1000),
      },
    };
    if (this._Records(_HEADER_SIZE).Any(static record => record.Audio))
      streams.Add(new() {
        Index = 1,
        Kind = MediaStreamKind.Audio,
        Codec = CodecTag.FromCharacters("alaw"),
        CodecId = "pcm_alaw",
        TimeBase = new Rational(1, 1000),
        SampleRate = 8000,
        Channels = 1,
        BitsPerSample = 8,
      });

    this._streams = [.. streams];
    this._metadata = new() {
      Duration = duration,
      Streams = streams.Select(static s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
    };
  }

  /// <summary>The recording, retained without copying when opened from an array.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".264";
  public static string[] FileExtensions => [".264", ".265"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < _HEADER_SIZE * 2 || _U32(header, 0) is not (_HXVS or _HXVT))
      return false;

    return _U32(header, 4) <= int.MaxValue && _U32(header, 8) <= int.MaxValue
      && _U32(header, _HEADER_SIZE) is _HXVF or _HXAF
      && _U32(header, _HEADER_SIZE + 4) is >= 4 and <= int.MaxValue - _HEADER_SIZE;
  }

  public static HxvsContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static HxvsContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static HxvsContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(HxvsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static VideoMetadata Metadata(HxvsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }

  /// <summary>Walks physical HXVF/HXAF records, excluding audio framing and the index.</summary>
  public static IEnumerable<CodedPacket> ReadRecords(HxvsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    foreach (var record in container._Records(_HEADER_SIZE))
      yield return container._Packet(record);
  }

  /// <summary>Walks coded access units and audio packets; same-timestamp video slices are joined.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(HxvsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Packets(_HEADER_SIZE);
  }

  public static IEnumerable<CodedPacket> ReadPackets(HxvsContainer container, int streamIndex)
    => ReadPackets(container).Where(packet => packet.StreamIndex == streamIndex);

  /// <summary>Returns the file offset of the last random-access point at or before a millisecond timestamp.</summary>
  /// <remarks>Uses the validated HXFI table, or scans HXVF key flags when the index is missing or damaged.</remarks>
  public static int? Seek(HxvsContainer container, long timestamp) {
    ArgumentNullException.ThrowIfNull(container);
    int? best = null;
    long bestTime = long.MinValue;
    if (container._index.Length != 0) {
      foreach (var (offset, time) in container._index)
        if (time <= timestamp && time > bestTime) {
          best = offset;
          bestTime = time;
        }
      return best;
    }

    int first = 0;
    uint? previous = null;
    foreach (var record in container._Records(_HEADER_SIZE)) {
      if (record.Audio)
        continue;
      if (record.Timestamp != previous) {
        first = record.Offset;
        previous = record.Timestamp;
      }
      if (record.Key && record.Timestamp <= timestamp && record.Timestamp > bestTime) {
        best = first;
        bestTime = record.Timestamp;
      }
    }
    return best;
  }

  /// <summary>Walks packets beginning at the governing random-access point, or returns none before the first point.</summary>
  public static IEnumerable<CodedPacket> ReadPacketsFrom(HxvsContainer container, long timestamp)
    => Seek(container, timestamp) is { } offset ? container._Packets(offset) : [];

  private static HxvsContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < _HEADER_SIZE || _U32(span, 0) is not (_HXVS or _HXVT)
        || _U32(span, 4) > int.MaxValue || _U32(span, 8) > int.MaxValue)
      throw new InvalidDataException("Invalid or truncated HXVS/HXVT camera recording header.");

    return new(data, _U32(span, 0), (int)_U32(span, 4), (int)_U32(span, 8));
  }

  private static uint _U32(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

  private readonly record struct _Record(int Offset, int Size, uint Timestamp, bool Audio, bool Key) {
    public int End => this.Offset + _HEADER_SIZE + this.Size;
  }

  private bool _TryRecord(int offset, out _Record record) {
    record = default;
    if (offset < _HEADER_SIZE || offset > this._end - _HEADER_SIZE)
      return false;
    var span = this.Data.Span;
    var tag = _U32(span, offset);
    var size = _U32(span, offset + 4);
    if (tag is not (_HXVF or _HXAF) || size < 4 || size > this._end - offset - _HEADER_SIZE)
      return false;

    var audio = tag == _HXAF;
    record = new(offset, (int)size, _U32(span, offset + 8), audio, audio || _U32(span, offset + 12) == 1);
    return true;
  }

  private IEnumerable<_Record> _Records(int offset) {
    while (offset <= this._end - _HEADER_SIZE) {
      if (_U32(this.Data.Span, offset) == _HXFI)
        yield break;
      if (!this._TryRecord(offset, out var record)) {
        ++offset;
        continue;
      }

      yield return record;
      offset = record.End;
    }
  }

  private CodedPacket _Packet(_Record record) {
    var skip = record.Audio ? 4 : 0;
    return new(record.Audio ? 1 : 0,
      this.Data.Slice(record.Offset + _HEADER_SIZE + skip, record.Size - skip),
      PresentationTimestamp: record.Timestamp,
      IsKeyFrame: record.Key);
  }

  private IEnumerable<CodedPacket> _Packets(int offset) {
    var video = new List<CodedPacket>();
    var groupStart = 0;
    foreach (var record in this._Records(offset)) {
      if (record.Audio) {
        if (video.Count == 0)
          yield return this._Packet(record);
        continue;
      }

      var packet = this._Packet(record);
      if (video.Count != 0 && video[0].PresentationTimestamp != packet.PresentationTimestamp) {
        yield return _Join(video);
        foreach (var sound in this._AudioBetween(groupStart, record.Offset))
          yield return sound;
        video.Clear();
      }

      if (video.Count == 0)
        groupStart = record.Offset;
      video.Add(packet);
    }

    if (video.Count == 0)
      yield break;

    yield return _Join(video);
    foreach (var sound in this._AudioBetween(groupStart, this._end))
      yield return sound;
  }

  // The next video timestamp determines the access-unit boundary. Walk intervening sound
  // again instead of retaining a potentially unbounded queue of audio packets in a long gap.
  private IEnumerable<CodedPacket> _AudioBetween(int start, int end) {
    foreach (var record in this._Records(start)) {
      if (record.Offset >= end)
        yield break;
      if (record.Audio)
        yield return this._Packet(record);
    }
  }

  private static CodedPacket _Join(List<CodedPacket> video) {
    var first = video[0];
    if (video.Count == 1)
      return first;

    var data = new byte[video.Sum(static packet => packet.Data.Length)];
    var fragments = new int[video.Count];
    var offset = 0;
    var key = false;
    for (var i = 0; i < video.Count; ++i) {
      fragments[i] = offset;
      video[i].Data.Span.CopyTo(data.AsSpan(offset));
      offset += video[i].Data.Length;
      key |= video[i].IsKeyFrame;
    }
    return first with { Data = data, IsKeyFrame = key, FragmentOffsets = fragments };
  }

  private (int Offset, long Timestamp)[] _ReadIndex(out TimeSpan? duration) {
    duration = null;
    if (this._end == this.Data.Length)
      return [];

    var span = this.Data.Span;
    if (_U32(span, this._end + 4) != _INDEX_SIZE)
      return [];
    var entries = new List<(int Offset, long Timestamp)>();
    uint origin = 0;
    uint? previousTime = null;
    int previousOffset = 0;
    for (var at = this._end + _HEADER_SIZE; at < span.Length; at += 8) {
      var offset = _U32(span, at);
      if (offset == 0)
        break;
      var time = _U32(span, at + 4);
      if (offset > int.MaxValue || offset <= previousOffset
          || !this._TryRecord((int)offset, out var record) || record.Audio
          || (previousTime is { } prior && time < prior))
        return [];
      if (entries.Count == 0)
        origin = record.Timestamp;
      var timestamp = (long)origin + time;
      if (timestamp != record.Timestamp)
        return [];
      if (time != previousTime)
        entries.Add(((int)offset, timestamp));
      previousOffset = (int)offset;
      previousTime = time;
    }

    if (entries.Count != 0)
      duration = TimeSpan.FromMilliseconds(_U32(span, this._end + 8));
    return [.. entries];
  }
}
