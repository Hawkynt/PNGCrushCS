using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Dhav;

/// <summary>Read-only Dahua DAV recordings, with opaque coded packets and damage recovery.</summary>
/// <remarks>
/// Wire framing and clock reconstruction derived from FFmpeg's LGPL-2.1-or-later DHAV demuxer
/// (Copyright 2018 Paul B Mahol). No recorder-compatible writer or stored seek index is known.
/// </remarks>
[FormatMimeType("video/x-dhav")]
public sealed class DhavContainer : IVideoContainerReader<DhavContainer> {

  private const int _HEADER_SIZE = 24;
  private const int _FOOTER_SIZE = 8;
  private const int _PREAMBLE_SIZE = 1024;
  private static readonly int[] _SAMPLE_RATES = [8000, 4000, 8000, 11025, 16000, 20000, 22050, 32000, 44100, 48000, 96000, 192000, 64000];

  private readonly ReadOnlyMemory<byte> _data;
  private readonly Dictionary<(byte Channel, bool Audio), int> _indices = new();
  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  private DhavContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    var descriptions = new List<Description>();
    long? first = null, last = null;
    foreach (var record in _Records(data)) {
      if (record.Type == 0xf1)
        continue;

      var key = _Key(record);
      if (!this._indices.TryGetValue(key, out var index)) {
        index = descriptions.Count;
        this._indices.Add(key, index);
        descriptions.Add(new());
      }

      _Extensions(data.Span.Slice(record.Offset + _HEADER_SIZE, record.ExtensionSize), descriptions[index], key.Audio);
      if (_Calendar(record.Date) is { } time) {
        first ??= time;
        last = time;
      }
    }

    if (descriptions.Count == 0)
      throw new InvalidDataException("DHAV recording contains no complete media records.");

    this._streams = new MediaStreamInfo[descriptions.Count];
    foreach (var (key, index) in this._indices) {
      var description = descriptions[index];
      this._streams[index] = new() {
        Index = index,
        Kind = key.Audio ? MediaStreamKind.Audio : MediaStreamKind.Video,
        Codec = _Codec(description.Codec, key.Audio),
        CodecId = description.Codec < 0 ? "DHAV unspecified codec" : $"DHAV 0x{description.Codec:X2}",
        TimeBase = new Rational(1, 1000),
        Width = description.Width,
        Height = description.Height,
        FrameRate = description.Rate > 0 ? new Rational(description.Rate, 1) : Rational.Unknown,
        Channels = description.Channels,
        SampleRate = description.SampleRate,
        BitsPerSample = key.Audio ? description.Codec switch { 0x07 or 0x0a or 0x16 or 0x0e => 8, 0x0c or 0x10 => 16, _ => 0 } : 0,
      };
    }

    this._metadata = new() {
      CreationTime = first.HasValue ? DateTimeOffset.FromUnixTimeMilliseconds(first.Value) : null,
      Duration = first.HasValue && last.HasValue && last.Value >= first.Value ? TimeSpan.FromMilliseconds(last.Value - first.Value) : null,
      Streams = this._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
    };
  }

  public static string PrimaryExtension => ".dav";
  public static string[] FileExtensions => [".dav"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.StartsWith("DAHUA"u8) || (header.Length >= 5 && header.StartsWith("DHAV"u8) && header[4] is 0xf0 or 0xf1 or 0xfc or 0xfd)
      ? true : null;

  public static DhavContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static DhavContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (MatchesSignature(data) != true)
      throw new NotSupportedException("The file has no Dahua DHAV or DAHUA signature.");
    return new(data);
  }

  public static DhavContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(DhavContainer container) => container._streams;

  public static VideoMetadata Metadata(DhavContainer container) => container._metadata;

  public static IEnumerable<CodedPacket> ReadPackets(DhavContainer container) => _Walk(container, null);

  public static IEnumerable<CodedPacket> ReadPackets(DhavContainer container, int streamIndex) => _Walk(container, streamIndex);

  private static IEnumerable<CodedPacket> _Walk(DhavContainer container, int? wanted) {
    var clocks = new Clock[container._streams.Length];
    foreach (var record in _Records(container._data)) {
      if (record.Type == 0xf1)
        continue;

      var index = container._indices[_Key(record)];
      if (wanted.HasValue && index != wanted.Value)
        continue;

      ref var clock = ref clocks[index];
      var time = _Calendar(record.Date);
      long? pts = null;
      if (time.HasValue) {
        if (clock.Calendar == time) {
          var delta = (long)record.Counter - clock.Counter;
          if (delta < 0)
            delta += 65535;
          var rate = container._streams[index].FrameRate.Numerator;
          if (delta == 0 && rate > 0)
            delta = (long)Math.Round(((long)record.Number - clock.Number) * 1000.0 / rate, MidpointRounding.AwayFromZero);
          pts = clock.Pts + delta;
        } else
          pts = time.Value;
      }

      clock = new(time, record.Counter, record.Number, pts ?? 0);
      var start = record.Offset + _HEADER_SIZE + record.ExtensionSize;
      yield return new(index, container._data.Slice(start, record.Length - _HEADER_SIZE - record.ExtensionSize - _FOOTER_SIZE),
        PresentationTimestamp: pts, Duration: 1, IsKeyFrame: record.Type != 0xfc);
    }
  }

  private static (byte Channel, bool Audio) _Key(Record record) => (record.Channel, record.Type == 0xf0);

  private readonly record struct Clock(long? Calendar, ushort Counter, uint Number, long Pts);

  private readonly record struct Record(int Offset, int Length, byte Type, byte Channel, uint Number, uint Date, ushort Counter, int ExtensionSize);

  private static IEnumerable<Record> _Records(ReadOnlyMemory<byte> data) {
    var at = data.Span.StartsWith("DAHUA"u8) ? _PREAMBLE_SIZE : 0;
    while (at <= data.Length - _HEADER_SIZE - _FOOTER_SIZE) {
      var relative = data.Span[at..].IndexOf("DHAV"u8);
      if (relative < 0)
        yield break;
      at += relative;
      if (!_TryRecord(data.Span, at, out var record)) {
        ++at;
        continue;
      }

      if (record.Type is not (0xf0 or 0xf1 or 0xfc or 0xfd))
        throw new NotSupportedException($"DHAV record type 0x{record.Type:X2} at offset {at} is not understood.");

      yield return record;
      at += record.Length;
    }
  }

  private static bool _TryRecord(ReadOnlySpan<byte> data, int at, out Record record) {
    record = default;
    if (at > data.Length - _HEADER_SIZE - _FOOTER_SIZE)
      return false;
    var header = data[at..];
    var length = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
    var extensionSize = header[4] == 0xf1 ? 0 : header[22];
    if (length < _HEADER_SIZE + _FOOTER_SIZE + extensionSize || length > (uint)header.Length)
      return false;
    var footer = header.Slice((int)length - _FOOTER_SIZE, _FOOTER_SIZE);
    if (!footer.StartsWith("dhav"u8) || BinaryPrimitives.ReadUInt32LittleEndian(footer[4..]) != length)
      return false;

    record = new(at, (int)length, header[4], header[6],
      BinaryPrimitives.ReadUInt32LittleEndian(header[8..]), BinaryPrimitives.ReadUInt32LittleEndian(header[16..]),
      BinaryPrimitives.ReadUInt16LittleEndian(header[20..]), extensionSize);
    return true;
  }

  private sealed class Description {
    public int Codec = -1;
    public int Width, Height, Rate, Channels, SampleRate;
  }

  private static void _Extensions(ReadOnlySpan<byte> bytes, Description description, bool audio) {
    while (!bytes.IsEmpty) {
      var type = bytes[0];
      var size = type switch {
        0x80 or 0x81 or 0x83 or 0x84 or 0x85 or 0x8b or 0x94 or 0x96 or 0xa0 or 0xb2 or 0xb4 => 4,
        0x82 or 0x88 or 0x8c or 0x91 or 0x92 or 0x93 or 0x95 or 0x9a or 0x9b or 0xb3 => 8,
        _ => 0,
      };
      if (size == 0 || bytes.Length < size)
        return;

      if (!audio) {
        switch (type) {
          case 0x80:
            description.Width = bytes[2] * 8;
            description.Height = bytes[3] * 8;
            break;
          case 0x81:
            description.Codec = bytes[2];
            description.Rate = bytes[3];
            break;
          case 0x82:
            description.Width = BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]);
            description.Height = BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]);
            break;
        }
      } else if (type is 0x83 or 0x8c) {
        var offset = type == 0x83 ? 1 : 2;
        description.Channels = bytes[offset];
        description.Codec = bytes[offset + 1];
        var rate = bytes[offset + 2];
        description.SampleRate = rate < _SAMPLE_RATES.Length ? _SAMPLE_RATES[rate] : 8000;
      }

      bytes = bytes[size..];
    }
  }

  private static CodecTag _Codec(int code, bool audio) {
    var tag = audio ? code switch {
      0x07 => "sowt", // signed PCM; bit depth distinguishes the sample width
      0x0c or 0x10 => "sowt",
      0x0a or 0x16 => "ulaw",
      0x0e => "alaw",
      0x1a => "mp4a",
      0x1f => ".mp2",
      0x21 => ".mp3",
      _ => null,
    } : code switch {
      1 => "MP4V",
      3 => "MJPG",
      2 or 4 or 8 => "H264",
      12 => "HEVC",
      _ => null,
    };
    if (tag != null)
      return CodecTag.FromCharacters(tag);
    if (audio && code == 0x0d)
      return new(2); // WAVE_FORMAT_ADPCM
    return code < 0 ? CodecTag.None : new((uint)code);
  }

  private static long? _Calendar(uint date) {
    try {
      return new DateTimeOffset(2000 + (int)(date >> 26), (int)((date >> 22) & 15), (int)((date >> 17) & 31),
        (int)((date >> 12) & 31), (int)((date >> 6) & 63), (int)(date & 63), TimeSpan.Zero).ToUnixTimeMilliseconds();
    } catch (ArgumentOutOfRangeException) {
      return null;
    }
  }
}
