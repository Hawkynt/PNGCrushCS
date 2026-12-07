using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Pva;

/// <summary>A TechnoTrend PVA (<c>.pva</c>) DVB capture container carrying MPEG-2 video and PES-wrapped MP2 audio.</summary>
/// <remarks>
/// 8-byte <c>AV</c> packet header, 0x55 reserved byte, 90 kHz PTS, and PES audio packet parsing
/// cross-checked against FFmpeg's LGPL-2.1-or-later <c>libavformat/pva.c</c>.
/// </remarks>
[FormatDetectionPriority(61)]
[FormatMimeType("video/x-pva")]
public sealed class PvaContainer : IVideoContainerReader<PvaContainer> {

  internal const ushort MagicAv = 0x4156; // "AV"
  internal const byte StreamVideo = 1;
  internal const byte StreamAudio = 2;
  internal const byte ReservedByte = 0x55;
  internal const byte PtsFlag = 0x10;
  internal const int MaxPayloadLength = 0x17F8; // 6136 bytes
  internal const int HeaderSize = 8;

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;

  private PvaContainer(ReadOnlyMemory<byte> data, bool hasAudio) {
    this.Data = data;
    var streams = new List<MediaStreamInfo> {
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("MPG2"),
        CodecId = "MPG2",
        TimeBase = new Rational(1, 90000),
      },
    };
    var streamMeta = new List<MediaStreamMetadata> {
      new(0, MediaStreamKind.Video, CodecTag.FromCharacters("MPG2")),
    };

    if (hasAudio) {
      streams.Add(new() {
        Index = 1,
        Kind = MediaStreamKind.Audio,
        Codec = CodecTag.FromCharacters(".mp2"),
        CodecId = "A_MPEG/L2",
        TimeBase = new Rational(1, 90000),
      });
      streamMeta.Add(new(1, MediaStreamKind.Audio, CodecTag.FromCharacters(".mp2")));
    }

    this._streams = [.. streams];
    this._metadata = new() { Streams = streamMeta };
  }

  /// <summary>The raw TechnoTrend PVA bytes.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".pva";
  public static string[] FileExtensions => [".pva"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var firstLen = _CheckPacket(header);
    if (firstLen < 0)
      return null;

    if (header.Length >= firstLen + HeaderSize)
      return _CheckPacket(header[firstLen..]) >= 0 ? true : null;

    // Single-packet buffer: verify video stream carries an MPEG-2 start code.
    var streamId = header[2];
    var flags = header[5];
    var payloadOff = HeaderSize + (streamId == StreamVideo && (flags & PtsFlag) != 0 ? 4 : 0);
    return payloadOff + 4 <= header.Length
           && header[payloadOff] == 0x00 && header[payloadOff + 1] == 0x00 && header[payloadOff + 2] == 0x01
      ? true
      : null;
  }

  public static PvaContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static PvaContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static PvaContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("TechnoTrend PVA file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(PvaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  /// <summary>
  /// Walks PVA packets, reassembling multi-packet MPEG-2 coded pictures so decoders receive complete
  /// pictures while preserving 90 kHz timestamps and PES-unwrapped MP2 audio packets.
  /// </summary>
  public static IEnumerable<CodedPacket> ReadPackets(PvaContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var pos = 0;
    var totalLength = container.Data.Length;
    var continuePes = 0;
    using var videoBuf = new MemoryStream();
    long? pendingVideoPts = null;
    var videoOrdinal = 0L;

    while (pos + HeaderSize <= totalLength) {
      var (streamId, flags, payloadLen) = _ReadHeader(container.Data, pos);
      pos += HeaderSize;

      if (payloadLen > totalLength - pos)
        throw new InvalidDataException($"Truncated PVA packet payload ({payloadLen} bytes) at offset {pos}.");

      if (streamId == StreamVideo) {
        long? pts = null;
        var payOff = pos;
        var payLen = payloadLen;

        if ((flags & PtsFlag) != 0) {
          if (payLen < 4)
            throw new InvalidDataException("Truncated PVA video PTS field.");
          pts = _ReadU32Be(container.Data, payOff);
          payOff += 4;
          payLen -= 4;

          // A new PTS signals the start of a new video access unit; flush the accumulated picture.
          if (videoBuf.Length > 0) {
            foreach (var pkt in _FlushVideoBuffer(videoBuf, pendingVideoPts, ref videoOrdinal))
              yield return pkt;
            videoBuf.SetLength(0);
          }

          pendingVideoPts = pts;
        }

        if (payLen > 0)
          videoBuf.Write(container.Data.Span.Slice(payOff, payLen));

        pos += payloadLen;
      } else {
        var payOff = pos;
        var payLen = payloadLen;
        long? audioPts = null;

        if (continuePes <= 0) {
          if (payLen < 9) {
            pos += payloadLen;
            continue;
          }

          var pesInfo = _ParseAudioPesHeader(container.Data, payOff, payLen);
          if (!pesInfo.Valid) {
            pos += payloadLen;
            continue;
          }

          payOff += pesInfo.HeaderBytes;
          payLen -= pesInfo.HeaderBytes;
          continuePes = pesInfo.PesPayloadRemaining;
          audioPts = pesInfo.Pts;
        }

        continuePes = Math.Max(0, continuePes - payLen);
        if (payLen > 0)
          yield return new(
            StreamIndex: 1,
            Data: container.Data.Slice(payOff, payLen),
            PresentationTimestamp: audioPts,
            DecodeTimestamp: audioPts,
            IsKeyFrame: true);

        pos += payloadLen;
      }
    }

    if (videoBuf.Length > 0)
      foreach (var pkt in _FlushVideoBuffer(videoBuf, pendingVideoPts, ref videoOrdinal))
        yield return pkt;
  }

  public static IEnumerable<CodedPacket> ReadPackets(PvaContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    foreach (var pkt in ReadPackets(container))
      if (pkt.StreamIndex == streamIndex)
        yield return pkt;
  }

  public static VideoMetadata Metadata(PvaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }

  private static IEnumerable<CodedPacket> _FlushVideoBuffer(MemoryStream buffer, long? firstPts, ref long ordinal) {
    var bytes = buffer.ToArray();
    // Split on MPEG-2 picture boundaries if multiple pictures were concatenated without intermediate PTS flags.
    var starts = new List<int>();
    var sawPic = false;
    var pendingHeader = -1;

    for (var i = 0; i + 3 < bytes.Length; ++i) {
      if (bytes[i] != 0x00 || bytes[i + 1] != 0x00 || bytes[i + 2] != 0x01)
        continue;
      var code = bytes[i + 3];
      if (code == 0x00) {
        if (sawPic)
          starts.Add(pendingHeader >= 0 ? pendingHeader : i);
        sawPic = true;
        pendingHeader = -1;
      } else if (code is >= 0x01 and <= 0xAF) {
        pendingHeader = -1;
      } else if (sawPic && pendingHeader < 0 && code is 0xB3 or 0xB5 or 0xB8) {
        pendingHeader = i;
      }

      i += 2;
    }

    var results = new List<CodedPacket>(starts.Count + 1);
    var prev = 0;
    for (var s = 0; s <= starts.Count; ++s) {
      var end = s < starts.Count ? starts[s] : bytes.Length;
      if (end <= prev)
        continue;

      var slice = bytes.AsMemory(prev, end - prev);
      var isKey = _HasSequenceHeader(slice.Span);
      var pts = s == 0 ? firstPts : null;
      results.Add(new(0, slice, pts, ordinal++, IsKeyFrame: isKey));
      prev = end;
    }

    return results;
  }

  private static bool _HasSequenceHeader(ReadOnlySpan<byte> data) {
    for (var i = 0; i + 3 < data.Length; ++i)
      if (data[i] == 0x00 && data[i + 1] == 0x00 && data[i + 2] == 0x01 && data[i + 3] == 0xB3)
        return true;

    return false;
  }

  private static PvaContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    var firstLen = _CheckPacket(span);
    if (firstLen < 0 || firstLen > span.Length)
      throw new InvalidDataException("Data does not begin with a valid TechnoTrend PVA ('AV') packet header.");

    var hasAudio = false;
    var pos = 0;
    while (pos + HeaderSize <= span.Length) {
      var packetLen = _CheckPacket(span[pos..]);
      if (packetLen < 0 || pos + packetLen > span.Length)
        throw new InvalidDataException($"Invalid or truncated PVA packet at offset {pos}.");

      if (span[pos + 2] == StreamAudio)
        hasAudio = true;

      pos += packetLen;
    }

    return new(data, hasAudio);
  }

  private static int _CheckPacket(ReadOnlySpan<byte> p) {
    if (p.Length < HeaderSize)
      return -1;

    var sync = BinaryPrimitives.ReadUInt16BigEndian(p[0..2]);
    var streamId = p[2];
    var reserved = p[4];
    var flags = p[5];
    var length = BinaryPrimitives.ReadUInt16BigEndian(p[6..8]);

    if (sync != MagicAv || streamId is not (StreamVideo or StreamAudio) || reserved != ReservedByte
        || (flags & 0xE0) != 0 || length > MaxPayloadLength)
      return -1;

    return HeaderSize + length;
  }

  private static (byte StreamId, byte Flags, int PayloadLength) _ReadHeader(ReadOnlyMemory<byte> data, int pos) {
    var s = data.Span;
    var sync = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(pos, 2));
    var streamId = s[pos + 2];
    var flags = s[pos + 5];
    var length = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(pos + 6, 2));
    if (sync != MagicAv || streamId is not (StreamVideo or StreamAudio) || length > MaxPayloadLength)
      throw new InvalidDataException($"Malformed PVA packet header at offset {pos}.");

    return (streamId, flags, length);
  }

  private static uint _ReadU32Be(ReadOnlyMemory<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32BigEndian(data.Span[offset..]);

  private static (bool Valid, int HeaderBytes, int PesPayloadRemaining, long? Pts) _ParseAudioPesHeader(
    ReadOnlyMemory<byte> data,
    int offset,
    int avail) {
    var s = data.Span.Slice(offset, avail);
    var signal = (s[0] << 16) | (s[1] << 8) | s[2];
    var pesPacketLen = BinaryPrimitives.ReadUInt16BigEndian(s[4..6]);
    var pesFlags = BinaryPrimitives.ReadUInt16BigEndian(s[6..8]);
    var hdrDataLen = s[8];

    if (signal != 1 || hdrDataLen == 0 || 9 + hdrDataLen > avail)
      return (false, 0, 0, null);

    long? pts = null;
    if ((pesFlags & 0x80) != 0 && hdrDataLen >= 5 && (s[9] & 0xF0) == 0x20) {
      var p = s.Slice(9, 5);
      pts = (((long)(p[0] & 0x0E)) << 29)
            | ((long)p[1] << 22)
            | (((long)(p[2] & 0xFE)) << 14)
            | ((long)p[3] << 7)
            | ((long)(p[4] >> 1));
    }

    var remaining = Math.Max(0, pesPacketLen - 3 - hdrDataLen);
    return (true, 9 + hdrDataLen, remaining, pts);
  }
}
