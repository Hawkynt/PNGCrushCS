using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Moflex;

/// <summary>Demultiplexes Nintendo 3DS MOFLEX endpoint packets without decoding their contents.</summary>
[FormatMimeType("video/x-moflex")]
public sealed class MoflexContainer : IVideoContainerReader<MoflexContainer> {

  private readonly ReadOnlyMemory<byte> _data;
  private readonly MediaStreamInfo[] _streams;

  private MoflexContainer(ReadOnlyMemory<byte> data, MediaStreamInfo[] streams) {
    this._data = data;
    this._streams = streams;
  }

  public static string PrimaryExtension => ".moflex";
  public static string[] FileExtensions => [".moflex"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 16 && header[0] == 0x4C && header[1] == 0x32
      && BinaryPrimitives.ReadUInt16BigEndian(header[12..]) >= 15
      && header[14] is >= 1 and <= 4 && header[15] == _DescriptorLength(header[14]) ? true : null;

  public static MoflexContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static MoflexContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static MoflexContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MoflexContainer container) => container._streams;

  public static VideoMetadata Metadata(MoflexContainer container)
    => new() { Streams = container._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray() };

  private static MoflexContainer _Open(ReadOnlyMemory<byte> data) {
    var at = 0;
    var size = 0;
    ulong timestamp = 0;
    var streams = _ReadSync(data, ref at, ref size, ref timestamp);
    return new(data, streams);
  }

  private static int _DescriptorLength(int type) => type switch {
    1 => 12, 2 => 6, 3 => 13, 4 => 2, _ => 0,
  };

  private static MediaStreamInfo[] _ReadSync(ReadOnlyMemory<byte> data, ref int at, ref int size, ref ulong timestamp) {
    var start = at;
    var span = data.Span;
    _Require(at, 14, span.Length);
    if (span[at] != 0x4C || span[at + 1] != 0x32)
      throw new InvalidDataException("MOFLEX synchronization signature missing.");
    timestamp = BinaryPrimitives.ReadUInt64BigEndian(span[(at + 4)..]) & 0x7FFFFFFFFFFFFFFFUL;
    size = BinaryPrimitives.ReadUInt16BigEndian(span[(at + 12)..]) + 1;
    if (size < 16)
      throw new InvalidDataException("MOFLEX synchronization block is too small.");
    at += 14;
    var limit = (int)Math.Min(data.Length, (long)start + size);
    var streams = new List<MediaStreamInfo>();
    while (true) {
      var type = _Variable(span, ref at, limit);
      var length = _Variable(span, ref at, limit);
      _Require(at, length, limit);
      if (type == 0) {
        at += length;
        break;
      }
      var expected = _DescriptorLength(type);
      if (expected == 0)
        throw new NotSupportedException($"MOFLEX synchronization descriptor type {type} is not supported.");
      if (length != expected)
        throw new InvalidDataException($"MOFLEX descriptor {type} has length {length}, expected {expected}.");
      var descriptor = span.Slice(at, length);
      if (descriptor[0] != streams.Count)
        throw new NotSupportedException($"MOFLEX non-contiguous or duplicate endpoint {descriptor[0]}.");
      var raw = new byte[length + 1];
      raw[0] = (byte)type;
      descriptor.CopyTo(raw.AsSpan(1));
      streams.Add(_Describe(raw));
      at += length;
    }
    if (streams.Count == 0)
      throw new InvalidDataException("MOFLEX synchronization block declares no endpoints.");
    return streams.ToArray();
  }

  internal static MediaStreamInfo Describe(ReadOnlyMemory<byte> raw) => _Describe(raw);

  private static MediaStreamInfo _Describe(ReadOnlyMemory<byte> raw) {
    var d = raw.Span;
    var type = d[0];
    var codec = d[2];
    if (type is 1 or 3) {
      var rate = BinaryPrimitives.ReadUInt16BigEndian(d[3..]);
      var scale = BinaryPrimitives.ReadUInt16BigEndian(d[5..]);
      var width = BinaryPrimitives.ReadUInt16BigEndian(d[7..]);
      var height = BinaryPrimitives.ReadUInt16BigEndian(d[9..]);
      if (rate == 0 || scale == 0 || width == 0 || height == 0)
        throw new InvalidDataException("MOFLEX video descriptor has invalid geometry or rate.");
      return new() {
        Index = d[1], Kind = MediaStreamKind.Video,
        Codec = codec == 0 ? CodecTag.FromCharacters("MOBI") : CodecTag.None,
        CodecId = codec == 0 ? "mobiclip" : $"moflex-video-{codec}",
        Width = width, Height = height, FrameRate = new(rate, scale), TimeBase = new(scale, rate),
        ContainerPrivateData = raw,
      };
    }
    if (type == 2) {
      var rate = ((d[3] << 16) | (d[4] << 8) | d[5]) + 1;
      return new() {
        Index = d[1], Kind = MediaStreamKind.Audio,
        Codec = codec switch { 0 => CodecTag.FromCharacters("FAST"), 1 => CodecTag.FromCharacters("IMOF"), 2 => CodecTag.FromCharacters("s16l"), _ => CodecTag.None },
        CodecId = codec switch { 0 => "fastaudio", 1 => "adpcm_ima_moflex", 2 => "pcm_s16le", _ => $"moflex-audio-{codec}" },
        SampleRate = rate, Channels = d[6] + 1, BitsPerSample = codec == 2 ? 16 : 0,
        TimeBase = new(1, rate), ContainerPrivateData = raw,
      };
    }
    return new() { Index = d[1], Kind = MediaStreamKind.Data, CodecId = $"moflex-timeline-{codec}", ContainerPrivateData = raw };
  }

  public static IEnumerable<CodedPacket> ReadPackets(MoflexContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var streams = container._streams;
    var pending = new MemoryStream?[streams.Length];
    var at = 0;
    var size = 0;
    ulong timestamp = 0;
    try {
      while (at < data.Length) {
        var start = at;
        if (data.Length - at >= 2 && data.Span[at] == 0x4C && data.Span[at + 1] == 0x32) {
          var repeated = _ReadSync(data, ref at, ref size, ref timestamp);
          if (repeated.Length != streams.Length || repeated.Where((s, i) => !s.ContainerPrivateData.Span.SequenceEqual(streams[i].ContainerPrivateData.Span)).Any())
            throw new NotSupportedException("MOFLEX changes its endpoint descriptors during playback.");
        }
        var blockEnd = (int)Math.Min(data.Length, (long)start + size);
        _Require(at, 1, blockEnd);
        var flags = data.Span[at++];
        if ((flags & 2) != 0) {
          _Require(at, 2, blockEnd);
          at += 2;
        }
        var terminated = false;
        while (at < blockEnd) {
          if (data.Span[at] == 0) {
            ++at;
            terminated = true;
            break;
          }
          var bits = new _Bits(data, at, blockEnd);
          var endpoint = (int)bits.Read(bits.Width(8));
          if (endpoint >= streams.Length)
            throw new InvalidDataException($"MOFLEX packet references undeclared endpoint {endpoint}.");
          var endFrame = bits.Read(1) != 0;
          Int128 delta = 0;
          if (endFrame) {
            bits.Read(bits.Width(32));
            var negative = bits.Read(1) != 0;
            var magnitude = bits.Read(26 + 2 * bits.Width(19));
            delta = negative ? -(Int128)magnitude : magnitude;
          }
          var length = (int)bits.Read(13) + 1;
          at = bits.NextByte;
          _Require(at, length, blockEnd);
          var fragment = data.Slice(at, length);
          at += length;

          if (!endFrame) {
            var buffer = pending[endpoint] ??= new MemoryStream();
            buffer.Write(fragment.Span);
            continue;
          }

          var payload = fragment;
          if (pending[endpoint] is { } accumulated) {
            accumulated.Write(fragment.Span);
            payload = accumulated.ToArray();
            accumulated.Dispose();
            pending[endpoint] = null;
          }

          var stream = streams[endpoint];
          var pts = timestamp == 0 || !stream.TimeBase.IsKnown
            ? (long?)null
            : _ToTicks((Int128)timestamp - 1 + delta, stream.TimeBase);
          var isVideo = stream.Kind == MediaStreamKind.Video;
          yield return new(endpoint, payload, pts, pts, isVideo ? 1L : null,
            !isVideo || (payload.Span[0] & 0x80) != 0);
        }

        if ((flags & 1) == 0) {
          if ((long)start + size > data.Length)
            throw new InvalidDataException("Truncated MOFLEX fixed-size block.");
          at = start + size;
        } else if (!terminated && (long)start + size > data.Length)
          throw new InvalidDataException("Truncated MOFLEX variable-size block.");
      }
      if (pending.Any(p => p != null))
        throw new InvalidDataException("MOFLEX ends with an incomplete endpoint frame.");
    } finally {
      foreach (var buffer in pending)
        buffer?.Dispose();
    }
  }

  internal static long ToMicroseconds(long ticks, Rational timeBase) {
    if (!timeBase.IsKnown || timeBase.Numerator <= 0 || timeBase.Denominator <= 0)
      throw new InvalidDataException("MOFLEX timestamp requires a positive time base.");
    return _Rounded((Int128)ticks * timeBase.Numerator * 1_000_000, timeBase.Denominator);
  }

  private static long _ToTicks(Int128 micros, Rational timeBase)
    => _Rounded(micros * timeBase.Denominator, (Int128)timeBase.Numerator * 1_000_000);

  private static long _Rounded(Int128 numerator, Int128 denominator) {
    var result = (numerator + (numerator < 0 ? -denominator / 2 : denominator / 2)) / denominator;
    if (result < long.MinValue || result > long.MaxValue)
      throw new InvalidDataException("MOFLEX timestamp is outside the supported range.");
    return (long)result;
  }

  private static void _Require(int at, int length, int limit) {
    if (at < 0 || length < 0 || at > limit || length > limit - at)
      throw new InvalidDataException($"Truncated MOFLEX block at byte {at}.");
  }

  private static int _Variable(ReadOnlySpan<byte> span, ref int at, int limit) {
    var value = 0;
    for (var i = 0; i < 4; ++i) {
      _Require(at, 1, limit);
      var next = span[at++];
      value = (value << 7) | (next & 0x7F);
      if ((next & 0x80) == 0)
        return value;
    }
    throw new InvalidDataException("MOFLEX variable integer exceeds four bytes.");
  }

  private sealed class _Bits(ReadOnlyMemory<byte> data, int at, int limit) {
    private long _bit = (long)at * 8;
    public int NextByte => (int)((this._bit + 7) / 8);

    public ulong Read(int count) {
      if (count is < 0 or > 64 || this._bit + count > (long)limit * 8)
        throw new InvalidDataException("Truncated or oversized MOFLEX endpoint header.");
      ulong result = 0;
      for (var i = 0; i < count; ++i, ++this._bit)
        result = (result << 1) | (uint)((data.Span[(int)(this._bit / 8)] >> (7 - (int)(this._bit % 8))) & 1);
      return result;
    }

    public int Width(int maximum) {
      for (var width = 1; width <= maximum; ++width)
        if (this.Read(1) != 0)
          return width;
      throw new InvalidDataException("MOFLEX endpoint header has an oversized unary width.");
    }
  }
}
