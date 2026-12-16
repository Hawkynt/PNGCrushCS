using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Jam;

/// <summary>JAM video chunk container.</summary>
[FormatMimeType("video/x-jam")]
public sealed class JamContainer : IVideoContainerReader<JamContainer> {
  internal const int HeaderSize = 16;
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("JAM ");
  public required ReadOnlyMemory<byte> Data { get; init; }
  public required int Width { get; init; }
  public required int Height { get; init; }
  public required uint DeclaredFrameCount { get; init; }

  public static string PrimaryExtension => ".jam";
  public static string[] FileExtensions => [".jam"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => header.Length >= 4 && header[..4].SequenceEqual("JAM\0"u8);
  public static JamContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());
  public static JamContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }
  public static JamContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return _Open(File.ReadAllBytes(file.FullName));
  }

  private static JamContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Invalid JAM file header.");
    var width = Word(data.Span, 4);
    var height = Word(data.Span, 8);
    if (width == 0 || height == 0 || (ulong)width * height > int.MaxValue / 3)
      throw new InvalidDataException("Invalid JAM picture dimensions.");
    return new() { Data = data, Width = (int)width, Height = (int)height, DeclaredFrameCount = Word(data.Span, 12) };
  }

  internal static uint Word(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

  internal static int ChunkLength(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException("Truncated JAM chunk header.");
    var length = Word(data, 8);
    if (length < HeaderSize || length > data.Length)
      throw new InvalidDataException("Invalid or truncated JAM chunk length.");
    var type = Word(data, 0);
    if (type is not (0 or 2 or 3))
      throw new NotSupportedException($"Unknown JAM chunk type {type}.");
    if (type == 0 && Word(data, 4) > 2)
      throw new NotSupportedException($"Unknown JAM picture compression {Word(data, 4)}.");
    return (int)length;
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(JamContainer container) => [new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = Tag, CodecId = "jam",
    Width = container.Width, Height = container.Height, BitsPerPixel = 8,
    DeclaredFrameCount = container.DeclaredFrameCount, TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1),
  }];

  public static IEnumerable<CodedPacket> ReadPackets(JamContainer container) {
    long ordinal = 0;
    for (var at = HeaderSize; at < container.Data.Length;) {
      var tail = container.Data[at..];
      var length = ChunkLength(tail.Span);
      var picture = Word(tail.Span, 0) == 0;
      long? timestamp = picture ? ordinal++ : null;
      // Even intra pictures require the current palette; do not promise independent seeking.
      yield return new(0, tail[..length], timestamp, timestamp, picture ? 1 : null);
      at += length;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(JamContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(JamContainer container)
    => new() { Streams = [new(0, MediaStreamKind.Video, Tag)] };
}
