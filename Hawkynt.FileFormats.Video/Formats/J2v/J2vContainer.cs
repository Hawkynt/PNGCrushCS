using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.J2v;

/// <summary>Demultiplexes the four persistent zlib streams of a CineFeed cutscene.</summary>
[FormatMimeType("video/x-j2v")]
public sealed class J2vContainer : IVideoContainerReader<J2vContainer> {
  internal const int HeaderSize = 52;
  public required ReadOnlyMemory<byte> Data { get; init; }
  public required int Width { get; init; }
  public required int Height { get; init; }
  public required ushort Delay { get; init; }
  public required uint FrameCount { get; init; }

  public static string PrimaryExtension => ".j2v";
  public static string[] FileExtensions => [".j2v"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && header[..8].SequenceEqual("CineFeed"u8) ? true : null;

  public static J2vContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());
  public static J2vContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }
  public static J2vContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return _Open(File.ReadAllBytes(file.FullName));
  }

  private static J2vContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("J2V requires the 52-byte CineFeed header.");
    var width = BinaryPrimitives.ReadInt32LittleEndian(data.Span[16..]);
    var height = BinaryPrimitives.ReadInt32LittleEndian(data.Span[20..]);
    J2vFrame.ValidateGeometry(width, height);
    if (BinaryPrimitives.ReadUInt16LittleEndian(data.Span[24..]) != 8)
      throw new NotSupportedException("J2V supports only 8-bit palette indices.");
    var delay = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[26..]);
    if (delay == 0)
      throw new InvalidDataException("J2V frame delay must be positive.");
    return new() {
      Data = data, Width = width, Height = height, Delay = delay,
      FrameCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[28..]),
    };
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(J2vContainer container) => [new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = J2vFrame.Tag, CodecId = "jazz2",
    Width = container.Width, Height = container.Height, BitsPerPixel = 8,
    TimeBase = new Rational(container.Delay, 1000), FrameRate = new Rational(1000, container.Delay),
    DeclaredFrameCount = container.FrameCount, ContainerPrivateData = container.Data.Slice(12, 4),
  }];

  public static VideoMetadata Metadata(J2vContainer container)
    => new() { Streams = [new(0, MediaStreamKind.Video, J2vFrame.Tag)] };

  public static IEnumerable<CodedPacket> ReadPackets(J2vContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static IEnumerable<CodedPacket> ReadPackets(J2vContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    // Each inflater sees its own logical stream, walking the original buffer without gathering
    // or copying compressed data belonging to other streams.
    using var a = new ZLibStream(new J2vChunkStream(container.Data, 0), CompressionMode.Decompress);
    using var b = new ZLibStream(new J2vChunkStream(container.Data, 1), CompressionMode.Decompress);
    using var c = new ZLibStream(new J2vChunkStream(container.Data, 2), CompressionMode.Decompress);
    using var d = new ZLibStream(new J2vChunkStream(container.Data, 3), CompressionMode.Decompress);
    Stream[] streams = [a, b, c, d];
    for (long frame = 0; frame < container.FrameCount; ++frame)
      yield return J2vFrame.Read(streams, container.Width, container.Height).Packet(frame);
    if (!J2vChunkStream.IsComplete(container.Data))
      throw new InvalidDataException("J2V physical chunk is truncated.");
    foreach (var stream in streams)
      if (stream.ReadByte() != -1)
        throw new InvalidDataException("J2V logical stream contains data after the declared frame count.");
  }

}
