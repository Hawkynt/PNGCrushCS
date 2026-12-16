using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Pmv;

/// <summary>Return to Zork's MOVE/MHED/MFRM movie stream.</summary>
public sealed class PmvContainer : IVideoContainerReader<PmvContainer> {

  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("PMV ");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("PMVA");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly ReadOnlyMemory<byte> _header;
  private readonly int _firstFrame;
  private readonly long _end;
  private readonly int _fps;
  private readonly int _sampleRate;
  private readonly uint _frames;
  private readonly int _width;
  private readonly int _height;
  private readonly bool _hasAudio;

  private PmvContainer(byte[] data) {
    if (data.Length < 16 || MatchesSignature(data) != true)
      throw new NotSupportedException("PMV requires MOVE followed by MHED.");
    this._data = data;
    this._end = 8L + U32(data, 4);
    var size = U32(data, 12);
    if (size < 826 || size > data.Length - 16 || 16L + size > this._end)
      throw new InvalidDataException("PMV MHED is truncated or too short.");
    this._header = this._data.Slice(16, (int)size);
    this._firstFrame = 16 + (int)size;
    this._frames = U32(this._header.Span, 6);
    this._sampleRate = U16(this._header.Span, 12);
    this._fps = U16(this._header.Span, 14);
    if (this._fps == 0)
      throw new InvalidDataException("PMV MHED has zero FPS.");

    // Discover the first picture and whether an audio part occurs, without retaining packets.
    var at = this._firstFrame;
    while (at < this._end && this._data.Length - at >= 8) {
      var remaining = this._data.Span[at..];
      var length = 8L + U32(remaining, 4);
      if (length > remaining.Length || length > this._end - at || !remaining[..4].SequenceEqual("MFRM"u8))
        break;
      try {
        var parts = ParseFrame(this._data.Slice(at, (int)length));
        if (!parts.Audio.IsEmpty)
          this._hasAudio = true;
        if (!parts.Image.IsEmpty && this._width == 0) {
          this._width = U16(parts.Image.Span, 8);
          this._height = U16(parts.Image.Span, 10);
        }
      } catch (InvalidDataException) {
        break; // ReadPackets reports the failure at the offending frame.
      }
      if (this._hasAudio && this._width != 0)
        break;
      at += (int)length;
    }
  }

  public static string PrimaryExtension => ".pmv";
  public static string[] FileExtensions => [".pmv", ".mmv", ".lmv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 12 && header[..4].SequenceEqual("MOVE"u8) && header.Slice(8, 4).SequenceEqual("MHED"u8) ? true : null;

  public static PmvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static PmvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static PmvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return new(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(PmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec,
      Width = container._width, Height = container._height, BitsPerPixel = 8,
      FrameRate = new(container._fps, 1), TimeBase = new(1, container._fps),
      DeclaredFrameCount = container._frames,
      CodecPrivateData = container._header.Slice(58, 768),
      ContainerPrivateData = container._header,
    };
    if (!container._hasAudio)
      return [video];
    return [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec,
      SampleRate = container._sampleRate, Channels = 1, BitsPerSample = 8,
      TimeBase = container._sampleRate > 0 ? new(1, container._sampleRate) : Rational.Unknown,
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(PmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var at = container._firstFrame;
    long frame = 0, samples = 0;
    while (at < container._end) {
      if (container._data.Length - at < 8 || container._end - at < 8)
        throw new InvalidDataException("Truncated PMV MFRM header.");
      var length = 8L + U32(container._data.Span, at + 4);
      if (length > container._data.Length - at || length > container._end - at)
        throw new InvalidDataException("Truncated PMV MFRM payload.");
      var chunk = container._data.Slice(at, (int)length);
      var parts = ParseFrame(chunk);
      yield return new(0, chunk, frame, frame, Duration: 1);
      ++frame;
      if (!parts.Audio.IsEmpty) {
        var duration = AudioSamples(parts.Audio);
        yield return new(1, parts.Audio, samples, samples, Duration: duration);
        samples += duration;
      }
      at += (int)length;
    }
    if (frame != container._frames || container._end != container._data.Length)
      throw new InvalidDataException("PMV MOVE length or MHED frame count does not match the file.");
  }

  public static VideoMetadata Metadata(PmvContainer container) {
    var streams = Streams(container);
    var metadata = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      metadata[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = metadata };
  }

  internal static long AudioSamples(ReadOnlyMemory<byte> part) => (long)U16(part.Span, 4) * U16(part.Span, 6);

  internal static (ReadOnlyMemory<byte> Audio, ReadOnlyMemory<byte> Image, ReadOnlyMemory<byte> Palette) ParseFrame(ReadOnlyMemory<byte> chunk) {
    var span = chunk.Span;
    if (span.Length < 28 || !span[..4].SequenceEqual("MFRM"u8) || U32(span, 4) != span.Length - 8)
      throw new InvalidDataException("PMV packet must be a complete MFRM chunk.");
    var audio = U32(span, 16);
    var image = U32(span, 20);
    var palette = U32(span, 24);
    var a = _Part(chunk, audio, image, palette, 8);
    var i = _Part(chunk, image, audio, palette, 26);
    var p = _Part(chunk, palette, audio, image, 8);
    if (!i.IsEmpty && (U32(i.Span, 0) + 4L > i.Length || U32(i.Span, 0) < 22 || U16(i.Span, 8) == 0 || U16(i.Span, 10) == 0))
      throw new InvalidDataException("Invalid PMV image size or dimensions.");
    if (!p.IsEmpty && ((!p.Span[..4].SequenceEqual("PALT"u8) && U32(p.Span, 0) != 0) || U32(p.Span, 4) > p.Length - 8))
      throw new InvalidDataException("Invalid PMV PALT chunk.");
    return (a, i, p);
  }

  private static ReadOnlyMemory<byte> _Part(ReadOnlyMemory<byte> chunk, uint start, uint other, uint third, int minimum) {
    if (start == 0)
      return default;
    if (start < 28 || start >= chunk.Length || start == other || start == third)
      throw new InvalidDataException("Invalid PMV frame part offset.");
    var end = (uint)chunk.Length;
    if (other > start && other < end) end = other;
    if (third > start && third < end) end = third;
    if (end - start < minimum)
      throw new InvalidDataException("Truncated PMV frame part.");
    return chunk.Slice((int)start, (int)(end - start));
  }

  internal static uint U32(ReadOnlySpan<byte> span, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(span[offset..]);
  internal static ushort U16(ReadOnlySpan<byte> span, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(span[offset..]);
}
