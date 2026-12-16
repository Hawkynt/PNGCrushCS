using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DataEastSegaCd;

/// <summary>Fixed-sector Data East / Wolf Team Sega CD movie records.</summary>
[FormatMimeType("video/x-data-east-sega-cd")]
[FormatDetectionPriority(1000)]
public sealed class DataEastSegaCdContainer : IVideoContainerReader<DataEastSegaCdContainer> {

  internal const int MaximumRecordSize = 0x6000;
  internal const int SampleRate = 12572;
  internal const int SectorSize = 0x800;
  internal const int VisualOffset = 0x1000;
  private const int _IMAGE_OFFSET = 0x1040;

  internal readonly record struct Layout(int RecordSize, int Samples, int Width, int Height, string CodecId, bool Compressed);

  private readonly ReadOnlyMemory<byte> _data;
  private readonly Layout _layout;

  private DataEastSegaCdContainer(ReadOnlyMemory<byte> data, Layout layout) {
    this._data = data;
    this._layout = layout;
  }

  public static string PrimaryExtension => ".bin";
  public static string[] FileExtensions => [".bin"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => TryLayout(header, out _);

  /// <summary>Whole-file probe used by the registry's fallback: the unmarked Cobra Command layout is
  /// recognised only by zero padding in fixed places, so it is claimed only when the file is also a
  /// whole number of records; a mostly-blank file of another headerless format is not.</summary>
  internal static bool MatchesFile(ReadOnlySpan<byte> head, long length)
    => TryLayout(head, out var layout) && (layout.CodecId != "ccommand" || length % layout.RecordSize == 0);

  public static DataEastSegaCdContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static DataEastSegaCdContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static DataEastSegaCdContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private static DataEastSegaCdContainer _Open(ReadOnlyMemory<byte> data) {
    if (!TryLayout(data.Span, out var layout))
      throw new InvalidDataException("No supported Data East Sega CD movie record was found.");
    return new(data, layout);
  }

  internal static bool TryLayout(ReadOnlySpan<byte> data, out Layout layout, Layout? expected = null)
    => _TryLayout(data, out layout, expected, allowDimensioned: true)
      // Raw Cobra Command pixels may start with bytes that read as a Ninja dimension header; when that
      // reading does not hold up, the record is still a candidate for the unmarked raw layout.
      || (expected == null && _TryLayout(data, out layout, null, allowDimensioned: false));

  private static bool _TryLayout(ReadOnlySpan<byte> data, out Layout layout, Layout? expected, bool allowDimensioned) {
    layout = default;
    if (data.Length < 0x5000)
      return false;

    var image = data[_IMAGE_OFFSET..];
    var marker = image[..8].SequenceEqual("sarc20\0\b"u8);
    var compressed = expected?.Compressed ?? marker;
    var dimensioned = expected is { } known ? known.CodecId == "ninja-bin"
      : allowDimensioned && image[0] == 1 && image[1] == 1 && _Zero(image.Slice(4, 4));
    if (compressed && !marker)
      return false;
    // Do not reinterpret a damaged explicit compressed header as an unmarked Cobra record.
    if (expected == null && !compressed && (image[..4].SequenceEqual("sarc"u8) || image.Slice(1, 7).SequenceEqual("arc20\0\b"u8)))
      return false;

    var longRecord = expected is { } selected ? selected.RecordSize == MaximumRecordSize
      : compressed ? _Zero(data.Slice(0x1020, 32)) : !dimensioned;
    var recordSize = longRecord ? MaximumRecordSize : 0x5000;
    var samples = longRecord ? 0x7d0 : 0x640;
    if (data.Length < recordSize
        || !_Zero(data.Slice(samples, SectorSize - samples))
        || !_Zero(data.Slice(SectorSize + samples, SectorSize - samples)))
      return false;

    var record = data[..recordSize];
    var width = 192;
    var height = 160;
    var payloadAt = _IMAGE_OFFSET;
    if (compressed || dimensioned) {
      var headerAt = compressed ? _IMAGE_OFFSET + 8 : _IMAGE_OFFSET;
      var header = record.Slice(headerAt, 8);
      if (header[0] != 1 || header[1] != 1 || header[2] == 0 || header[3] == 0 || !_Zero(header[4..]))
        return false;
      width = header[2] * 8;
      height = header[3] * 8;
      payloadAt = headerAt + 8;
    }

    if (compressed) {
      var count = BinaryPrimitives.ReadUInt16BigEndian(record[payloadAt..]);
      var bytes = 2 + 2 * count + 2 * ((count + 15) / 16);
      if (count == 0 || bytes > recordSize - payloadAt)
        return false;
    } else {
      var bytes = width * height / 2;
      if (bytes > recordSize - payloadAt || !_Zero(record[(payloadAt + bytes)..]))
        return false;
      if (!dimensioned && (!_Zero(record.Slice(0x1020, 32)) || (expected == null && _Zero(record[..(payloadAt + bytes)]))))
        return false;
    }

    layout = new(recordSize, samples, width, height,
      compressed ? "avenger" : dimensioned ? "ninja-bin" : "ccommand", compressed);
    return true;
  }

  private static bool _Zero(ReadOnlySpan<byte> data) {
    foreach (var value in data)
      if (value != 0)
        return false;
    return true;
  }

  internal static CodecTag VideoTag(string codecId) => codecId switch {
    "avenger" => CodecTag.FromCharacters("AVNG"),
    "ccommand" => CodecTag.FromCharacters("CCMD"),
    "ninja-bin" => CodecTag.FromCharacters("NJBN"),
    _ => throw new NotSupportedException($"Unsupported Data East Sega CD codec '{codecId}'."),
  };

  internal static CodecTag AudioTag => CodecTag.FromCharacters("SM8 ");

  public static IReadOnlyList<MediaStreamInfo> Streams(DataEastSegaCdContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var layout = container._layout;
    var clock = new Rational(1, SampleRate);
    return [
      new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = VideoTag(layout.CodecId), CodecId = layout.CodecId,
        Width = layout.Width, Height = layout.Height, BitsPerPixel = 4,
        TimeBase = clock, FrameRate = new(SampleRate, layout.Samples),
      },
      new() {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioTag, CodecId = "sega-pcm-sm8",
        Channels = 2, SampleRate = SampleRate, BitsPerSample = 8, TimeBase = clock,
      },
    ];
  }

  public static IEnumerable<CodedPacket> ReadPackets(DataEastSegaCdContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return _Packets(container, null);
  }

  public static IEnumerable<CodedPacket> ReadPackets(DataEastSegaCdContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return streamIndex is 0 or 1 ? _Packets(container, streamIndex) : [];
  }

  private static IEnumerable<CodedPacket> _Packets(DataEastSegaCdContainer container, int? streamIndex) {
    var layout = container._layout;
    var data = container._data;
    long timestamp = 0;
    for (var at = 0; at < data.Length; at += layout.RecordSize, timestamp += layout.Samples) {
      if (data.Length - at < layout.RecordSize)
        throw new InvalidDataException($"Truncated Data East Sega CD movie record at byte {at}.");
      var record = data.Slice(at, layout.RecordSize);
      if (!TryLayout(record.Span, out var current, layout) || current != layout)
        throw new InvalidDataException($"Invalid or changed Data East Sega CD movie layout at byte {at}.");

      if (streamIndex is null or 0)
        yield return new(0, record[VisualOffset..], timestamp, timestamp, layout.Samples, !layout.Compressed);
      if (streamIndex is null or 1)
        yield return new(1, _Interleave(record.Span, layout.Samples), timestamp, timestamp, layout.Samples, true);
    }
  }

  private static byte[] _Interleave(ReadOnlySpan<byte> record, int samples) {
    var stereo = new byte[samples * 2];
    for (var i = 0; i < samples; ++i) {
      stereo[2 * i] = record[i];
      stereo[2 * i + 1] = record[SectorSize + i];
    }
    return stereo;
  }

  public static VideoMetadata Metadata(DataEastSegaCdContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [
      new(0, MediaStreamKind.Video, VideoTag(container._layout.CodecId)),
      new(1, MediaStreamKind.Audio, AudioTag),
    ] };
  }
}
