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
    // Only the compressed pieces are gathered up front; inflation and frame walking are lazy.
    using var first = new MemoryStream();
    using var second = new MemoryStream();
    using var third = new MemoryStream();
    using var fourth = new MemoryStream();
    MemoryStream[] compressed = [first, second, third, fourth];
    var complete = _Gather(container.Data, compressed);
    foreach (var stream in compressed)
      stream.Position = 0;
    using var a = new ZLibStream(first, CompressionMode.Decompress);
    using var b = new ZLibStream(second, CompressionMode.Decompress);
    using var c = new ZLibStream(third, CompressionMode.Decompress);
    using var d = new ZLibStream(fourth, CompressionMode.Decompress);
    Stream[] streams = [a, b, c, d];
    for (long frame = 0; frame < container.FrameCount; ++frame)
      yield return J2vFrame.Read(streams, container.Width, container.Height).Packet(frame);
    if (!complete)
      throw new InvalidDataException("J2V physical chunk is truncated.");
    foreach (var stream in streams)
      if (stream.ReadByte() != -1)
        throw new InvalidDataException("J2V logical stream contains data after the declared frame count.");
  }

  private static bool _Gather(ReadOnlyMemory<byte> data, MemoryStream[] streams) {
    var at = HeaderSize;
    var part = 0;
    while (at < data.Length) {
      if (data.Length - at < 4)
        return false;
      var count = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[at..]);
      at += 4;
      var available = (int)Math.Min(count, (uint)(data.Length - at));
      streams[part].Write(data.Span.Slice(at, available));
      if (count != available)
        return false;
      at += available;
      part = (part + 1) & 3;
    }
    return part == 0;
  }
}
