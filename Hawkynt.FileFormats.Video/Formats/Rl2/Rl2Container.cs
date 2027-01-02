using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.Rl2;

/// <summary>Indexed Entertainment Software Partners RL2 video and unsigned PCM audio.</summary>
[FormatMimeType("video/x-rl2")]
public sealed class Rl2Container : IVideoContainerReader<Rl2Container> {
  internal const int HeaderSize = 804;
  internal const int ConfigurationSize = 774;
  internal static readonly CodecTag VideoCodec = Rl2VideoDecoder.Tag;
  internal static readonly CodecTag AudioCodec = new(1);

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _table;
  private readonly int _count;
  private readonly int _channels;
  private readonly int _rate;
  private readonly int _samplesPerFrame;
  private readonly bool _hasSound;

  private Rl2Container(ReadOnlyMemory<byte> data) {
    var header = data.Span;
    if (header.Length < HeaderSize || MatchesSignature(header) != true)
      throw new InvalidDataException("Invalid or truncated RL2 header.");
    var background = header.Slice(8, 4).SequenceEqual("RLV3"u8) ? _U32(header, 4) : 0u;
    var count = _U32(header, 16);
    var table = HeaderSize + (long)background;
    var end = table + 12L * count;
    if (end > data.Length)
      throw new InvalidDataException("RL2 background or chunk index is truncated.");
    if (_U16(header, 30) >= 64000)
      throw new InvalidDataException("RL2 drawing offset is outside the viewport.");
    if (_U16(header, 22) != 0) {
      this._channels = _U16(header, 26);
      this._rate = _U16(header, 24);
      this._samplesPerFrame = _U16(header, 28);
      if (this._channels is < 1 or > 42 || this._rate == 0 || this._samplesPerFrame == 0)
        throw new InvalidDataException("Invalid RL2 PCM geometry or timing.");
    }
    this._data = data;
    this._table = (int)table;
    this._count = (int)count;

    var previousEnd = end;
    for (var i = 0; i < this._count; ++i) {
      var (offset, size, sound) = this._Entry(i);
      var audioSize = sound & 0xFFFF;
      if (offset < previousEnd || size > int.MaxValue || audioSize > size)
        throw new InvalidDataException($"Invalid RL2 index entry {i}.");
      if (this._channels == 0 ? audioSize != 0 : audioSize % this._channels != 0)
        throw new InvalidDataException($"Invalid RL2 PCM size in index entry {i}.");
      this._hasSound |= audioSize != 0;
      previousEnd = (long)offset + size;
    }
  }

  public static string PrimaryExtension => ".rl2";
  public static string[] FileExtensions => [".rl2"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 12 && header[..4].SequenceEqual("FORM"u8)
      && (header.Slice(8, 4).SequenceEqual("RLV2"u8) || header.Slice(8, 4).SequenceEqual("RLV3"u8));

  public static Rl2Container FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static Rl2Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static Rl2Container FromFile(FileInfo file) => FromBytes(File.ReadAllBytes(file.FullName));

  public static IReadOnlyList<MediaStreamInfo> Streams(Rl2Container container) {
    var scale = container._channels == 0 ? 1103 : container._samplesPerFrame;
    var rate = container._channels == 0 ? 11025 : container._rate;
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "rl2",
      Width = 320, Height = 200, BitsPerPixel = 8,
      TimeBase = new(scale, rate), FrameRate = new(rate, scale),
      DeclaredFrameCount = container._count,
      CodecPrivateData = container._data.Slice(30, container._table - 30),
      ContainerPrivateData = container._data[..30],
    };
    // A film may state sound only for the sake of its frame rate, as the writer here does.
    return !container._hasSound ? [video] : [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec, CodecId = "pcm_u8",
      SampleRate = rate, Channels = container._channels, BitsPerSample = 8, TimeBase = new(1, rate),
    }];
  }

  public static VideoMetadata Metadata(Rl2Container container) {
    var timeBase = Streams(container)[0].TimeBase;
    var ticks = (Int128)container._count * timeBase.Numerator * TimeSpan.TicksPerSecond / timeBase.Denominator;
    return new() {
      Duration = ticks <= long.MaxValue ? TimeSpan.FromTicks((long)ticks) : null,
      Streams = !container._hasSound
        ? [new(0, MediaStreamKind.Video, VideoCodec)]
        : [new(0, MediaStreamKind.Video, VideoCodec), new(1, MediaStreamKind.Audio, AudioCodec)],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(Rl2Container container) => _Walk(container, null);

  public static IEnumerable<CodedPacket> ReadPackets(Rl2Container container, int streamIndex)
    => streamIndex is 0 or 1 ? _Walk(container, streamIndex) : [];

  private static IEnumerable<CodedPacket> _Walk(Rl2Container container, int? streamIndex) {
    long samples = 0;
    for (var i = 0; i < container._count; ++i) {
      var (offset, _, sound) = container._Entry(i);
      var audioSize = (int)(sound & 0xFFFF);
      if (audioSize != 0) {
        var duration = audioSize / container._channels;
        if (streamIndex is null or 1)
          yield return new(1, container._Payload(offset, audioSize), samples, samples, duration, true);
        samples += duration;
      }
      if (streamIndex is null or 0)
        yield return ReadVideoFrame(container, i);
    }
  }

  /// <summary>Reads one independently coded picture directly through the chunk index.</summary>
  public static CodedPacket ReadVideoFrame(Rl2Container container, int frameIndex) {
    if ((uint)frameIndex >= (uint)container._count)
      throw new ArgumentOutOfRangeException(nameof(frameIndex));
    var (offset, size, sound) = container._Entry(frameIndex);
    var audioSize = (int)(sound & 0xFFFF);
    return new(0, container._Payload((long)offset + audioSize, (int)size - audioSize),
      frameIndex, frameIndex, 1, true,
      ContainerPrivateData: container._data.Slice(container._table + 8 * container._count + 4 * frameIndex + 2, 2));
  }

  private (uint Offset, uint Size, uint Sound) _Entry(int i) {
    var data = this._data.Span;
    return (_U32(data, this._table + 4 * (this._count + i)),
      _U32(data, this._table + 4 * i), _U32(data, this._table + 4 * (2 * this._count + i)));
  }

  private ReadOnlyMemory<byte> _Payload(long offset, int size) {
    if (offset > this._data.Length || size > this._data.Length - offset)
      throw new InvalidDataException($"RL2 packet at byte {offset} is truncated.");
    return this._data.Slice((int)offset, size);
  }

  private static uint _U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
  private static ushort _U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
}
