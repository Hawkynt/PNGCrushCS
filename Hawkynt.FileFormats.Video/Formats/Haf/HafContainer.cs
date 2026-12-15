using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Haf;

/// <summary>Death Rally HAF: independently coded paletted frames, with duration and sound-trigger tables.</summary>
[FormatMimeType("video/x-death-rally-haf")]
public sealed class HafContainer : IVideoContainerReader<HafContainer> {

  internal const int Width = 320;
  internal const int Height = 120;
  internal const int PaletteSize = 768;
  internal static readonly CodecTag Codec = CodecTag.FromCharacters("haf ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _frameCount;

  private HafContainer(ReadOnlyMemory<byte> data, int frameCount) {
    this._data = data;
    this._frameCount = frameCount;
  }

  public static string PrimaryExtension => ".haf";
  public static string[] FileExtensions => [".haf"];

  // A prefix alone is not sufficient to distinguish HAF from arbitrary binary data.
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;

  internal static bool MatchesFile(ReadOnlySpan<byte> data) {
    if (!_TryReadHeader(data, out var count))
      return false;

    var at = 2 + 2 * count;
    for (var i = 0; i < count; ++i) {
      if (!_TryReadBody(data, ref at, out var start, out var length) || !IsFrameBody(data.Slice(start, length)))
        return false;
    }

    return at == data.Length;
  }

  public static HafContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static HafContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static HafContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(HafContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = Codec,
      CodecId = "haf",
      Width = Width,
      Height = Height,
      BitsPerPixel = 8,
      TimeBase = new Rational(1, 70),
      DeclaredFrameCount = container._frameCount,
    }];
  }

  public static VideoMetadata Metadata(HafContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var ticks = 0;
    foreach (var duration in container._data.Span.Slice(2 + container._frameCount, container._frameCount))
      ticks += duration;

    return new() {
      Duration = TimeSpan.FromSeconds(ticks / 70.0),
      Streams = [new(0, MediaStreamKind.Video, Codec)],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(HafContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var count = container._frameCount;
    var at = 2 + 2 * count;
    long timestamp = 0;
    for (var i = 0; i < count; ++i) {
      if (!_TryReadBody(data.Span, ref at, out var start, out var length))
        throw new InvalidDataException($"HAF frame {i} has a missing length or truncated body.");

      var body = data.Slice(start, length);
      if (!IsFrameBody(body.Span))
        throw new InvalidDataException($"HAF frame {i} has invalid palette/LZW block framing.");

      var duration = data.Span[2 + count + i];
      yield return new(0, body, timestamp, timestamp, duration, true,
        ContainerPrivateData: data.Slice(2 + i, 1));
      timestamp += duration;
    }

    if (at != data.Length)
      throw new InvalidDataException("HAF contains bytes after its declared frame count.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(HafContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  internal static bool IsFrameBody(ReadOnlySpan<byte> body) {
    if (body.Length < PaletteSize + 4 || body.Length > ushort.MaxValue
        || body[PaletteSize] is < 2 or > 8 || body[^1] != 0x3B)
      return false;

    var at = PaletteSize + 1;
    var hasData = false;
    while (at < body.Length - 1) {
      var size = body[at++];
      if (size == 0)
        return hasData && at == body.Length - 1;
      if (size > body.Length - 1 - at)
        return false;
      hasData = true;
      at += size;
    }

    return false;
  }

  private static HafContainer _Open(ReadOnlyMemory<byte> data) {
    if (!_TryReadHeader(data.Span, out var count))
      throw new InvalidDataException("HAF has an empty frame count or truncated duration/sound-trigger tables.");

    return new(data, count);
  }

  private static bool _TryReadHeader(ReadOnlySpan<byte> data, out int count) {
    count = data.Length >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(data) : 0;
    return count != 0 && data.Length >= 2 + 2 * count;
  }

  private static bool _TryReadBody(ReadOnlySpan<byte> data, ref int at, out int start, out int length) {
    start = at;
    length = 0;
    if (data.Length - at < 2)
      return false;

    length = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
    start = at + 2;
    if (length > data.Length - start)
      return false;

    at = start + length;
    return true;
  }
}
