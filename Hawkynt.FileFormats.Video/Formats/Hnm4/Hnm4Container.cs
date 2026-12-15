using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Hnm4;

/// <summary>Cryo HNM4 and HNM4A superchunk demultiplexer.</summary>
public sealed class Hnm4Container : IVideoContainerReader<Hnm4Container> {

  internal const int HeaderSize = 64;
  internal const int ChunkHeaderSize = 8;
  internal const int MaximumChunkSize = 0xffffff;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("HNM4");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("HNMS");

  public required ReadOnlyMemory<byte> Data { get; init; }
  public required int Width { get; init; }
  public required int Height { get; init; }
  public required uint DeclaredFileSize { get; init; }
  public required uint DeclaredFrameCount { get; init; }
  public required uint TableOffset { get; init; }
  public required int AudioBits { get; init; }
  public required int AudioChannels { get; init; }

  public static string PrimaryExtension => ".hnm";
  public static string[] FileExtensions => [".hnm"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..4].SequenceEqual("HNM4"u8) ? true : null;

  public static Hnm4Container FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static Hnm4Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static Hnm4Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Hnm4Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = VideoCodec,
      Width = container.Width,
      Height = container.Height,
      BitsPerPixel = 8,
      TimeBase = new Rational(1, 24),
      FrameRate = new Rational(24, 1),
      DeclaredFrameCount = container.DeclaredFrameCount,
      CodecPrivateData = new byte[] { container.Width == 640 ? (byte)0x4a : (byte)0x40 },
      ContainerPrivateData = container.Data[..HeaderSize],
    };
    return container.AudioChannels == 0 ? [video] : [video, new() {
      Index = 1,
      Kind = MediaStreamKind.Audio,
      Codec = AudioCodec,
      Channels = container.AudioChannels,
      BitsPerSample = container.AudioBits,
      TimeBase = new Rational(1, 24),
    }];
  }

  public static VideoMetadata Metadata(Hnm4Container container) => new() {
    Duration = TimeSpan.FromSeconds(container.DeclaredFrameCount / 24.0),
    Streams = Streams(container).Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
  };

  public static IEnumerable<CodedPacket> ReadPackets(Hnm4Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container.Data;
    var limit = container.TableOffset == 0 ? data.Length : (int)container.TableOffset;
    var at = HeaderSize;
    long frame = 0;
    while (at < limit) {
      if (limit - at < 4)
        throw new InvalidDataException("Truncated HNM4 superchunk header.");
      var size = Length(data.Span[at..]);
      if (size < 4)
        throw new InvalidDataException("Invalid HNM4 superchunk length.");
      var end = (long)at + size;
      var flags = data.Span[at + 3];
      at += 4;
      var hasFrame = false;
      while (at < end) {
        if (end - at < ChunkHeaderSize || limit - at < ChunkHeaderSize)
          throw new InvalidDataException("Truncated HNM4 chunk header.");
        var length = Length(data.Span[at..]);
        if (length < ChunkHeaderSize || length > end - at || length > limit - at)
          throw new InvalidDataException("Invalid or truncated HNM4 nested chunk.");
        var packet = data.Slice(at, length);
        var type = Type(packet.Span);
        var isFrame = type is 0x5a49 or 0x5549 or 0x5649; // IZ, IU, IV
        if (type is not (0x4c50 or 0x5a49 or 0x5549 or 0x5649 or 0x4453))
          throw new NotSupportedException($"Unsupported HNM4 chunk 0x{type:X4}.");
        var audio = type == 0x4453;
        if (audio && container.AudioChannels == 0)
          throw new InvalidDataException("HNM4 SD chunk has no declared audio stream.");
        if (isFrame && hasFrame)
          throw new InvalidDataException("Multiple pictures in an HNM4 superchunk.");
        hasFrame |= isFrame;
        at += length;
        yield return new(audio ? 1 : 0, packet, frame, frame,
          Duration: isFrame ? 1 : null, IsKeyFrame: type == 0x5a49,
          ContainerPrivateData: new byte[] { flags, at == end ? (byte)1 : (byte)0 });
      }

      if (end > limit)
        throw new InvalidDataException("Truncated HNM4 superchunk.");
      if (hasFrame)
        ++frame;
    }

    if (frame != container.DeclaredFrameCount ||
        (container.DeclaredFileSize != 0 && container.DeclaredFileSize != data.Length))
      throw new InvalidDataException("HNM4 header size or frame count does not match the file.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(Hnm4Container container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  internal static int Length(ReadOnlySpan<byte> bytes)
    => bytes[0] | (bytes[1] << 8) | (bytes[2] << 16);

  internal static ushort Type(ReadOnlySpan<byte> bytes)
    => BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]);

  private static Hnm4Container _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException("Truncated HNM4 file header.");
    var header = data.Span[..HeaderSize];
    if (MatchesSignature(header) != true)
      throw new NotSupportedException("Expected HNM4 signature.");
    var width = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
    if (width is < 256 or > 640 || height is < 150 or > 480)
      throw new InvalidDataException($"Unsupported HNM4 dimensions {width}x{height}.");
    var table = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
    if (table != 0 && (table < HeaderSize || table > data.Length))
      throw new InvalidDataException("HNM4 TAB offset is outside the file.");
    return new() {
      Data = data,
      Width = width,
      Height = height,
      DeclaredFileSize = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]),
      DeclaredFrameCount = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]),
      TableOffset = table,
      AudioBits = BinaryPrimitives.ReadUInt16LittleEndian(header[24..]),
      AudioChannels = BinaryPrimitives.ReadUInt16LittleEndian(header[26..]),
    };
  }
}
