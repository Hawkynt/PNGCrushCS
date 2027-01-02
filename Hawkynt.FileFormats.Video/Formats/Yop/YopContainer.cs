using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Codecs.Yop;
using FileFormat.Core;

namespace FileFormat.Yop;

/// <summary>Psygnosis YOP films: blocks of one size, each with a palette, sound and a picture.</summary>
/// <remarks>
/// Converted from FFmpeg <c>libavformat/yop.c</c> (Mohamed Naufal Basheer, 2010; Thomas P. Higdon, 2009; LGPL-2.1-or-later);
/// see <c>SPEC.md</c> and <c>THIRD-PARTY-NOTICE.Yop.txt</c>.
/// </remarks>
[FormatMimeType("video/x-yop")]
public sealed class YopContainer : IVideoContainerReader<YopContainer> {

  internal const int SectorSize = 2048;
  internal const int SampleRate = 22050;

  /// <summary>The bytes of a sound block that are played; the block itself may be longer.</summary>
  internal const int SoundBytes = 920;
  internal const int SamplesPerBlock = 2 * SoundBytes;

  internal const int FrameCountAt = 4, RateAt = 6, SectorsAt = 7, WidthAt = 8, HeightAt = 10, ConfigurationAt = 12, SoundBlockAt = 18, SoundUsedAt = 20;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _count, _rate, _frameSize, _paletteEnd, _soundBlock;
  private readonly bool _hasSound;

  private YopContainer(ReadOnlyMemory<byte> data) {
    var header = data.Span;
    if (header.Length < SectorSize || MatchesSignature(header) != true)
      throw new InvalidDataException("Invalid or truncated YOP header.");

    this._data = data;
    this._count = _U16(header, FrameCountAt);
    this._rate = header[RateAt];
    this._frameSize = header[SectorsAt] * SectorSize;
    this._soundBlock = _U16(header, SoundBlockAt);
    this._paletteEnd = new YopPalette(header.Slice(ConfigurationAt, YopPalette.ConfigurationSize)).PictureOffset;
    this._hasSound = _U16(header, SoundUsedAt) switch {
      SoundBytes => true,
      0 => false,
      var other => throw new InvalidDataException($"YOP states {other} bytes of sound for each picture instead of {SoundBytes}."),
    };
  }

  public static string PrimaryExtension => ".yop";
  public static string[] FileExtensions => [".yop"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= SoundUsedAt && header[..2].SequenceEqual("YO"u8) && header[2] < 10 && header[3] < 10
      && header[RateAt] != 0 && ((header[WidthAt] | header[HeightAt]) & 1) == 0
      && _U16(header, WidthAt) != 0 && _U16(header, HeightAt) != 0
      && _U16(header, SoundBlockAt) >= SoundBytes
      && _U16(header, SoundBlockAt) + YopPalette.PacketHeaderSize + 3 * header[ConfigurationAt] < header[SectorsAt] * SectorSize;

  public static YopContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static YopContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static YopContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(YopContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var header = container._data[..SectorSize];
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = YopVideoDecoder.Tag, CodecId = YopVideoDecoder.CodecId,
      Width = _U16(header.Span, WidthAt), Height = _U16(header.Span, HeightAt), BitsPerPixel = 8,
      TimeBase = new(1, container._rate), FrameRate = new(container._rate, 1), DeclaredFrameCount = container._count,
      CodecPrivateData = header.Slice(ConfigurationAt, YopPalette.ConfigurationSize),
      ContainerPrivateData = header,
    };
    return !container._hasSound ? [video] : [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = YopAdpcmCodec.Tag, CodecId = YopAdpcmCodec.CodecId,
      SampleRate = SampleRate, Channels = 1, BitsPerSample = 4, TimeBase = new(1, SampleRate),
    }];
  }

  public static VideoMetadata Metadata(YopContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() {
      Duration = TimeSpan.FromTicks(container._count * TimeSpan.TicksPerSecond / container._rate),
      Streams = !container._hasSound
        ? [new(0, MediaStreamKind.Video, YopVideoDecoder.Tag)]
        : [new(0, MediaStreamKind.Video, YopVideoDecoder.Tag), new(1, MediaStreamKind.Audio, YopAdpcmCodec.Tag)],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(YopContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return _Walk(container, null);
  }

  public static IEnumerable<CodedPacket> ReadPackets(YopContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return streamIndex is 0 or 1 ? _Walk(container, streamIndex) : [];
  }

  /// <summary>Reads one picture without reading those before it.</summary>
  public static CodedPacket ReadVideoFrame(YopContainer container, int frameIndex) {
    ArgumentNullException.ThrowIfNull(container);
    if ((uint)frameIndex >= (uint)container._count)
      throw new ArgumentOutOfRangeException(nameof(frameIndex));

    // The film stores palette, sound, picture; the first field is the length of the picture. A packet leaves the sound
    // out and has, as FFmpeg's do, the picture's parity in place of the length.
    var frame = container._Frame(frameIndex);
    var room = frame[(container._paletteEnd + container._soundBlock)..];
    var stated = BinaryPrimitives.ReadUInt32LittleEndian(frame.Span);
    var picture = room.Span[..(stated == 0 ? room.Length : (int)Math.Min(stated, (uint)room.Length))];
    var data = new byte[container._paletteEnd + picture.Length];
    frame.Span[..container._paletteEnd].CopyTo(data);
    data.AsSpan(0, YopPalette.PacketHeaderSize).Clear();
    data[0] = (byte)(frameIndex & 1);
    picture.CopyTo(data.AsSpan(container._paletteEnd));
    return new(0, data, frameIndex, frameIndex, 1, true);
  }

  private static IEnumerable<CodedPacket> _Walk(YopContainer container, int? streamIndex) {
    for (var i = 0; i < container._count; ++i) {
      if (container._hasSound && streamIndex is null or 1) {
        var sound = container._Frame(i).Slice(container._paletteEnd, container._soundBlock);
        var timestamp = (long)i * SamplesPerBlock;
        yield return new(1, sound[..SoundBytes], timestamp, timestamp, SamplesPerBlock, true, ContainerPrivateData: sound[SoundBytes..]);
      }

      if (streamIndex is null or 0)
        yield return ReadVideoFrame(container, i);
    }
  }

  private ReadOnlyMemory<byte> _Frame(int index) {
    var at = SectorSize + (long)index * this._frameSize;
    return at + this._frameSize <= this._data.Length
      ? this._data.Slice((int)at, this._frameSize)
      : throw new InvalidDataException($"YOP states {this._count} pictures; picture {index + 1} is cut off.");
  }

  private static ushort _U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
}
