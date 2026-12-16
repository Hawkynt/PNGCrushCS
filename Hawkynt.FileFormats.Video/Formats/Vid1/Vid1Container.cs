using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Vid1;

/// <summary>Factor 5 VID1 game video and audio, with bounded, lazy packet enumeration.</summary>
/// <remarks>The proprietary VID1 pictures remain opaque; the container does not turn them into MPEG-2.</remarks>
[FormatMimeType("video/x-factor5-vid1")]
public sealed class Vid1Container : IVideoContainerReader<Vid1Container> {

  private const uint _VID1 = 0x56494431;
  private const uint _HEAD = 0x48454144;
  private const uint _VIDH = 0x56494448;
  private const uint _AUDH = 0x41554448;
  private const uint _FRAM = 0x4652414D;
  private const uint _VIDD = 0x56494444;
  private const uint _AUDD = 0x41554444;
  private const uint _PC16 = 0x50433136;
  private const uint _XAPM = 0x5841504D;
  private const uint _APCM = 0x4150434D;
  private const uint _VAUD = 0x56415544;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly bool _bigEndian;
  private readonly int _framesAt;
  private readonly IReadOnlyList<MediaStreamInfo> _streams;

  private Vid1Container(ReadOnlyMemory<byte> data, bool bigEndian, int framesAt, List<MediaStreamInfo> streams) {
    this._data = data;
    this._bigEndian = bigEndian;
    this._framesAt = framesAt;
    this._streams = streams.AsReadOnly();
  }

  public static string PrimaryExtension => ".vid";
  public static string[] FileExtensions => [".vid"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && (header[..4].SequenceEqual("VID1"u8) || header[..4].SequenceEqual("1DIV"u8)) ? true : null;

  public static Vid1Container FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static Vid1Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static Vid1Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Vid1Container container) => container._streams;

  public static VideoMetadata Metadata(Vid1Container container) {
    ArgumentNullException.ThrowIfNull(container);

    var video = container._streams.FirstOrDefault(s => s.Kind == MediaStreamKind.Video);
    TimeSpan? duration = null;
    if (video != null && video.DeclaredFrameCount is { } count) {
      var ticks = (Int128)count * video.TimeBase.Numerator * TimeSpan.TicksPerSecond / video.TimeBase.Denominator;
      if (ticks <= long.MaxValue)
        duration = TimeSpan.FromTicks((long)ticks);
    }

    return new() {
      Streams = container._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
      Duration = duration,
    };
  }

  private static Vid1Container _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < 8)
      throw new InvalidDataException("Truncated VID1 file header.");
    if (MatchesSignature(data.Span) != true)
      throw new NotSupportedException("The file has no Factor 5 VID1 signature.");

    var be = _U32(data.Span, true) == _VID1;
    var headAt = _U32(data.Span[4..], be);
    if (headAt < 8 || headAt > data.Length - 12)
      throw new InvalidDataException("VID1 HEAD offset is outside the file.");

    var head = _ReadChunk(data, (int)headAt, data.Length, be);
    if (head.Tag != _HEAD || head.Bytes.Length < 12)
      throw new InvalidDataException("Invalid VID1 HEAD chunk.");

    var streams = new List<MediaStreamInfo>();
    var at = 12;
    while (at < head.Bytes.Length) {
      if (_ZeroPadding(head.Bytes.Span[at..]))
        break;
      var child = _ReadChunk(head.Bytes, at, head.Bytes.Length, be);
      streams.Add(child.Tag switch {
        _VIDH => _Video(child.Bytes, streams.Count, be),
        _AUDH => _Audio(child.Bytes, streams.Count, be),
        _ => throw new NotSupportedException($"Unsupported VID1 HEAD child '{_Tag(child.Tag)}'."),
      });
      at += child.Bytes.Length;
    }

    if (streams.Count == 0)
      throw new InvalidDataException("VID1 HEAD declares no streams.");

    return new(data, be, (int)headAt + head.Bytes.Length, streams);
  }

  private static MediaStreamInfo _Video(ReadOnlyMemory<byte> chunk, int index, bool be) {
    if (chunk.Length < 30)
      throw new InvalidDataException("Truncated VID1 VIDH stream header.");
    var span = chunk.Span;
    var width = _U16(span[12..], be);
    var height = _U16(span[14..], be);
    var rate = _U16(span[26..], be);
    var scale = _U16(span[28..], be);
    if (width == 0 || height == 0 || rate == 0 || scale == 0)
      throw new InvalidDataException("Invalid VID1 picture geometry or frame rate.");

    return new() {
      Index = index,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("VID1"),
      Width = width,
      Height = height,
      DeclaredFrameCount = _U32(span[16..], be),
      FrameRate = new(rate, scale),
      TimeBase = new(scale, rate),
      ContainerPrivateData = chunk[8..],
    };
  }

  private static MediaStreamInfo _Audio(ReadOnlyMemory<byte> chunk, int index, bool be) {
    if (chunk.Length < 22)
      throw new InvalidDataException("Truncated VID1 AUDH stream header.");
    var span = chunk.Span;
    var code = _U32(span[12..], be);
    var rate = _U32(span[16..], be);
    var channels = span[20];
    if (rate == 0 || rate > int.MaxValue || channels == 0)
      throw new InvalidDataException("Invalid VID1 audio sample rate or channel count.");

    var tag = _Tag(code);
    ReadOnlyMemory<byte> setup = default;
    long? count = null;
    if (code == _APCM) {
      var length = 32 * channels;
      if (chunk.Length - 22 < length)
        throw new InvalidDataException("Truncated VID1 APCM coefficient table.");
      setup = chunk.Slice(22, length);
    } else if (code == _VAUD) {
      if (chunk.Length < 48)
        throw new InvalidDataException("Truncated VID1 VAUD header.");
      count = _U32(span[44..], be);
      var at = 48;
      var identification = _VorbisPacket(chunk, ref at);
      var configuration = _VorbisPacket(chunk, ref at);
      setup = _XiphHeaders(identification, configuration);
    }

    return new() {
      Index = index,
      Kind = MediaStreamKind.Audio,
      Codec = code == _PC16 ? CodecTag.FromCharacters(be ? "twos" : "sowt") : tag,
      Handler = tag,
      CodecId = code switch {
        _PC16 => be ? "A_PCM/INT/BIG" : "A_PCM/INT/LIT",
        _XAPM => "adpcm_ima_xbox",
        _APCM => "adpcm_ndsp",
        _VAUD => "A_VORBIS",
        _ => null,
      },
      SampleRate = (int)rate,
      Channels = channels,
      BitsPerSample = code == _PC16 ? 16 : 0,
      TimeBase = new(1, rate),
      DeclaredFrameCount = count,
      CodecPrivateData = setup,
      ContainerPrivateData = chunk[8..],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(Vid1Container container) {
    ArgumentNullException.ThrowIfNull(container);

    var data = container._data;
    var be = container._bigEndian;
    var video = container._streams.Where(s => s.Kind == MediaStreamKind.Video).ToArray();
    var audio = container._streams.Where(s => s.Kind == MediaStreamKind.Audio).ToArray();
    var samplePositions = new long[container._streams.Count];

    for (var at = container._framesAt; at < data.Length;) {
      if (_ZeroPadding(data.Span[at..]))
        yield break;
      var frame = _ReadChunk(data, at, data.Length, be);
      if (frame.Tag != _FRAM)
        throw new NotSupportedException($"Unsupported VID1 top-level chunk '{_Tag(frame.Tag)}'.");
      if (frame.Bytes.Length < 32)
        throw new InvalidDataException("Truncated VID1 FRAM prefix.");

      var pictureIndex = 0;
      var soundIndex = 0;
      for (var offset = 32; offset < frame.Bytes.Length;) {
        var child = _ReadChunk(frame.Bytes, offset, frame.Bytes.Length, be);
        offset += child.Bytes.Length;
        var bytes = child.Bytes;
        switch (child.Tag) {
          case _VIDD: {
            if (pictureIndex >= video.Length || bytes.Length < 14)
              throw new InvalidDataException("VID1 VIDD has no matching stream or is truncated.");
            var stream = video[pictureIndex++];
            var payload = bytes[14..];
            if (payload.Length < 3)
              throw new InvalidDataException("Truncated VID1 picture header.");
            yield return new(stream.Index, payload, Duration: 1,
              IsKeyFrame: (payload.Span[2] & 0xC0) == 0, ContainerPrivateData: bytes.Slice(8, 6));
            break;
          }

          case _AUDD: {
            if (soundIndex >= audio.Length || bytes.Length < 16)
              throw new InvalidDataException("VID1 AUDD has no matching stream or is truncated.");
            var stream = audio[soundIndex++];
            var size = _U32(bytes.Span[12..], be);
            if (size > bytes.Length - 16)
              throw new InvalidDataException("VID1 AUDD payload crosses its chunk boundary.");
            var payload = bytes.Slice(16, (int)size);
            if (stream.Handler == _Tag(_VAUD)) {
              if (payload.Length < 4)
                throw new InvalidDataException("Truncated VID1 VAUD packet block prefix.");
              var position = 4;
              while (position < payload.Length) {
                if (payload.Length - position < 4 && _ZeroPadding(payload.Span[position..]))
                  break;
                var first = position == 4;
                var packet = _VorbisPacket(payload, ref position);
                yield return new(stream.Index, packet, IsKeyFrame: first,
                  ContainerPrivateData: first ? bytes.Slice(8, 12) : default);
              }
            } else if (!payload.IsEmpty) {
              long? timestamp = null;
              long? duration = null;
              if (stream.Handler == _Tag(_PC16)) {
                var alignment = 2 * stream.Channels;
                if (payload.Length % alignment != 0)
                  throw new InvalidDataException("VID1 PC16 payload is not a whole PCM sample frame.");
                timestamp = samplePositions[stream.Index];
                duration = payload.Length / alignment;
                samplePositions[stream.Index] += duration.Value;
              }

              yield return new(stream.Index, payload, timestamp, timestamp, duration,
                IsKeyFrame: true, ContainerPrivateData: bytes.Slice(8, 8));
            }
            break;
          }

          default:
            throw new NotSupportedException($"Unsupported VID1 FRAM child '{_Tag(child.Tag)}'.");
        }
      }
      at += frame.Bytes.Length;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(Vid1Container container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  private static ReadOnlyMemory<byte> _VorbisPacket(ReadOnlyMemory<byte> bytes, ref int at) {
    if (at >= bytes.Length)
      throw new InvalidDataException("Missing VID1 Vorbis packet length.");
    var span = bytes.Span[at..];
    var bits = (span[0] & 15) + 1;
    var prefix = (bits + 11) / 8;
    if (prefix > span.Length)
      throw new InvalidDataException("Truncated VID1 Vorbis length prefix.");

    var packed = 0;
    for (var i = 0; i < prefix; ++i)
      packed |= span[i] << (8 * i);
    var length = (packed >> 4) & ((1 << bits) - 1);
    if (span[0] == 0x80)
      length = 1;
    if (length == 0 || length > span.Length - prefix)
      throw new InvalidDataException("Invalid VID1 Vorbis packet length.");

    var packet = bytes.Slice(at + prefix, length);
    at += prefix + length;
    return packet;
  }

  private static byte[] _XiphHeaders(ReadOnlyMemory<byte> identification, ReadOnlyMemory<byte> setup) {
    // A standard empty Vorbis comment: packet type, signature, zero vendor length, zero comments, framing bit.
    ReadOnlySpan<byte> comment = [3, (byte)'v', (byte)'o', (byte)'r', (byte)'b', (byte)'i', (byte)'s',
      0, 0, 0, 0, 0, 0, 0, 0, 1];
    using var output = new MemoryStream();
    output.WriteByte(2);
    var length = identification.Length;
    while (length >= 255) {
      output.WriteByte(255);
      length -= 255;
    }

    output.WriteByte((byte)length);
    output.WriteByte((byte)comment.Length);
    output.Write(identification.Span);
    output.Write(comment);
    output.Write(setup.Span);
    return output.ToArray();
  }

  private readonly record struct _Chunk(uint Tag, ReadOnlyMemory<byte> Bytes);

  private static _Chunk _ReadChunk(ReadOnlyMemory<byte> data, int at, int end, bool be) {
    if (at > end - 8)
      throw new InvalidDataException($"Truncated VID1 chunk header at {at}.");
    var header = data.Span[at..];
    var tag = _U32(header, be);
    var length = _U32(header[4..], be);
    if (length < 8 || length > end - at)
      throw new InvalidDataException($"VID1 chunk '{_Tag(tag)}' at {at} crosses its enclosing boundary.");

    return new(tag, data.Slice(at, (int)length));
  }

  private static CodecTag _Tag(uint tag) => new(BinaryPrimitives.ReverseEndianness(tag));

  private static bool _ZeroPadding(ReadOnlySpan<byte> bytes) {
    foreach (var value in bytes)
      if (value != 0)
        return false;
    return true;
  }

  private static ushort _U16(ReadOnlySpan<byte> span, bool be)
    => be ? BinaryPrimitives.ReadUInt16BigEndian(span) : BinaryPrimitives.ReadUInt16LittleEndian(span);

  private static uint _U32(ReadOnlySpan<byte> span, bool be)
    => be ? BinaryPrimitives.ReadUInt32BigEndian(span) : BinaryPrimitives.ReadUInt32LittleEndian(span);
}
