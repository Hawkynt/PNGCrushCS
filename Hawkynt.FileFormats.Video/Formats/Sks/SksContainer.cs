using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Sks;

/// <summary>Ascon SK10: an indexed sequence of independently coded JPEG pictures.</summary>
/// <remarks>
/// The public layout is described in ascon-sks-format.md. The little-endian interpretation and
/// absolute offsets still need confirmation against original files. Chroma ordering differs from
/// ordinary Motion JPEG, so this container exposes the native codec rather than relabelling it.
/// </remarks>
[FormatMimeType("video/x-sks")]
public sealed class SksContainer : IVideoContainerReader<SksContainer> {

  private const int _INDEX_START = 32;
  private const int _INDEX_ENTRY_SIZE = 8;
  private const int _INDEX_TRAILER_SIZE = 8;
  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("sks ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _payloadStart;
  private readonly int _width;
  private readonly int _height;
  private readonly uint _rate;
  private readonly int _frameCount;

  private SksContainer(ReadOnlyMemory<byte> data, int width, int height, uint rate, int frameCount, int payloadStart) {
    this._data = data;
    this._width = width;
    this._height = height;
    this._rate = rate;
    this._frameCount = frameCount;
    this._payloadStart = payloadStart;
  }

  public static string PrimaryExtension => ".sks";
  public static string[] FileExtensions => [".sks"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..4].SequenceEqual("SK10"u8) ? true : null;

  public static SksContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static SksContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static SksContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(SksContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecId = "sks",
      Width = container._width,
      Height = container._height,
      FrameRate = new(container._rate, 1),
      TimeBase = new(1, container._rate),
      DeclaredFrameCount = container._frameCount,
      ContainerPrivateData = container._PrivateData(),
    }];
  }

  public static VideoMetadata Metadata(SksContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() {
      Duration = new Rational(1, container._rate).Scale(container._frameCount),
      Streams = [new(0, MediaStreamKind.Video, _CODEC)],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(SksContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    for (var i = 0; i < container._frameCount; ++i)
      yield return ReadFrame(container, i);
  }

  public static IEnumerable<CodedPacket> ReadPackets(SksContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>Retrieves one independent frame directly from the on-disk index.</summary>
  public static CodedPacket ReadFrame(SksContainer container, int frameIndex) {
    ArgumentNullException.ThrowIfNull(container);
    if ((uint)frameIndex >= (uint)container._frameCount)
      throw new ArgumentOutOfRangeException(nameof(frameIndex));

    var entry = container._data.Span.Slice(_INDEX_START + frameIndex * _INDEX_ENTRY_SIZE, _INDEX_ENTRY_SIZE);
    var offset = BinaryPrimitives.ReadUInt32LittleEndian(entry);
    var length = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
    if (offset < container._payloadStart || length == 0 || (ulong)offset + length > (ulong)container._data.Length)
      throw new InvalidDataException($"SKS frame {frameIndex} points outside the picture data (offset {offset}, size {length}).");

    return new(0, container._data.Slice((int)offset, (int)length),
      PresentationTimestamp: frameIndex, DecodeTimestamp: frameIndex, Duration: 1, IsKeyFrame: true);
  }

  // Reserved header bytes, original total-size field and index padding, in that order.
  private byte[] _PrivateData() {
    var bytes = new byte[20];
    this._data.Span.Slice(20, 12).CopyTo(bytes);
    this._data.Span.Slice(this._payloadStart - 8, 8).CopyTo(bytes.AsSpan(12));
    return bytes;
  }

  private static SksContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < _INDEX_START + _INDEX_TRAILER_SIZE)
      throw new InvalidDataException("The SKS header or index trailer is truncated.");
    var header = data.Span;
    if (MatchesSignature(header) != true)
      throw new NotSupportedException("The file does not begin with the SKS SK10 signature.");

    var width = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
    var height = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
    var rate = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
    var count = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
    if (width is 0 or > ushort.MaxValue || height is 0 or > ushort.MaxValue || rate == 0)
      throw new InvalidDataException("SKS has invalid JPEG geometry or frame rate.");

    var payloadStart = _INDEX_START + (long)count * _INDEX_ENTRY_SIZE + _INDEX_TRAILER_SIZE;
    if (payloadStart > data.Length)
      throw new InvalidDataException("The SKS frame index or its trailer is truncated.");

    return new(data, (int)width, (int)height, rate, (int)count, (int)payloadStart);
  }
}
