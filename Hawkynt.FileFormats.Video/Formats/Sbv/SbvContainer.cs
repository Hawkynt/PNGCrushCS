using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Sbv;

/// <summary>Gunmetal SBV0 animation: a millisecond index into independent wavelet pictures.</summary>
/// <remarks>Compressed pictures are exposed unchanged; this reader does not decode wavelets.</remarks>
[FormatMimeType("video/x-gunmetal-sbv")]
public sealed class SbvContainer : IVideoContainerReader<SbvContainer> {

  internal const int HeaderSize = 16;
  internal const int IndexEntrySize = 8;
  internal static readonly CodecTag Codec = CodecTag.FromCharacters("SBV0");
  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _width;
  private readonly int _height;
  private readonly int _frameCount;

  private SbvContainer(ReadOnlyMemory<byte> data, int width, int height, int frameCount) {
    this._data = data;
    this._width = width;
    this._height = height;
    this._frameCount = frameCount;
  }

  public static string PrimaryExtension => ".sbv";
  public static string[] FileExtensions => [".sbv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..4].SequenceEqual("SBV0"u8) ? true : null;

  public static SbvContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static SbvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(SbvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = "sbv",
      Width = container._width, Height = container._height,
      TimeBase = new Rational(1, 1000), DeclaredFrameCount = container._frameCount,
    }];
  }

  public static VideoMetadata Metadata(SbvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, Codec)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(SbvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var tableEnd = HeaderSize + IndexEntrySize * container._frameCount;
    uint previousTime = 0;
    for (var i = 0; i < container._frameCount; ++i) {
      var indexAt = HeaderSize + IndexEntrySize * i;
      var timestamp = _ReadWord(data, indexAt);
      var start = _ReadWord(data, indexAt + 4);
      var end = i + 1 == container._frameCount
        ? (uint)data.Length
        : _ReadWord(data, indexAt + IndexEntrySize + 4);

      if (timestamp < previousTime)
        throw new InvalidDataException($"SBV frame {i} has a decreasing display timestamp.");
      if (start < tableEnd || end <= start || end > data.Length)
        throw new InvalidDataException($"SBV frame {i} has invalid or truncated payload bounds {start}..{end}.");

      yield return new(0, data.Slice((int)start, (int)(end - start)), timestamp, timestamp, IsKeyFrame: true);
      previousTime = timestamp;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(SbvContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  private static uint _ReadWord(ReadOnlyMemory<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(data.Span.Slice(offset, 4));

  private static SbvContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException("SBV file header is truncated.");
    if (MatchesSignature(data.Span) != true)
      throw new NotSupportedException("The file does not begin with the Gunmetal SBV0 signature.");

    var width = _ReadWord(data, 4);
    var height = _ReadWord(data, 8);
    var count = _ReadWord(data, 12);
    if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue)
      throw new InvalidDataException($"Invalid SBV dimensions {width}x{height}.");
    if (count == 0 || count > (data.Length - HeaderSize) / IndexEntrySize)
      throw new InvalidDataException("SBV frame index is empty or truncated.");

    return new(data, (int)width, (int)height, (int)count);
  }
}
