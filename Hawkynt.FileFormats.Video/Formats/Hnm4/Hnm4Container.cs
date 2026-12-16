using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;

namespace FileFormat.Hnm4;

/// <summary>Cryo HNM4 and HNM4A superchunk demultiplexer.</summary>
public sealed class Hnm4Container : IVideoContainerReader<Hnm4Container> {

  internal const int HeaderSize = 64;
  internal const int ChunkHeaderSize = 8;
  internal const int MaximumChunkSize = 0xffffff;
  internal const int IndexDigestSize = 32;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("HNM4");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("HNMS");

  public required ReadOnlyMemory<byte> Data { get; init; }
  public required int Width { get; init; }
  public required int Height { get; init; }
  public required uint DeclaredFileSize { get; init; }
  public required uint DeclaredFrameCount { get; init; }
  public required uint TableOffset { get; init; }
  public required int AudioBits { get; init; }
  public required int SoundFormat { get; init; }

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
      CodecId = "hnm4video",
      Width = container.Width,
      Height = container.Height,
      BitsPerPixel = 8,
      TimeBase = new Rational(1, 24),
      FrameRate = new Rational(24, 1),
      DeclaredFrameCount = container.DeclaredFrameCount,
      CodecPrivateData = new byte[] { container.Width == 640 ? (byte)0x4a : (byte)0x40 },
      ContainerPrivateData = _StreamPrivateData(container),
    };
    return !_ContainsSound(container) ? [video] : [video, new() {
      Index = 1,
      Kind = MediaStreamKind.Audio,
      Codec = AudioCodec,
      SampleRate = container.SoundFormat == 2 && container.AudioBits == 16 ? 22050 : 0,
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
    var limit = _PacketLimit(container);
    var at = HeaderSize;
    long frame = 0;
    var hasPalette = false;
    while (at < limit) {
      if (limit - at < 4)
        throw new InvalidDataException("Truncated HNM4 superchunk header.");
      var size = Length(data.Span[at..]);
      if (size < 12)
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
        if (isFrame && hasFrame)
          throw new InvalidDataException("Multiple pictures in an HNM4 superchunk.");
        hasFrame |= isFrame;
        hasPalette |= type == 0x4c50;
        at += length;
        yield return new(audio ? 1 : 0, packet, frame, frame,
          Duration: isFrame ? 1 : null, IsKeyFrame: type == 0x5a49 && !hasPalette,
          ContainerPrivateData: new byte[] { flags, at == end ? (byte)1 : (byte)0 });
      }

      if (end > limit)
        throw new InvalidDataException("Truncated HNM4 superchunk.");
      if (hasFrame)
        ++frame;
    }

    if ((container.TableOffset != 0 && container.TableOffset >= data.Length) || frame != container.DeclaredFrameCount ||
        (container.DeclaredFileSize != 0 && container.DeclaredFileSize != data.Length))
      throw new InvalidDataException("HNM4 header size or frame count does not match the file.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(Hnm4Container container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  // TAB's internal layout is not documented. Keep its exact bytes and a digest of
  // the preceding file so the writer can prove that reusing it is safe.
  private static ReadOnlyMemory<byte> _StreamPrivateData(Hnm4Container container) {
    var data = container.Data;
    if (container.TableOffset == 0 || container.TableOffset >= data.Length)
      return data[..HeaderSize];

    var table = (int)container.TableOffset;
    var result = new byte[checked(data.Length - table + HeaderSize + IndexDigestSize)];
    data.Span[..HeaderSize].CopyTo(result);
    SHA256.HashData(data.Span[..table]).CopyTo(result, HeaderSize);
    data.Span[table..].CopyTo(result.AsSpan(HeaderSize + IndexDigestSize));
    return result;
  }

  private static int _PacketLimit(Hnm4Container container)
    => container.TableOffset == 0 ? container.Data.Length : (int)Math.Min(container.TableOffset, (uint)container.Data.Length);

  // The header's sound-format field is not a reliable channel count or presence flag.
  // Inspect only framing, stopping as soon as the first complete SD is found.
  private static bool _ContainsSound(Hnm4Container container) {
    var data = container.Data.Span;
    var limit = _PacketLimit(container);
    var at = HeaderSize;
    while (limit - at >= 4) {
      var size = Length(data[at..]);
      if (size < 12)
        return false;
      var end = Math.Min((long)at + size, limit);
      at += 4;
      while (end - at >= ChunkHeaderSize) {
        var length = Length(data[at..]);
        if (length < ChunkHeaderSize || length > end - at)
          return false;
        if (Type(data[at..]) == 0x4453)
          return true;
        at += length;
      }
      if (at != end)
        return false;
    }
    return false;
  }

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
    var declaredSize = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
    if (table != 0 && (table < HeaderSize || (table > data.Length && table > declaredSize)))
      throw new InvalidDataException("HNM4 TAB offset is outside the file.");
    return new() {
      Data = data,
      Width = width,
      Height = height,
      DeclaredFileSize = declaredSize,
      DeclaredFrameCount = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]),
      TableOffset = table,
      AudioBits = BinaryPrimitives.ReadUInt16LittleEndian(header[24..]),
      SoundFormat = BinaryPrimitives.ReadUInt16LittleEndian(header[26..]),
    };
  }
}
