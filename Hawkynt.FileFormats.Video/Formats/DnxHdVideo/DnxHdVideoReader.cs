using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.DnxHd;
using FileFormat.Core;

namespace FileFormat.DnxHdVideo;

/// <summary>Parses VC-3 (DNxHD / DNxHR) coding unit headers and splits raw elementary streams into frame packets.</summary>
internal static class DnxHdVideoReader {

  private const int _MIN_PROBE_BYTES = 0x2C;
  private const int _HD_HEADER_SIZE = 0x280;
  private const int _MAX_HEADER_SIZE = 0x10000;
  private const uint _EOF_MARKER = 0x600DC0DEu;

  private static readonly CodecTag _HD_CODEC = CodecTag.FromCharacters("AVdn");
  private static readonly CodecTag _HR_CODEC = CodecTag.FromCharacters("AVdh");

  internal readonly record struct UnitHeaderSummary(
    int HeaderSize,
    int Version,
    int Width,
    int ActiveLines,
    int DisplayHeight,
    int CompressionId,
    bool IsResolutionIndependent,
    bool FrameEncoded,
    int FieldFrameCount);

  internal static bool LooksLikeVc3Stream(ReadOnlySpan<byte> data)
    => TryReadUnitHeader(data, 0, out _);

  internal static bool TryReadUnitHeader(ReadOnlySpan<byte> data, int offset, out UnitHeaderSummary summary) {
    summary = default;
    if (offset < 0 || data.Length - offset < _MIN_PROBE_BYTES)
      return false;

    var span = data[offset..];
    var headerSize = BinaryPrimitives.ReadUInt32BigEndian(span);
    var version = span[4];

    if (version is < 1 or > 3)
      return false;

    if (version < 3) {
      if (headerSize != _HD_HEADER_SIZE)
        return false;
    } else {
      if (headerSize < _HD_HEADER_SIZE || headerSize > _MAX_HEADER_SIZE || (headerSize & 3u) != 0)
        return false;
    }

    var activeLines = BinaryPrimitives.ReadUInt16BigEndian(span[0x18..]);
    var samplesPerLine = BinaryPrimitives.ReadUInt16BigEndian(span[0x1A..]);
    if (activeLines == 0 || samplesPerLine == 0)
      return false;

    var cid = (int)BinaryPrimitives.ReadUInt32BigEndian(span[0x28..]);
    var cidInfo = DnxHdCompressionId.Find(cid);
    if (cidInfo == null)
      return false;

    // Coding Control A byte 0 (offset 5): FFC in bits 2..0 (1=frame, 2=field1, 3=field2).
    var ffc = span[5] & 0x07;
    // Image Geometry SST/FFE: byte 0x21 bit 1 = FFE (0 = field encoded, 1 = frame encoded) or FFC == 1.
    var frameEncoded = ffc == 1;
    var displayHeight = frameEncoded ? activeLines : activeLines * 2;

    summary = new(
      (int)headerSize,
      version,
      samplesPerLine,
      activeLines,
      displayHeight,
      cid,
      cidInfo.ResolutionIndependent,
      frameEncoded,
      ffc);
    return true;
  }

  internal static DnxHdVideoContainer FromSpan(ReadOnlySpan<byte> data)
    => _Open(data.ToArray());

  internal static DnxHdVideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  internal static IEnumerable<CodedPacket> Split(ReadOnlyMemory<byte> data) {
    var pos = 0;
    long ordinal = 0;

    while (pos < data.Length) {
      if (!TryReadUnitHeader(data.Span, pos, out var header))
        throw new InvalidDataException($"Expected a VC-3 coding unit header at byte {pos}, but found invalid header bytes.");

      if (pos + header.HeaderSize > data.Length)
        throw new InvalidDataException(
          $"VC-3 frame {ordinal} at byte {pos} declares a {header.HeaderSize}-byte header, exceeding the remaining {data.Length - pos} bytes.");

      var frameLength = _DetermineFrameLength(data.Span, pos, header);
      if (frameLength <= 0 || pos + frameLength > data.Length)
        throw new InvalidDataException(
          $"VC-3 frame {ordinal} at byte {pos} is truncated (expected {frameLength} bytes, {data.Length - pos} bytes remaining).");

      yield return new(
        StreamIndex: 0,
        Data: data.Slice(pos, frameLength),
        PresentationTimestamp: ordinal,
        DecodeTimestamp: ordinal,
        IsKeyFrame: true);

      pos += frameLength;
      ++ordinal;
    }
  }

  private static DnxHdVideoContainer _Open(ReadOnlyMemory<byte> data) {
    if (!TryReadUnitHeader(data.Span, 0, out var header))
      throw new InvalidDataException("The stream does not begin with a valid SMPTE ST 2019-1 (VC-3 / DNxHD / DNxHR) frame header.");

    if (data.Length < header.HeaderSize)
      throw new InvalidDataException(
        $"VC-3 header requires {header.HeaderSize} bytes, but the stream is only {data.Length} bytes.");

    var codec = header.IsResolutionIndependent ? _HR_CODEC : _HD_CODEC;
    int? declaredFrameCount = null;
    var profile = DnxHdProfile.Find(header.CompressionId);
    if (profile != null && data.Length % profile.FrameSize == 0)
      declaredFrameCount = data.Length / profile.FrameSize;

    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = codec,
      CodecId = "dnxhd",
      Width = header.Width,
      Height = header.DisplayHeight,
      DeclaredFrameCount = declaredFrameCount,
    };

    var metadata = new VideoMetadata {
      TextEntries = [
        new("compression_id", header.CompressionId.ToString()),
        new("header_version", header.Version.ToString()),
      ],
      Streams = [new(0, MediaStreamKind.Video, codec)],
    };

    return new(data, stream, metadata);
  }

  private static int _DetermineFrameLength(ReadOnlySpan<byte> span, int start, UnitHeaderSummary header) {
    // Classic fixed-size HD CIDs (Table C.1): look up exact frame size directly.
    var profile = DnxHdProfile.Find(header.CompressionId);
    if (profile != null) {
      if (start + profile.FrameSize <= span.Length)
        return profile.FrameSize;

      // Single field coding unit at end or truncated stream.
      if (!header.FrameEncoded && start + profile.CodingUnitSize == span.Length)
        return profile.CodingUnitSize;

      return profile.FrameSize; // triggers truncation error in caller
    }

    // Resolution-independent DNxHR (Table C.2): locate the 0x600DC0DE EOF marker immediately
    // preceding the next coding unit header, or consume through the end of the stream.
    var searchStart = start + header.HeaderSize;
    for (var i = searchStart; i <= span.Length - 4 - _MIN_PROBE_BYTES; ++i) {
      if (BinaryPrimitives.ReadUInt32BigEndian(span[i..]) == _EOF_MARKER) {
        var nextUnit = i + 4;
        if (TryReadUnitHeader(span, nextUnit, out var nextHeader)
            && nextHeader.CompressionId == header.CompressionId
            && nextHeader.Width == header.Width
            && nextHeader.ActiveLines == header.ActiveLines) {
          // For interlaced classic field pairs, pair field 1 + field 2 into a single frame packet.
          if (!header.FrameEncoded && header.FieldFrameCount == 2 && nextHeader.FieldFrameCount == 3) {
            var secondLen = _FindUnitEnd(span, nextUnit, nextHeader);
            return (nextUnit - start) + secondLen;
          }

          return nextUnit - start;
        }
      }
    }

    // No subsequent coding unit found; verify trailing EOF marker if present or return remainder.
    return span.Length - start;
  }

  private static int _FindUnitEnd(ReadOnlySpan<byte> span, int start, UnitHeaderSummary header) {
    var searchStart = start + header.HeaderSize;
    for (var i = searchStart; i <= span.Length - 4 - _MIN_PROBE_BYTES; ++i) {
      if (BinaryPrimitives.ReadUInt32BigEndian(span[i..]) == _EOF_MARKER) {
        var nextUnit = i + 4;
        if (TryReadUnitHeader(span, nextUnit, out var nextHeader)
            && nextHeader.CompressionId == header.CompressionId
            && nextHeader.Width == header.Width)
          return nextUnit - start;
      }
    }

    return span.Length - start;
  }
}
