using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.H264Video;

namespace FileFormat.Mvr;

/// <summary>Read-only MVR CCTV recordings containing indexed H.264 Annex B groups of pictures.</summary>
/// <remarks>
/// Based on FFmpeg libavformat/mvrdec.c, copyright (c) 2026 Zhao Zhili, LGPL-2.1-or-later.
/// The index is retained in the original file buffer; only access-unit boundaries are parsed lazily.
/// </remarks>
[FormatMimeType("video/x-mvr")]
[FormatDetectionPriority(90)]
public sealed class MvrContainer : IVideoContainerReader<MvrContainer> {

  private const int _HEADER_SIZE = 512;
  private const int _ENTRY_SIZE = 8;
  private const int _CHUNK_HEADER_SIZE = 16;
  private static readonly CodecTag _codec = CodecTag.FromCharacters("avc1");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _count;
  private readonly int _width;
  private readonly int _height;
  private readonly uint _duration;
  private readonly ulong _creationTime;

  private MvrContainer(ReadOnlyMemory<byte> data, int count) {
    this._data = data;
    this._count = count;
    this._width = (int)_Read(data.Span, 4);
    this._height = (int)_Read(data.Span, 8);
    this._duration = _Read(data.Span, 0x30);
    this._creationTime = BinaryPrimitives.ReadUInt64LittleEndian(data.Span[0x28..]);
  }

  public static string PrimaryExtension => ".mvr";
  public static string[] FileExtensions => [".mvr"];

  /// <summary>Check the version, dimensions and consistent index geometry, not merely the extension.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 64 || _Read(header, 0) != 4
        || _Read(header, 4) is 0 or > 8192 || _Read(header, 8) is 0 or > 8192)
      return false;

    var capacity = _Read(header, 0x38);
    return capacity != 0 && _Read(header, 0x34) == (ulong)capacity * _ENTRY_SIZE
      && _Read(header, 0x3c) <= capacity;
  }

  public static MvrContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static MvrContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < _HEADER_SIZE || MatchesSignature(data) != true)
      throw new InvalidDataException("Invalid MVR header or index geometry.");

    var dataStart = _HEADER_SIZE + (long)_Read(data, 0x34);
    if (dataStart > data.Length)
      throw new InvalidDataException("The reserved MVR index extends beyond the file.");

    var count = (int)_Read(data, 0x3c);
    var container = new MvrContainer(data, count);
    uint previousTime = 0;
    for (var i = 0; i < count; ++i) {
      var (timestamp, offset) = container._Entry(i);
      var end = container._End(i);
      if (offset < dataStart || end > data.Length || end - (long)offset <= _CHUNK_HEADER_SIZE
          || timestamp < previousTime)
        throw new InvalidDataException($"Invalid MVR index entry {i}.");

      previousTime = timestamp;
    }

    return container;
  }

  public static MvrContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MvrContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _codec,
      Width = container._width,
      Height = container._height,
      TimeBase = new Rational(1, 1000),
    }];
  }

  public static VideoMetadata Metadata(MvrContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() {
      CreationTime = container._creationTime <= 253402300799999UL
        ? DateTimeOffset.FromUnixTimeMilliseconds((long)container._creationTime)
        : null,
      Duration = TimeSpan.FromMilliseconds(container._duration),
      Streams = [new(0, MediaStreamKind.Video, _codec)],
    };
  }

  /// <summary>Walk the raw indexed GOP payloads without splitting or interpreting H.264.</summary>
  public static IEnumerable<CodedPacket> ReadChunks(MvrContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Chunks(0);
  }

  public static IEnumerable<CodedPacket> ReadPackets(MvrContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Packets(0);
  }

  public static IEnumerable<CodedPacket> ReadPackets(MvrContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>Start reading at the indexed GOP at or before the requested millisecond timestamp.</summary>
  public static IEnumerable<CodedPacket> ReadPacketsFrom(MvrContainer container, long timestamp) {
    ArgumentNullException.ThrowIfNull(container);
    var lo = 0;
    var hi = container._count;
    while (lo < hi) {
      var mid = lo + (hi - lo) / 2;
      if (container._Entry(mid).Timestamp <= timestamp)
        lo = mid + 1;
      else
        hi = mid;
    }

    return container._Packets(Math.Max(0, lo - 1));
  }

  private IEnumerable<CodedPacket> _Chunks(int first) {
    for (var i = first; i < this._count; ++i) {
      var (timestamp, offset) = this._Entry(i);
      var start = (int)offset + _CHUNK_HEADER_SIZE;
      yield return new(0, this._data.Slice(start, (int)this._End(i) - start),
        PresentationTimestamp: timestamp, IsKeyFrame: true);
    }
  }

  private IEnumerable<CodedPacket> _Packets(int first) {
    foreach (var chunk in this._Chunks(first)) {
      var timestamp = chunk.PresentationTimestamp;
      foreach (var packet in H264VideoReader.Split(chunk.Data)) {
        yield return packet with { PresentationTimestamp = timestamp, DecodeTimestamp = null };
        timestamp = null;
      }
    }
  }

  private (uint Timestamp, uint Offset) _Entry(int index) {
    var at = _HEADER_SIZE + index * _ENTRY_SIZE;
    return (_Read(this._data.Span, at), _Read(this._data.Span, at + 4));
  }

  private long _End(int index)
    => index + 1 < this._count ? this._Entry(index + 1).Offset : this._data.Length;

  private static uint _Read(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
