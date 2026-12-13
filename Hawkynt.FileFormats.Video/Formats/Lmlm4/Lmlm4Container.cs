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
/// MultimediaWiki packet layout. The recorder stores no timestamps or index. Only the
/// documented channel-zero MPEG-4 Visual and MPEG-1 Layer II subset is supported.
/// </remarks>
[FormatMimeType("video/x-lmlm4")]
[FormatDetectionPriority(80)]
public sealed class Lmlm4Container : IVideoContainerReader<Lmlm4Container> {

  private const int _HEADER_SIZE = 8;
  private const int _BLOCK_SIZE = 512;
  private const int _MAX_PACKET_SIZE = 1024 * 1024;
  private const ushort _AUDIO_TYPE = 4;
  private static readonly CodecTag _VIDEO_CODEC = CodecTag.FromCharacters("mp4v");
  private static readonly CodecTag _AUDIO_CODEC = CodecTag.FromCharacters(".mp2");

  private readonly MediaStreamInfo[] _streams;
  private readonly int _audioIndex;

  private Lmlm4Container(ReadOnlyMemory<byte> data, MediaStreamInfo[] streams, int audioIndex) {
    this.Data = data;
    this._streams = streams;
    this._audioIndex = audioIndex;
  }

  /// <summary>The original recorder bytes, including packet headers and alignment padding.</summary>
  public ReadOnlyMemory<byte> Data { get; }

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
    foreach (var (offset, type, size) in _Walk(container.Data))
      yield return new(
        StreamIndex: type == _AUDIO_TYPE ? container._audioIndex : 0,
        Data: container.Data.Slice(offset + _HEADER_SIZE, size - _HEADER_SIZE),
        IsKeyFrame: type is 0 or _AUDIO_TYPE);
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
    if (_TryHeader(data.Span, out var channel, out var type, out _))
      _RequireSupported(channel, type);

    if (MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Data does not begin with a supported LMLM4 packet.");

    var hasVideo = false;
    var hasAudio = false;
    MediaStreamInfo? videoInfo = null;
    foreach (var (offset, frameType, packetSize) in _Walk(data)) {
      if (frameType == _AUDIO_TYPE) {
        hasAudio = true;
        continue;
      }

      hasVideo = true;
      if (videoInfo != null || frameType != 0)
        continue;

      var payload = data.Span.Slice(offset + _HEADER_SIZE, packetSize - _HEADER_SIZE);
      if (Mpeg4VideoReader.LooksLikeByteStream(payload))
        videoInfo = Mpeg4VideoContainer.Streams(Mpeg4VideoContainer.FromSpan(payload))[0];
    }

    var streams = new List<MediaStreamInfo>(2);
    if (hasVideo)
      streams.Add(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = _VIDEO_CODEC,
        CodecId = "mp4v",
        Width = videoInfo?.Width ?? 0,
        Height = videoInfo?.Height ?? 0,
        TimeBase = new Rational(1001, 30000),
        FrameRate = videoInfo?.FrameRate ?? Rational.Unknown,
      });

    var audioIndex = hasAudio ? streams.Count : -1;
    if (hasAudio)
      streams.Add(new() {
        Index = audioIndex,
        Kind = MediaStreamKind.Audio,
        Codec = _AUDIO_CODEC,
        CodecId = "A_MPEG/L2",
      });

    return new(data, [.. streams], audioIndex);
  }

  private static IEnumerable<(int Offset, ushort Type, int Size)> _Walk(ReadOnlyMemory<byte> data) {
    var offset = 0;
    while (offset < data.Length) {
      if (_TryRecord(data.Span[offset..], out var type, out var size)) {
        yield return (offset, type, size);
        offset += _AlignedSize(size);
        continue;
      }

      // At the expected record boundary, distinguish an unsupported recording from damage.
      var remaining = data.Span[offset..];
      if (_TryHeader(remaining, out var channel, out type, out size)
          && _AlignedSize(size) <= remaining.Length && type != 3)
        _RequireSupported(channel, type);

      // Every record is block-aligned. Require both a bounded complete record and a coded
      // payload marker before accepting a candidate; zero-filled sectors cannot match.
      var next = (long)offset + _BLOCK_SIZE;
      for (; next <= data.Length - _HEADER_SIZE; next += _BLOCK_SIZE)
        if (_TryRecord(data.Span[(int)next..], out _, out _))
          break;

      if (next > data.Length - _HEADER_SIZE)
        throw new InvalidDataException($"Invalid or truncated LMLM4 record at byte {offset}; no aligned successor.");

      offset = (int)next;
    }
  }

  private static bool _TryRecord(ReadOnlySpan<byte> bytes, out ushort type, out int size)
    => _TryHeader(bytes, out var channel, out type, out size)
       && channel == 0 && _AlignedSize(size) <= bytes.Length && _HasCodedPrefix(bytes, type, size);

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
      _AUDIO_TYPE => available >= _HEADER_SIZE + 2 && (BinaryPrimitives.ReadUInt16BigEndian(bytes[_HEADER_SIZE..]) & 0xFFFE) == 0xFFFC,
      _ => false,
    };
  }

  private static void _RequireSupported(ushort channel, ushort type) {
    if (channel != 0)
      throw new NotSupportedException($"LMLM4 channel {channel} is unsupported; only channel zero is documented by the reference.");

    if (type <= 2 || type == _AUDIO_TYPE)
      return;

    var name = type switch {
      5 => "mu-law audio",
      6 => "ADPCM audio",
      _ => $"frame type {type}",
    };
    throw new NotSupportedException($"LMLM4 {name} is unsupported.");
  }
}
