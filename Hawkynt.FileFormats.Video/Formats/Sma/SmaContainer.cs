using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Sma;

/// <summary>Makh-Shevet version-one paletted animation, retaining opaque coded frames.</summary>
[FormatMimeType("video/x-makh-shevet-sma")]
[FormatDetectionPriority(500)]
public sealed class SmaContainer : IVideoContainerReader<SmaContainer> {

  private const int _HEADER_SIZE = 12;
  private const int _RECORD_SIZE = 8;
  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("SMA ");

  private SmaContainer(ReadOnlyMemory<byte> data, int width, int height, int count) {
    this.Data = data;
    this.Width = width;
    this.Height = height;
    this.FrameCount = count;
  }

  /// <summary>The original file buffer, including header, frame table and coded payloads.</summary>
  public ReadOnlyMemory<byte> Data { get; }
  /// <summary>Width declared by the animation header, in pixels.</summary>
  public int Width { get; }
  /// <summary>Height declared by the animation header, in pixels.</summary>
  public int Height { get; }
  /// <summary>Number of frame records, validated against the body length.</summary>
  public int FrameCount { get; }

  public static string PrimaryExtension => ".sma";
  public static string[] FileExtensions => [".sma"];

  /// <summary>Checks version, dimensions and the portion of the frame table present in a probe prefix.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < _HEADER_SIZE + _RECORD_SIZE || header[0] != 0x10
        || BinaryPrimitives.ReadUInt16LittleEndian(header[1..]) != 1
        || BinaryPrimitives.ReadUInt16LittleEndian(header[3..]) == 0
        || BinaryPrimitives.ReadUInt16LittleEndian(header[5..]) == 0)
      return false;

    var count = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
    // The registry supplies a prefix, not necessarily the complete table or body.
    if (count == 0 || _HEADER_SIZE + (long)(_RECORD_SIZE + 1) * count > int.MaxValue)
      return false;

    var available = (int)Math.Min(count, (uint)((header.Length - _HEADER_SIZE) / _RECORD_SIZE));
    long total = _HEADER_SIZE + (long)_RECORD_SIZE * count;
    for (var i = 0; i < available; ++i) {
      var size = BinaryPrimitives.ReadUInt32LittleEndian(header[(_HEADER_SIZE + i * _RECORD_SIZE + 4)..]);
      total += size;
      if (size == 0 || total > int.MaxValue)
        return false;
    }

    return available < count || total >= header.Length;
  }

  public static SmaContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  /// <summary>Opens the caller's array without copying it; the caller must not modify the array.</summary>
  public static SmaContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static SmaContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return _Open(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(SmaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecId = "SMA",
      Width = container.Width,
      Height = container.Height,
      DeclaredFrameCount = container.FrameCount,
      ContainerPrivateData = container.Data.Slice(7, 1),
    }];
  }

  /// <summary>Enumerates every indexed payload in storage order, including skip modes, without copying.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(SmaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container.Data;
    var at = _HEADER_SIZE + container.FrameCount * _RECORD_SIZE;
    for (var i = 0; i < container.FrameCount; ++i) {
      var record = _HEADER_SIZE + i * _RECORD_SIZE;
      var size = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(record + 4)..]);
      if (size == 0 || size > data.Length - at)
        throw new InvalidDataException($"SMA frame {i} has an invalid payload size {size}.");

      // Even apparent skip frames occupy a position in the animation. No mode is
      // proven independent of the external palette/background or earlier frames.
      yield return new(0, data.Slice(at, (int)size), ContainerPrivateData: data.Slice(record, 4));
      at += (int)size;
    }

    if (at != data.Length)
      throw new InvalidDataException("SMA frame sizes do not account for the entire body.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(SmaContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(SmaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _CODEC)] };
  }

  private static SmaContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException("SMA header is truncated.");

    var span = data.Span;
    if (span[0] != 0x10)
      throw new InvalidDataException("SMA signature is missing.");
    var version = BinaryPrimitives.ReadUInt16LittleEndian(span[1..]);
    if (version != 1)
      throw new NotSupportedException($"SMA version {version} is not supported.");

    var width = BinaryPrimitives.ReadUInt16LittleEndian(span[3..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(span[5..]);
    var count = BinaryPrimitives.ReadUInt32LittleEndian(span[8..]);
    if (width == 0 || height == 0 || count == 0)
      throw new InvalidDataException("SMA requires positive dimensions and frame count.");
    if (count > (data.Length - _HEADER_SIZE) / (_RECORD_SIZE + 1))
      throw new InvalidDataException("SMA frame table or payload is truncated.");

    var at = _HEADER_SIZE + (int)count * _RECORD_SIZE;
    for (var i = 0; i < (int)count; ++i) {
      var size = BinaryPrimitives.ReadUInt32LittleEndian(span[(_HEADER_SIZE + i * _RECORD_SIZE + 4)..]);
      if (size == 0 || size > data.Length - at)
        throw new InvalidDataException($"SMA frame {i} has an invalid payload size {size}.");
      at += (int)size;
    }

    if (at != data.Length)
      throw new InvalidDataException("SMA frame sizes do not account for the entire body.");

    return new(data, width, height, (int)count);
  }
}
