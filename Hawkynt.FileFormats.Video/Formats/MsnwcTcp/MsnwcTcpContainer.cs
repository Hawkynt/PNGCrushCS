using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.MsnwcTcp;

/// <summary>Read-only MSN Messenger TCP webcam capture containing opaque ML20 (Mimic) video packets.</summary>
/// <remarks>
/// Framing from FFmpeg's LGPL-2.1-or-later msnwc_tcp.c. The initial resolution and unsigned
/// millisecond timestamps come from the 24-byte record headers. No fixed frame rate, duration,
/// audio or index is declared. Damaged headers are skipped by scanning for the next complete
/// record; payload damage behind a valid header cannot be detected at the container level.
/// </remarks>
[FormatDetectionPriority(60)]
[FormatMimeType("video/x-msnwctcp")]
public sealed class MsnwcTcpContainer : IVideoContainerReader<MsnwcTcpContainer> {

  private const int _HEADER_SIZE = 24;
  private static readonly CodecTag _codec = CodecTag.FromCharacters("ML20");
  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _firstOffset;
  private readonly MediaStreamInfo _stream;

  private MsnwcTcpContainer(ReadOnlyMemory<byte> data, int firstOffset, _Header header) {
    this._data = data;
    this._firstOffset = firstOffset;
    this._stream = new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _codec,
      Width = header.Width,
      Height = header.Height,
      TimeBase = new Rational(1, 1000),
      FrameRate = Rational.Unknown,
    };
  }

  /// <summary>Extension used by the public ML20 capture corpus.</summary>
  public static string PrimaryExtension => ".cam";

  /// <summary>Recognized webcam capture extensions.</summary>
  public static string[] FileExtensions => [".cam", ".ml20", ".msnwctcp"];

  /// <summary>Looks for the complete framing signature, including after a connection preamble.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => _Find(header, 0, false, out _) >= 0 ? true : null;

  /// <summary>Opens a copy of the supplied capture.</summary>
  public static MsnwcTcpContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  /// <summary>Opens the caller's array without copying the payloads.</summary>
  public static MsnwcTcpContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  /// <summary>Opens a capture file.</summary>
  public static MsnwcTcpContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>The single video stream with initial dimensions and a millisecond time base.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(MsnwcTcpContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [container._stream];
  }

  /// <summary>Lazily walks complete records, preserving coded bytes, PTS, DTS and the header key flag.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(MsnwcTcpContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var data = container._data;
    var at = container._firstOffset;
    while ((at = _Find(data.Span, at, true, out var header)) >= 0) {
      var payloadAt = at + _HEADER_SIZE;
      var size = (int)header.Size;
      yield return new(
        StreamIndex: 0,
        Data: data.Slice(payloadAt, size),
        PresentationTimestamp: header.Timestamp,
        DecodeTimestamp: header.Timestamp,
        IsKeyFrame: (header.Flags & 1) != 0);

      at = payloadAt + size;
    }
  }

  /// <summary>Walks stream zero; no other stream exists.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(MsnwcTcpContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>The capture declares only the ML20 video stream, without global metadata.</summary>
  public static VideoMetadata Metadata(MsnwcTcpContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _codec)] };
  }

  private static MsnwcTcpContainer _Open(ReadOnlyMemory<byte> data) {
    var at = _Find(data.Span, 0, true, out var header);
    if (at < 0)
      throw new InvalidDataException("No complete MSN TCP webcam (ML20) packet was found.");

    return new(data, at, header);
  }

  private static int _Find(ReadOnlySpan<byte> data, int at, bool requirePayload, out _Header header) {
    for (; at <= data.Length - _HEADER_SIZE; ++at) {
      if (!_TryHeader(data[at..], out header))
        continue;

      if (!requirePayload || header.Size <= (uint)(data.Length - at - _HEADER_SIZE))
        return at;
    }

    header = default;
    return -1;
  }

  private static bool _TryHeader(ReadOnlySpan<byte> data, out _Header header) {
    header = default;
    if (BinaryPrimitives.ReadUInt16LittleEndian(data) != _HEADER_SIZE || !data.Slice(12, 4).SequenceEqual("ML20"u8))
      return false;

    var width = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    if ((width, height) is not ((160, 120) or (320, 240)))
      return false;

    var size = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
    if (size == 0 || size > int.MaxValue)
      return false;

    header = new(width, height, BinaryPrimitives.ReadUInt16LittleEndian(data[6..]), size,
      BinaryPrimitives.ReadUInt32LittleEndian(data[20..]));
    return true;
  }

  private readonly record struct _Header(ushort Width, ushort Height, ushort Flags, uint Size, uint Timestamp);
}
