using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Sdr2;

/// <summary>Demultiplexes SDR2 surveillance recordings into H.264 video and signed 16-bit PCM audio.</summary>
/// <remarks>
/// Based on FFmpeg libavformat/sdr2.c, copyright (c) 2014 Paul B Mahol, LGPL-2.1-or-later.
/// Only the documented record layout is supported: no stored timestamps, on-disk index or
/// reliable resynchronization marker is known. A record size no larger than the record header ends the
/// packet walk, as it ends FFmpeg's; a record running past the end of the file is refused.
/// </remarks>
public sealed class Sdr2Container : IVideoContainerReader<Sdr2Container> {

  private const int _FILE_HEADER_SIZE = 0xA8;
  private const int _RECORD_HEADER_SIZE = 52;
  private const uint _KEY_FRAME_FLAG = 1u << 12;

  // The recorder omits the initial AVC parameter sets. Match the reference demuxer's exact prefix.
  private static ReadOnlySpan<byte> _InitialParameters => [
    0, 0, 0, 1, 0x67, 0x42, 0, 0x1E, 0xA6, 0x80, 0xB0, 0x7E,
    0x40, 0, 0, 0, 1, 0x68, 0xCE, 0x38, 0x80, 0, 0, 0,
  ];

  private readonly MediaStreamInfo[] _streams;

  private Sdr2Container(ReadOnlyMemory<byte> data, uint clock, int width, int height) {
    this.Data = data;
    this._streams = [
      new() {
        Index = 0,
        Kind = MediaStreamKind.Audio,
        Codec = CodecTag.FromCharacters("sowt"),
        SampleRate = 8000,
        Channels = 1,
        BitsPerSample = 16,
        TimeBase = new(1, 8000),
      },
      new() {
        Index = 1,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("avc1"),
        Width = width,
        Height = height,
        TimeBase = clock == 0 ? Rational.Unknown : new Rational(1, clock),
      },
    ];
  }

  /// <summary>The recording, retained as the backing storage for its packets.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".sdr2";

  public static string[] FileExtensions => [".sdr2"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..4].SequenceEqual("SRA\u0001"u8);

  public static Sdr2Container FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  /// <summary>Opens the caller's array without copying it.</summary>
  public static Sdr2Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Sdr2Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  /// <summary>Walks records in file order, leaving unstated timestamps unknown.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(Sdr2Container container) {
    ArgumentNullException.ThrowIfNull(container);

    var data = container.Data;
    var at = _FILE_HEADER_SIZE;
    while (at < data.Length) {
      var remaining = data.Length - at;
      if (remaining < _RECORD_HEADER_SIZE)
        throw new InvalidDataException($"Truncated SDR2 record header at offset {at}.");

      var size = _ReadUInt32(data, at + 8);

      // FFmpeg's demuxer ends the file at a record no larger than its own header. The recording from
      // FFmpeg trac ticket 3099 closes with one such block (size 48, flags FFF8FFF1) after its last
      // record; what it holds is not known, and it is not a packet.
      if (size <= _RECORD_HEADER_SIZE)
        yield break;

      if (size > remaining)
        throw new InvalidDataException($"Invalid SDR2 record size {size} at offset {at} ({remaining} bytes remain).");

      var flags = _ReadUInt32(data, at);
      var streamIndex = _ReadUInt32(data, at + 18) == 0 ? 0 : 1;
      var payload = data.Slice(at + _RECORD_HEADER_SIZE, (int)size - _RECORD_HEADER_SIZE);

      // FFmpeg applies this prefix to the first physical record, irrespective of its stream.
      if (at == _FILE_HEADER_SIZE)
        payload = _PrependParameters(payload);

      yield return new(streamIndex, payload, IsKeyFrame: (flags & _KEY_FRAME_FLAG) != 0);

      at += (int)size;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(Sdr2Container container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(Sdr2Container container) {
    var streams = Streams(container);
    return new() { Streams = [
      new(0, streams[0].Kind, streams[0].Codec),
      new(1, streams[1].Kind, streams[1].Codec),
    ] };
  }

  private static Sdr2Container _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < _FILE_HEADER_SIZE || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("SDR2 requires the SRA version-one signature and a complete 168-byte file header.");

    var clock = _ReadUInt32(data, 20);
    var width = _ReadUInt32(data, 24);
    var height = _ReadUInt32(data, 28);
    if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue)
      throw new InvalidDataException($"Invalid SDR2 video dimensions {width}x{height}.");

    return new(data, clock, (int)width, (int)height);
  }

  private static uint _ReadUInt32(ReadOnlyMemory<byte> data, int at)
    => BinaryPrimitives.ReadUInt32LittleEndian(data.Span[at..]);

  private static ReadOnlyMemory<byte> _PrependParameters(ReadOnlyMemory<byte> payload) {
    var prefix = _InitialParameters;
    if (payload.Length > Array.MaxLength - prefix.Length)
      throw new InvalidDataException("The first SDR2 packet is too large to include its initialization prefix.");

    var result = new byte[prefix.Length + payload.Length];
    prefix.CopyTo(result);
    payload.Span.CopyTo(result.AsSpan(prefix.Length));
    return result;
  }
}
