using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Smush;

/// <summary>An opaque SAN frame subchunk, including embedded audio and game commands.</summary>
/// <param name="FrameIndex">Zero-based FRME ordinal in the animation.</param>
/// <param name="Tag">The subchunk's FourCC.</param>
/// <param name="Data">The original payload without its chunk header or alignment byte.</param>
public readonly record struct SmushSanFrameChunk(long FrameIndex, CodecTag Tag, ReadOnlyMemory<byte> Data) {

  /// <summary>PSAD or an IACT command explicitly identifying audio.</summary>
  public bool IsAudio => this.Tag == CodecTag.FromCharacters("PSAD")
    || (this.Tag == CodecTag.FromCharacters("IACT") && this.Data.Length >= 8
      && BinaryPrimitives.ReadUInt16LittleEndian(this.Data.Span) == 8
      && BinaryPrimitives.ReadUInt16LittleEndian(this.Data.Span[2..]) == 46);
}

/// <summary>LucasArts SMUSH ANIM and SANM movies, with opaque coded packets.</summary>
[FormatMimeType("video/x-smush")]
public sealed class SmushContainer : IVideoContainerReader<SmushContainer> {

  private readonly ReadOnlyMemory<byte> _data;
  private readonly long _end;
  private readonly int _start;
  private readonly bool _sanm;
  private readonly MediaStreamInfo[] _streams;

  private SmushContainer(ReadOnlyMemory<byte> data) {
    if (!_MatchesUncompressed(data.Span))
      throw new InvalidDataException("Expected SMUSH ANIM/AHDR or SANM/SHDR.");

    this._data = data;
    this._sanm = data.Span.StartsWith("SANM"u8);
    this._end = 8L + BinaryPrimitives.ReadUInt32BigEndian(data.Span[4..]);
    var at = 8;
    var header = _ReadChunk(data, ref at, this._end);
    var h = header.Payload.Span;
    int rate = 15, width = 0, height = 0, sampleRate = 0, channels = 0;
    long count;
    byte[] extra = [];
    if (!this._sanm) {
      if (h.Length < 774)
        throw new InvalidDataException("SMUSH AHDR is missing its palette.");
      var revision = BinaryPrimitives.ReadUInt16LittleEndian(h);
      count = BinaryPrimitives.ReadUInt16LittleEndian(h[2..]);
      if (revision > 1) {
        if (h.Length < 786)
          throw new InvalidDataException("SMUSH extended AHDR is truncated.");
        var declaredRate = BinaryPrimitives.ReadUInt32LittleEndian(h[774..]);
        rate = declaredRate is >= 1 and <= 70 ? (int)declaredRate : 12;
      }
      extra = new byte[1026];
      h[..2].CopyTo(extra);
      for (var i = 0; i < 256; ++i) {
        var offset = 6 + 3 * i;
        extra[2 + 4 * i] = h[offset + 2];
        extra[3 + 4 * i] = h[offset + 1];
        extra[4 + 4 * i] = h[offset];
      }
    } else {
      if (h.Length < 14)
        throw new InvalidDataException("SMUSH SHDR is truncated.");
      count = BinaryPrimitives.ReadUInt16LittleEndian(h[2..]);
      width = BinaryPrimitives.ReadUInt16LittleEndian(h[8..]);
      height = BinaryPrimitives.ReadUInt16LittleEndian(h[10..]);
      if (width == 0 || height == 0)
        throw new InvalidDataException("SMUSH SHDR has no picture dimensions.");
      var flhd = _ReadChunk(data, ref at, this._end);
      if (flhd.Tag != "FLHD")
        throw new InvalidDataException("SMUSH SANM requires FLHD.");
      var inner = 0;
      while (inner < flhd.Payload.Length) {
        var descriptor = _ReadChunk(flhd.Payload, ref inner, flhd.Payload.Length);
        switch (descriptor.Tag) {
          case "Wave":
            if (descriptor.Payload.Length < 8 || sampleRate != 0)
              throw new InvalidDataException("Invalid or duplicate SMUSH Wave descriptor.");
            var sr = BinaryPrimitives.ReadUInt32LittleEndian(descriptor.Payload.Span);
            var ch = BinaryPrimitives.ReadUInt32LittleEndian(descriptor.Payload.Span[4..]);
            if (sr is 0 or > int.MaxValue || ch is 0 or > int.MaxValue)
              throw new InvalidDataException("Invalid SMUSH Wave sample rate or channels.");
            sampleRate = (int)sr;
            channels = (int)ch;
            break;
          case "Bl16":
          case "ANNO":
            break;
          default:
            // No known stream mapping; the original descriptor remains in the retained header.
            break;
        }
      }
    }
    if (count == 0)
      throw new InvalidDataException("SMUSH declares zero frames.");

    // Preserve annotations preceding the first frame in the container-private header.
    while (at <= data.Length - 8 && data.Span.Slice(at, 4).SequenceEqual("ANNO"u8))
      _ReadChunk(data, ref at, this._end);
    this._start = at;
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("SANM"),
      Width = width,
      Height = height,
      BitsPerPixel = this._sanm ? 16 : 8,
      TimeBase = new Rational(1, rate),
      FrameRate = new Rational(rate, 1),
      DeclaredFrameCount = count,
      CodecPrivateData = extra,
      ContainerPrivateData = data[..at],
    };
    this._streams = sampleRate == 0 ? [video] : [video, new MediaStreamInfo {
      Index = 1,
      Kind = MediaStreamKind.Audio,
      Codec = CodecTag.FromCharacters("VIMA"),
      SampleRate = sampleRate,
      Channels = channels,
      TimeBase = new Rational(1, sampleRate),
    }];
  }

  public static string PrimaryExtension => ".san";
  public static string[] FileExtensions => [".san", ".snm", ".nut", ".znm"];

  private const int _MAX_INFLATED_SIZE = 512 * 1024 * 1024;

  private static bool _MatchesUncompressed(ReadOnlySpan<byte> header)
    => header.Length >= 12 && ((header.StartsWith("ANIM"u8) && header[8..].StartsWith("AHDR"u8))
      || (header.StartsWith("SANM"u8) && header[8..].StartsWith("SHDR"u8)));

  private static bool _IsGzip(ReadOnlySpan<byte> data)
    => data.Length >= 3 && data[0] == 0x1f && data[1] == 0x8b && data[2] == 8;

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (_MatchesUncompressed(header))
      return true;
    if (!_IsGzip(header))
      return null;
    try {
      using var source = new MemoryStream(header[..Math.Min(header.Length, 4096)].ToArray());
      using var gzip = new GZipStream(source, CompressionMode.Decompress);
      Span<byte> prefix = stackalloc byte[12];
      return gzip.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false) == prefix.Length
        && _MatchesUncompressed(prefix) ? true : null;
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static byte[] _Inflate(byte[] data) {
    using var source = new MemoryStream(data, writable: false);
    using var gzip = new GZipStream(source, CompressionMode.Decompress);
    Span<byte> prefix = stackalloc byte[12];
    if (gzip.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false) != prefix.Length
        || !_MatchesUncompressed(prefix))
      throw new InvalidDataException("Gzip payload is not a SMUSH movie.");
    var expected = 8L + BinaryPrimitives.ReadUInt32BigEndian(prefix[4..]);
    if (expected < prefix.Length || expected > _MAX_INFLATED_SIZE)
      throw new InvalidDataException("SMUSH gzip movie length exceeds the supported bounds.");
    using var output = new MemoryStream();
    output.Write(prefix);
    var buffer = new byte[8192];
    int read;
    while ((read = gzip.Read(buffer, 0, buffer.Length)) != 0) {
      if (output.Length + read > expected)
        throw new InvalidDataException("SMUSH gzip payload exceeds its declared movie size.");
      output.Write(buffer, 0, read);
    }
    if (output.Length != expected)
      throw new InvalidDataException("SMUSH gzip payload is truncated.");
    return output.ToArray();
  }

  public static SmushContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static SmushContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(_IsGzip(data) ? _Inflate(data) : data);
  }

  public static SmushContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(SmushContainer container) => container._streams;

  public static IEnumerable<CodedPacket> ReadPackets(SmushContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var at = container._start;
    long video = 0, audio = 0;
    uint frame = 0;
    while (at < container._end) {
      var chunk = _ReadChunk(container._data, ref at, container._end);
      if (chunk.Tag != "FRME")
        throw new NotSupportedException($"Unsupported SMUSH movie chunk '{chunk.Tag}'.");
      if (!container._sanm) {
        yield return new(0, chunk.Payload, video, video, 1);
        ++video;
        continue;
      }

      var inner = 0;
      var group = new byte[4];
      BinaryPrimitives.WriteUInt32LittleEndian(group, frame++);
      if (chunk.Payload.IsEmpty)
        throw new InvalidDataException("Empty SMUSH SANM FRME.");
      while (inner < chunk.Payload.Length) {
        var part = _ReadChunk(chunk.Payload, ref inner, chunk.Payload.Length);
        switch (part.Tag) {
          case "Bl16":
            if (part.Payload.Length < 560)
              throw new InvalidDataException("SMUSH Bl16 packet is missing its codec header.");
            var key = BinaryPrimitives.ReadUInt16LittleEndian(part.Payload.Span[16..]) == 0;
            yield return new(0, part.Payload, video, video, 1, key, ContainerPrivateData: group);
            ++video;
            break;
          case "Wave":
            if (container._streams.Length != 2)
              throw new InvalidDataException("SMUSH Wave packet has no FLHD descriptor.");
            var duration = WaveDuration(part.Payload.Span);
            yield return new(1, part.Payload, audio, audio, duration, true, ContainerPrivateData: group);
            audio += duration;
            break;
          default:
            throw new NotSupportedException($"Unsupported SMUSH SANM frame chunk '{part.Tag}'.");
        }
      }
    }
    if (at != container._data.Length)
      throw new InvalidDataException("SMUSH movie size does not match the file length.");
  }

  /// <summary>Walks SAN frame objects, palette changes, embedded audio and game data without decoding.</summary>
  /// <remarks>
  /// The ordinary packet walk deliberately follows FFmpeg's composite FRME layout. This independent
  /// view exposes individual subchunks without duplicating them as independently timed media streams.
  /// </remarks>
  public static IEnumerable<SmushSanFrameChunk> ReadSanFrameChunks(SmushContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    if (container._sanm)
      throw new NotSupportedException("SANM exposes Bl16 and Wave as ordinary packets; SAN frame subchunks are ANIM-only.");
    long frameIndex = 0;
    foreach (var packet in ReadPackets(container)) {
      var at = 0;
      while (at < packet.Data.Length) {
        var part = _ReadChunk(packet.Data, ref at, packet.Data.Length);
        // FFmpeg's SAN decoder accepts odd chunks both with and without a zero alignment byte.
        if ((at & 1) != 0 && at < packet.Data.Length && packet.Data.Span[at] == 0)
          ++at;
        yield return new(frameIndex, CodecTag.FromCharacters(part.Tag), part.Payload);
      }
      ++frameIndex;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(SmushContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(SmushContainer container) {
    var streams = container._streams;
    var declared = new MediaStreamMetadata[streams.Length];
    for (var i = 0; i < streams.Length; ++i)
      declared[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = declared };
  }

  internal static long WaveDuration(ReadOnlySpan<byte> payload) {
    if (payload.Length < 13)
      throw new InvalidDataException("SMUSH Wave packet is truncated.");
    var count = BinaryPrimitives.ReadUInt32BigEndian(payload);
    return count == uint.MaxValue ? BinaryPrimitives.ReadUInt32BigEndian(payload[8..]) : count;
  }

  private static (string Tag, ReadOnlyMemory<byte> Payload) _ReadChunk(ReadOnlyMemory<byte> data, ref int at, long end) {
    if (at + 8L > end || at > data.Length - 8)
      throw new InvalidDataException($"Truncated SMUSH chunk header at {at}.");
    var h = data.Span.Slice(at, 8);
    var size = BinaryPrimitives.ReadUInt32BigEndian(h[4..]);
    var next = at + 8L + size;
    var tag = Encoding.ASCII.GetString(h[..4]);
    if (next > end || next > data.Length)
      throw new InvalidDataException($"Truncated SMUSH '{tag}' chunk at {at}.");
    var payload = data.Slice(at + 8, (int)size);
    at = (int)next;
    return (tag, payload);
  }
}
