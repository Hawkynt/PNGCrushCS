using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Lza;

/// <summary>LZANIM v1/v2 animation, retaining complete palette and pixel records.</summary>
[FormatMagicBytes([0x4C, 0x5A, 0x41, 0x4E, 0x49, 0x4D], 0)]
[FormatMimeType("video/x-lzanim")]
public sealed class LzaContainer : IVideoContainerReader<LzaContainer> {

  internal const int HeaderSize = 17;
  internal static readonly CodecTag Codec = CodecTag.FromCharacters("LZA ");
  public required ReadOnlyMemory<byte> Data { get; init; }
  public required byte Version { get; init; }
  public required int Width { get; init; }
  public required int Height { get; init; }
  public required ushort FrameCount { get; init; }
  public required uint Delay { get; init; }

  public static string PrimaryExtension => ".lza";
  public static string[] FileExtensions => [".lza"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 6 && header[..6].SequenceEqual("LZANIM"u8);

  public static LzaContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static LzaContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < HeaderSize || MatchesSignature(data) != true)
      throw new InvalidDataException("Missing or truncated LZANIM header.");

    var version = data[6];
    if (version is not (1 or 2))
      throw new NotSupportedException($"LZANIM version {version} is not supported.");

    var width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(9));
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(11));
    if (width == 0 || height == 0)
      throw new InvalidDataException("LZANIM dimensions must be positive.");

    return new() {
      Data = data,
      Version = version,
      FrameCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(7)),
      Width = width,
      Height = height,
      Delay = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(13)),
    };
  }

  public static LzaContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(LzaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = Codec,
      CodecId = "LZANIM",
      Width = container.Width,
      Height = container.Height,
      BitsPerPixel = 8,
      TimeBase = new Rational(1, 1000),
      FrameRate = container.Delay == 0 ? Rational.Unknown : new Rational(1000, container.Delay),
      DeclaredFrameCount = container.FrameCount,
      CodecPrivateData = new byte[] { container.Version },
    }];
  }

  // The header counts pixel frames: the original CAR01.LZA declares 72 frames and holds 72 pixel
  // records after its palette record. Palette records carry no picture and no time of their own.
  public static IEnumerable<CodedPacket> ReadPackets(LzaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container.Data;
    var at = HeaderSize;
    var frame = 0;
    while (at < data.Length) {
      var size = LzaRecord.Measure(data.Span[at..], container.Version);
      var record = data.Slice(at, size);
      at += size;
      if (record.Span[0] == 2) {
        yield return new(StreamIndex: 0, Data: record);
        continue;
      }

      if (frame == container.FrameCount)
        throw new InvalidDataException("LZANIM contains pixel frames beyond its declared frame count.");
      var timestamp = (long)frame++ * container.Delay;
      yield return new(
        StreamIndex: 0,
        Data: record,
        PresentationTimestamp: timestamp,
        DecodeTimestamp: timestamp,
        Duration: container.Delay,
        IsKeyFrame: false);
    }

    if (frame != container.FrameCount)
      throw new InvalidDataException($"LZANIM declares {container.FrameCount} pixel frames but contains {frame}.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(LzaContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(LzaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, Codec)] };
  }
}

/// <summary>Shared structural description of a palette or pixel record.</summary>
internal static class LzaRecord {

  internal const int PALETTE_SIZE = 768;

  internal static int Measure(ReadOnlySpan<byte> data, byte version) {
    if (data.Length < 3)
      throw new InvalidDataException("Truncated LZANIM frame header.");

    var count = BinaryPrimitives.ReadUInt16LittleEndian(data[1..]);
    if (data[0] == 2) {
      if (count != 1 || data.Length < 3 + PALETTE_SIZE)
        throw new InvalidDataException("LZANIM palette frame requires one complete 768-byte palette.");
      return 3 + PALETTE_SIZE;
    }

    if (data[0] != 1)
      throw new NotSupportedException($"LZANIM frame type {data[0]} is not supported.");

    var at = 3;
    for (var block = 0; block < count; ++block) {
      var descriptor = ReadBlock(data[at..], version);
      at += descriptor.HeaderSize + descriptor.Size;
    }

    return at;
  }

  internal readonly record struct Block(int SkipLines, byte Method, int HeaderSize, int Size);

  internal static Block ReadBlock(ReadOnlySpan<byte> data, byte version) {
    var headerSize = version == 1 ? 6 : 7;
    if (data.Length < headerSize)
      throw new InvalidDataException("Truncated LZANIM pixel block header.");

    var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(headerSize - 4)..]);
    if (size > data.Length - headerSize)
      throw new InvalidDataException("LZANIM pixel block extends beyond available bytes.");

    return new(
      BinaryPrimitives.ReadUInt16LittleEndian(data),
      version == 1 ? (byte)1 : data[2],
      headerSize, (int)size);
  }
}
