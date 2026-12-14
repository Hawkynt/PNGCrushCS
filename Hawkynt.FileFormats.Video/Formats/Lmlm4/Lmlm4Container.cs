using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Mpeg4Video;

namespace FileFormat.Lmlm4;

/// <summary>Reads block-aligned Linux Media Labs MPEG-4 capture-card recordings.</summary>
/// <remarks>
/// Based on FFmpeg's LGPL-2.1-or-later lmlm4 demuxer (Ivo van Poorten, 2008) and the
/// MultimediaWiki packet layout. The recorder stores no timestamps or index. Audio types
/// beyond MPEG-1 Layer II are carried opaque, as their parameters are not documented.
/// </remarks>
[FormatMimeType("video/x-lmlm4")]
[FormatDetectionPriority(80)]
public sealed class Lmlm4Container : IVideoContainerReader<Lmlm4Container> {

  private const int _HEADER_SIZE = 8;
  private const int _BLOCK_SIZE = 512;
  private const int _MAX_PACKET_SIZE = 1024 * 1024;
  private const ushort _MP2_TYPE = 4;
  private const ushort _MULAW_TYPE = 5;
  private const ushort _ADPCM_TYPE = 6;
  private static readonly CodecTag _VIDEO_CODEC = CodecTag.FromCharacters("mp4v");
  private static readonly CodecTag _MP2_CODEC = CodecTag.FromCharacters(".mp2");
  private static readonly CodecTag _MULAW_CODEC = CodecTag.FromCharacters("ulaw");

  private readonly MediaStreamInfo[] _streams;
  private readonly Dictionary<(ushort Channel, ushort Kind), int> _indices;

  private Lmlm4Container(ReadOnlyMemory<byte> data, MediaStreamInfo[] streams,
    ushort[] channelNumbers, Dictionary<(ushort Channel, ushort Kind), int> indices) {
    this.Data = data;
    this._streams = streams;
    this.ChannelNumbers = channelNumbers;
    this._indices = indices;
  }

  /// <summary>The original recorder bytes, including packet headers and alignment padding.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>The recorder channel number for each stream index.</summary>
  public IReadOnlyList<ushort> ChannelNumbers { get; }

  public static string PrimaryExtension => ".lmlm4";
  public static string[] FileExtensions => [".lmlm4"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => _TryHeader(header, out var channel, out var type, out var size)
       && channel == 0 && _HasCodedPrefix(header, type, size) ? true : null;

  public static Lmlm4Container FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static Lmlm4Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static Lmlm4Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("LMLM4 recording not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Lmlm4Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  /// <summary>Walks complete records in file order, returning views onto the original coded bytes.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(Lmlm4Container container) {
    ArgumentNullException.ThrowIfNull(container);
    foreach (var (offset, channel, type, size) in _Walk(container.Data))
      yield return new(
        StreamIndex: container._indices[(channel, _StreamKind(type))],
        Data: container.Data.Slice(offset + _HEADER_SIZE, size - _HEADER_SIZE),
        IsKeyFrame: type is 0 or _MP2_TYPE or _MULAW_TYPE);
  }

  public static IEnumerable<CodedPacket> ReadPackets(Lmlm4Container container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(Lmlm4Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = new List<MediaStreamMetadata>(container._streams.Length);
    foreach (var stream in container._streams)
      streams.Add(new(stream.Index, stream.Kind, stream.Codec));

    return new() { Streams = streams };
  }

  private static Lmlm4Container _Open(ReadOnlyMemory<byte> data) {
    if (!_TryHeader(data.Span, out _, out var type, out var size))
      throw new InvalidDataException("Data does not begin with a valid LMLM4 header.");

    _RequireKnown(type);
    if (!_IsOpaqueAudio(type) && !_HasCodedPrefix(data.Span, type, size))
      throw new InvalidDataException("Data does not begin with a recognizable LMLM4 coded packet.");

    // A channel can carry several media kinds. Retain one description payload per stream;
    // prefer a packet carrying a Visual Object Layer header over a bare VOP.
    var descriptions = new SortedDictionary<(ushort Channel, ushort Kind), (ReadOnlyMemory<byte> Payload, bool HasVol)>();
    foreach (var (offset, channel, frameType, packetSize) in _Walk(data)) {
      var key = (channel, _StreamKind(frameType));
      var payload = data.Slice(offset + _HEADER_SIZE, packetSize - _HEADER_SIZE);
      if (!descriptions.TryGetValue(key, out var prior))
        descriptions.Add(key, (payload, frameType <= 2 && _ContainsVol(payload.Span)));
      else if (frameType <= 2 && !prior.HasVol && _ContainsVol(payload.Span))
        descriptions[key] = (payload, true);
    }

    var streams = new MediaStreamInfo[descriptions.Count];
    var channelNumbers = new ushort[descriptions.Count];
    var indices = new Dictionary<(ushort Channel, ushort Kind), int>(descriptions.Count);
    var index = 0;
    foreach (var (key, description) in descriptions) {
      streams[index] = _Describe(index, key.Kind, description.Payload);
      channelNumbers[index] = key.Channel;
      indices.Add(key, index++);
    }

    return new(data, streams, channelNumbers, indices);
  }

  private static MediaStreamInfo _Describe(int index, ushort type, ReadOnlyMemory<byte> payload) {
    if (type == 0) {
      var info = Mpeg4VideoReader.LooksLikeByteStream(payload.Span)
        ? Mpeg4VideoContainer.Streams(Mpeg4VideoContainer.FromSpan(payload.Span))[0]
        : null;
      return new() {
        Index = index,
        Kind = MediaStreamKind.Video,
        Codec = _VIDEO_CODEC,
        CodecId = "mp4v",
        Width = info?.Width ?? 0,
        Height = info?.Height ?? 0,
        TimeBase = new Rational(1001, 30000),
        FrameRate = info?.FrameRate ?? Rational.Unknown,
      };
    }

    var sampleRate = 0;
    var channels = 0;
    if (type == _MP2_TYPE && payload.Length >= 4) {
      var header = payload.Span;
      var bitrate = header[2] >> 4;
      if (bitrate != 15) {
        sampleRate = ((header[2] >> 2) & 3) switch {
          0 => 44100,
          1 => 48000,
          2 => 32000,
          _ => 0,
        };
        if (sampleRate != 0)
          channels = header[3] >> 6 == 3 ? 1 : 2;
      }
    }

    return new() {
      Index = index,
      Kind = MediaStreamKind.Audio,
      Codec = type switch {
        _MP2_TYPE => _MP2_CODEC,
        _MULAW_TYPE => _MULAW_CODEC,
        _ => CodecTag.None,
      },
      CodecId = type switch {
        _MP2_TYPE => "A_MPEG/L2",
        _MULAW_TYPE => "pcm_mulaw",
        _ => "LMLM4 ADPCM (unspecified subtype)",
      },
      SampleRate = sampleRate,
      Channels = channels,
    };
  }

  private static bool _ContainsVol(ReadOnlySpan<byte> payload) {
    for (var i = 0; i <= payload.Length - 4; ++i)
      if (payload[i] == 0 && payload[i + 1] == 0 && payload[i + 2] == 1 && payload[i + 3] is >= 0x20 and <= 0x2F)
        return true;

    return false;
  }

  private static ushort _StreamKind(ushort type) => type <= 2 ? (ushort)0 : type;

  private static bool _IsOpaqueAudio(ushort type) => type is _MULAW_TYPE or _ADPCM_TYPE;

  private static IEnumerable<(int Offset, ushort Channel, ushort Type, int Size)> _Walk(ReadOnlyMemory<byte> data) {
    var offset = 0;
    while (offset < data.Length) {
      if (_TryRecord(data.Span[offset..], true, out var channel, out var type, out var size)) {
        yield return (offset, channel, type, size);
        offset += _AlignedSize(size);
        continue;
      }

      // At the expected record boundary, distinguish an unknown type from damage.
      var remaining = data.Span[offset..];
      if (_TryHeader(remaining, out _, out type, out size)
          && size <= remaining.Length && type != 3)
        _RequireKnown(type);

      // Every record is block-aligned. Require both a bounded complete record and a coded
      // payload marker before accepting a candidate; opaque audio alone is not a resync marker.
      var next = (long)offset + _BLOCK_SIZE;
      for (; next <= data.Length - _HEADER_SIZE; next += _BLOCK_SIZE)
        if (_TryRecord(data.Span[(int)next..], false, out _, out _, out _))
          break;

      if (next > data.Length - _HEADER_SIZE) {
        // A recording cut off inside its last record ends there; anything else is damage.
        if (_TryHeader(remaining, out _, out type, out size) && size > remaining.Length && type is <= 2 or >= _MP2_TYPE and <= _ADPCM_TYPE)
          yield break;

        throw new InvalidDataException($"Invalid or truncated LMLM4 record at byte {offset}; no aligned successor.");
      }

      offset = (int)next;
    }
  }

  private static bool _TryRecord(ReadOnlySpan<byte> bytes, bool allowOpaque, out ushort channel, out ushort type, out int size)
    => _TryHeader(bytes, out channel, out type, out size)
       && size <= bytes.Length
       && (_HasCodedPrefix(bytes, type, size) || allowOpaque && _IsOpaqueAudio(type));

  private static bool _TryHeader(ReadOnlySpan<byte> bytes, out ushort channel, out ushort type, out int size) {
    channel = type = 0;
    size = 0;
    if (bytes.Length < _HEADER_SIZE)
      return false;

    channel = BinaryPrimitives.ReadUInt16BigEndian(bytes);
    type = BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]);
    var declaredSize = BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]);
    if (declaredSize is <= _HEADER_SIZE or > _MAX_PACKET_SIZE)
      return false;

    size = (int)declaredSize;
    return true;
  }

  private static int _AlignedSize(int size) => (size + _BLOCK_SIZE - 1) & ~(_BLOCK_SIZE - 1);

  private static bool _HasCodedPrefix(ReadOnlySpan<byte> bytes, ushort type, int size) {
    var available = Math.Min(bytes.Length, size);
    return type switch {
      <= 2 => available >= _HEADER_SIZE + 3 && bytes[_HEADER_SIZE] == 0 && bytes[_HEADER_SIZE + 1] == 0 && bytes[_HEADER_SIZE + 2] == 1,
      _MP2_TYPE => available >= _HEADER_SIZE + 2 && (BinaryPrimitives.ReadUInt16BigEndian(bytes[_HEADER_SIZE..]) & 0xFFFE) == 0xFFFC,
      _ => false,
    };
  }

  private static void _RequireKnown(ushort type) {
    if (type == 3)
      throw new InvalidDataException("LMLM4 frame type 3 is reserved and invalid.");

    if (type > _ADPCM_TYPE)
      throw new NotSupportedException($"LMLM4 frame type {type} is unsupported.");
  }
}
