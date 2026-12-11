using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.NcVideo;

/// <summary>An NC camera feed (<c>.v</c>) container framing MPEG-4 Part 2 packets behind 16-byte <c>00 00 01 A5</c> headers.</summary>
/// <remarks>
/// Syncword (<c>0x000001A5</c>), 16-byte header layout, and probe rules cross-checked against
/// FFmpeg's LGPL-2.1-or-later <c>libavformat/ncdec.c</c>.
/// </remarks>
[FormatDetectionPriority(62)]
[FormatMimeType("video/x-nc")]
public sealed class NcVideoContainer : IVideoContainerReader<NcVideoContainer> {

  internal const uint SyncFlag = 0x000001A5u;
  internal const int PacketHeaderSize = 16;

  private static readonly MediaStreamInfo[] _Streams = [
    new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("mp4v"),
      CodecId = "mp4v",
      TimeBase = new Rational(1, 100),
    },
  ];

  private static readonly VideoMetadata _Metadata = new() {
    Streams = [new(0, MediaStreamKind.Video, CodecTag.FromCharacters("mp4v"))],
  };

  private NcVideoContainer(ReadOnlyMemory<byte> data) => this.Data = data;

  /// <summary>The raw NC camera feed bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".v";
  public static string[] FileExtensions => [".v"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < PacketHeaderSize + 4)
      return null;
    if (BinaryPrimitives.ReadUInt32BigEndian(header[0..4]) != SyncFlag)
      return null;

    var size = BinaryPrimitives.ReadUInt16LittleEndian(header[5..7]);
    if (size == 0)
      return null;

    if (PacketHeaderSize + size + 4 <= header.Length)
      return BinaryPrimitives.ReadUInt32BigEndian(header[(PacketHeaderSize + size)..]) == SyncFlag ? true : null;

    // Single-packet buffer or probe window smaller than first packet: verify MPEG-4 start code prefix.
    return header[PacketHeaderSize] == 0x00 && header[PacketHeaderSize + 1] == 0x00 && header[PacketHeaderSize + 2] == 0x01
      ? true
      : null;
  }

  public static NcVideoContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static NcVideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static NcVideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("NC camera feed file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(NcVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return _Streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(NcVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var pos = 0;
    var length = container.Data.Length;
    var ordinal = 0L;

    while (pos + PacketHeaderSize <= length) {
      var syncPos = _FindSync(container.Data, pos);
      if (syncPos < 0 || syncPos + PacketHeaderSize > length)
        yield break;

      var size = _ReadU16Le(container.Data, syncPos + 5);
      pos = syncPos + PacketHeaderSize;
      if (size == 0)
        continue;
      if (pos + size > length)
        throw new InvalidDataException($"Truncated NC camera packet ({size} bytes) at offset {pos}.");

      var payload = container.Data.Slice(pos, size);
      var isKey = _LooksLikeIntraMpeg4(payload);
      yield return new(
        StreamIndex: 0,
        Data: payload,
        PresentationTimestamp: ordinal,
        DecodeTimestamp: ordinal,
        IsKeyFrame: isKey);

      ++ordinal;
      pos += size;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(NcVideoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(NcVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return _Metadata;
  }

  private static NcVideoContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < PacketHeaderSize || BinaryPrimitives.ReadUInt32BigEndian(span[0..4]) != SyncFlag)
      throw new InvalidDataException("Data does not begin with an NC camera feed sync flag (00 00 01 A5).");

    var size = BinaryPrimitives.ReadUInt16LittleEndian(span[5..7]);
    if (size == 0 || PacketHeaderSize + size > span.Length)
      throw new InvalidDataException($"Invalid or truncated opening NC camera packet (size {size}).");

    return new(data);
  }

  private static int _FindSync(ReadOnlyMemory<byte> data, int start) {
    var span = data.Span;
    for (var i = start; i + 4 <= span.Length; ++i)
      if (span[i] == 0x00 && span[i + 1] == 0x00 && span[i + 2] == 0x01 && span[i + 3] == 0xA5)
        return i;

    return -1;
  }

  private static ushort _ReadU16Le(ReadOnlyMemory<byte> data, int offset)
    => BinaryPrimitives.ReadUInt16LittleEndian(data.Span[offset..]);

  private static bool _LooksLikeIntraMpeg4(ReadOnlyMemory<byte> payload) {
    var s = payload.Span;
    for (var i = 0; i + 4 < s.Length; ++i)
      if (s[i] == 0x00 && s[i + 1] == 0x00 && s[i + 2] == 0x01) {
        if (s[i + 3] == 0xB0 || s[i + 3] == 0x20)
          return true;
        if (s[i + 3] == 0xB6)
          return (s[i + 4] >> 6) == 0; // I-VOP
      }

    return false;
  }
}
