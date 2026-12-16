using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Lvf;

/// <summary>An LVFF surveillance recording containing AVI-tagged video and optional WAVE-tagged audio.</summary>
/// <remarks>
/// Wire layout adapted from FFmpeg's LGPL-2.1-or-later LVF demuxer, copyright 2012 Paul B Mahol.
/// Unknown codec tags are retained. The recorder format has no documented writer or on-disk index.
/// </remarks>
[FormatMimeType("video/x-lvf")]
public sealed class LvfContainer : IVideoContainerReader<LvfContainer> {

  private const int _DESCRIPTORS_AT = 1032;
  private const int _PACKETS_AT = 2056;
  private const int _CHUNK_PREFIX = 8;
  private const int _PACKET_PREFIX = 16;

  private readonly IReadOnlyList<MediaStreamInfo> _streams;

  private LvfContainer(ReadOnlyMemory<byte> data, MediaStreamInfo[] streams) {
    this.Data = data;
    this._streams = Array.AsReadOnly(streams);
  }

  /// <summary>The original recording bytes, retained for lazy packet enumeration.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".lvf";
  public static string[] FileExtensions => [".lvf"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 20 && header[..4].SequenceEqual("LVFF"u8)
       && BinaryPrimitives.ReadUInt32LittleEndian(header[16..]) is > 0 and <= 256
      ? true
      : null;

  public static LvfContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static LvfContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static LvfContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(LvfContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static VideoMetadata Metadata(LvfContainer container) {
    var streams = Streams(container);
    var metadata = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < metadata.Length; ++i)
      metadata[i] = new(i, streams[i].Kind, streams[i].Codec);

    return new() { Streams = metadata };
  }

  public static IEnumerable<CodedPacket> ReadPackets(LvfContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return _Walk(container, null);
  }

  public static IEnumerable<CodedPacket> ReadPackets(LvfContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return (uint)streamIndex < (uint)container._streams.Count ? _Walk(container, streamIndex) : [];
  }

  private static LvfContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < _PACKETS_AT || !span[..4].SequenceEqual("LVFF"u8))
      throw new InvalidDataException("Missing or truncated LVFF recording header.");

    var count = BinaryPrimitives.ReadUInt32LittleEndian(span[16..]);
    if (count == 0)
      throw new InvalidDataException("LVF declares no streams.");
    if (count > 2)
      throw new NotSupportedException($"LVF declares {count} streams; only 00fm video and optional 01fm audio are documented.");

    var streams = new MediaStreamInfo[(int)count];
    var at = _DESCRIPTORS_AT;
    for (var i = 0; i < streams.Length; ++i) {
      if (at > _PACKETS_AT - _CHUNK_PREFIX)
        throw new InvalidDataException("Truncated LVF stream descriptor header.");

      var id = span.Slice(at, 4);
      var size = BinaryPrimitives.ReadUInt32LittleEndian(span[(at + 4)..]);
      at += _CHUNK_PREFIX;
      if (size > (uint)(_PACKETS_AT - at))
        throw new InvalidDataException("LVF stream descriptor extends into packet data.");

      var body = span.Slice(at, (int)size);
      if (i == 0 && id.SequenceEqual("00fm"u8))
        streams[i] = _Video(body);
      else if (i == 1 && id.SequenceEqual("01fm"u8))
        streams[i] = _Audio(body);
      else
        throw new NotSupportedException($"Unsupported LVF stream descriptor {new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(id))} at stream {i}.");

      at += (int)size;
    }

    if (at > _PACKETS_AT - _CHUNK_PREFIX || BinaryPrimitives.ReadUInt32LittleEndian(span[at..]) != 0)
      throw new InvalidDataException("LVF stream descriptors have no zero terminator.");

    return new(data, streams);
  }

  private static MediaStreamInfo _Video(ReadOnlySpan<byte> body) {
    if (body.Length < 20)
      throw new InvalidDataException("Truncated LVF 00fm video descriptor.");

    var width = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
    var height = BinaryPrimitives.ReadUInt32LittleEndian(body[8..]);
    if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue)
      throw new InvalidDataException($"Invalid LVF picture dimensions {width}x{height}.");

    return new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = new(BinaryPrimitives.ReadUInt32LittleEndian(body[16..])),
      Width = (int)width,
      Height = (int)height,
      TimeBase = new Rational(1, 1000),
    };
  }

  private static MediaStreamInfo _Audio(ReadOnlySpan<byte> body) {
    if (body.Length < 15)
      throw new InvalidDataException("Truncated LVF 01fm audio descriptor.");

    return new() {
      Index = 1,
      Kind = MediaStreamKind.Audio,
      Codec = new(BinaryPrimitives.ReadUInt16LittleEndian(body)),
      Channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]),
      SampleRate = BinaryPrimitives.ReadUInt16LittleEndian(body[4..]),
      BitsPerSample = body[14],
      TimeBase = new Rational(1, 1000),
    };
  }

  private static IEnumerable<CodedPacket> _Walk(LvfContainer container, int? onlyStream) {
    var data = container.Data;
    var at = _PACKETS_AT;
    var recovering = false;
    while (at <= data.Length - _CHUNK_PREFIX) {
      var header = data.Span.Slice(at, _CHUNK_PREFIX);
      var id = header[..4];
      var size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
      var stream = id.SequenceEqual("00dc"u8) ? 0 : id.SequenceEqual("01wb"u8) ? 1 : -1;
      if (size == uint.MaxValue && (!recovering || stream >= 0))
        yield break;

      var fits = size <= (uint)(data.Length - at - _CHUNK_PREFIX);
      if (stream >= 0 && fits && size >= 8 && stream < container._streams.Count) {
        var prefix = data.Span.Slice(at + _CHUNK_PREFIX, 8);
        var timestamp = BinaryPrimitives.ReadUInt32LittleEndian(prefix);
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..]);
        var payload = data.Slice(at + _PACKET_PREFIX, (int)size - 8);
        at += _CHUNK_PREFIX + (int)size;
        recovering = false;
        if (onlyStream == null || onlyStream == stream)
          yield return new(stream, payload, PresentationTimestamp: timestamp, IsKeyFrame: (flags & 0x1000) != 0);

        continue;
      }

      if (!recovering && stream < 0 && fits && _IsPrintable(id)) {
        // Other well-framed chunks are not media packets; their contents are undocumented.
        at += _CHUNK_PREFIX + (int)size;
        continue;
      }

      recovering = true;
      ++at;
    }
  }

  private static bool _IsPrintable(ReadOnlySpan<byte> id) {
    foreach (var b in id)
      if (b is < 0x20 or > 0x7e)
        return false;

    return true;
  }
}
