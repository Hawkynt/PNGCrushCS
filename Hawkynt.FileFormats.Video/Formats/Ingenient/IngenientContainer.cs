using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Ingenient;

/// <summary>Reads Ingenient camera recordings: a 48-byte MJPG header before every JPEG.</summary>
/// <remarks>
/// Framing follows FFmpeg's LGPL-2.1-or-later ingenientdec.c (Copyright 2005 Alex Beregszaszi)
/// and https://multimedia.cx/ingenient.txt. The camera header is kept separately from the JPEG;
/// its wall-clock text has neither a zone nor subsecond precision. Playback uses the FFmpeg
/// raw-video convention of 25 frames per second, not a measured camera rate.
/// </remarks>
[FormatMimeType("video/x-ingenient")]
[FormatDetectionPriority(50)]
public sealed class IngenientContainer : IVideoContainerReader<IngenientContainer> {

  private const int _HEADER_SIZE = 48;
  private const int _FRAME_TICKS = 48000;
  private static readonly CodecTag _Codec = CodecTag.FromCharacters("MJPG");

  private readonly MediaStreamInfo[] _streams;

  private IngenientContainer(ReadOnlyMemory<byte> data) {
    this.Data = data;
    this._streams = [
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = _Codec,
        Width = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[8..]),
        Height = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[10..]),
        FrameRate = new Rational(25, 1),
        TimeBase = new Rational(1, 1200000),
      },
    ];
  }

  /// <summary>The recording, whose packets and headers are windows onto these bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".cgi";
  public static string[] FileExtensions => [".cgi"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= _HEADER_SIZE + 2
       && header[..4].SequenceEqual("MJPG"u8)
       && header[_HEADER_SIZE] == 0xFF && header[_HEADER_SIZE + 1] == 0xD8;

  public static IngenientContainer FromSpan(ReadOnlySpan<byte> data) {
    _RequireSignature(data);
    return new(data.ToArray());
  }

  public static IngenientContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    _RequireSignature(data);
    return new(data);
  }

  public static IngenientContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(IngenientContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static VideoMetadata Metadata(IngenientContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _Codec)] };
  }

  /// <summary>Reads the camera's local wall-clock text without assigning it a time zone.</summary>
  /// <returns>The recorded time with unspecified kind, or null if absent or malformed.</returns>
  public static DateTime? GetCaptureTime(CodedPacket packet) {
    var header = packet.ContainerPrivateData.Span;
    if (header.Length != _HEADER_SIZE || !header[..4].SequenceEqual("MJPG"u8))
      return null;

    Span<char> timestamp = stackalloc char[19];
    Encoding.ASCII.GetChars(header.Slice(26, 19), timestamp);
    return DateTime.TryParseExact(timestamp, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
      DateTimeStyles.None, out var time) ? time : null;
  }

  /// <summary>Walks complete records and searches for the next header after damaged framing.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(IngenientContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container.Data;
    var offset = 0;
    var timestamp = 0L;

    while (offset <= data.Length - _HEADER_SIZE - 2) {
      var candidate = data.Span[offset..].IndexOf("MJPG"u8);
      if (candidate < 0)
        yield break;
      offset += candidate;

      var length = _PayloadLength(data.Span[offset..]);
      if (length == 0) {
        ++offset;
        continue;
      }

      yield return new(0, data.Slice(offset + _HEADER_SIZE, length), timestamp, timestamp,
        Duration: _FRAME_TICKS, IsKeyFrame: true, ContainerPrivateData: data.Slice(offset, _HEADER_SIZE));
      timestamp += _FRAME_TICKS;
      offset += _HEADER_SIZE + length;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(IngenientContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  private static void _RequireSignature(ReadOnlySpan<byte> data) {
    if (MatchesSignature(data) != true)
      throw new InvalidDataException("Ingenient requires an MJPG header followed by JPEG SOI at offset 48.");
  }

  private static int _PayloadLength(ReadOnlySpan<byte> record) {
    if (MatchesSignature(record) != true)
      return 0;

    var size = BinaryPrimitives.ReadUInt32LittleEndian(record[4..]);
    if (size < 4 || size > (uint)(record.Length - _HEADER_SIZE))
      return 0;

    var jpeg = record.Slice(_HEADER_SIZE, (int)size);
    // Check framing without decoding or mistaking an embedded JPEG thumbnail for the frame end.
    if (jpeg[^2] != 0xFF || jpeg[^1] != 0xD9 || JpegChunkLayout.FirstImageLength(jpeg) != jpeg.Length)
      return 0;

    return jpeg.Length;
  }
}
