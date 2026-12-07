using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CavsVideo;

/// <summary>Parsed fields from a Chinese AVS1-P2 sequence header (<c>00 00 01 B0</c>).</summary>
internal readonly record struct CavsSequenceHeader(
  byte ProfileId,
  byte LevelId,
  bool Progressive,
  int Width,
  int Height,
  int ChromaFormat,
  int SamplePrecision,
  int AspectRatio,
  int FrameRateCode,
  Rational FrameRate,
  byte[] RawHeader);

/// <summary>Parses and splits Chinese AVS1-P2 (GB/T 20090.2) elementary streams into picture packets.</summary>
/// <remarks>
/// Start-code constants and probe rules cross-checked against FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/cavsvideodec.c</c>.
/// </remarks>
public static class CavsVideoReader {

  internal const byte SequenceStartCode = 0xB0;
  internal const byte SequenceEndCode = 0xB1;
  internal const byte UserDataCode = 0xB2;
  internal const byte IntraPictureCode = 0xB3;
  internal const byte UndefStartCode = 0xB4;
  internal const byte ExtensionStartCode = 0xB5;
  internal const byte InterPictureCode = 0xB6;
  internal const byte VideoEditCode = 0xB7;

  internal const byte ProfileJizhun = 0x20;
  internal const byte ProfileBroadcasting = 0x48;

  private const int _MIN_SEQUENCE_HEADER_BYTES = 18; // 4-byte start code + 14-byte fixed payload
  private const int _MAX_CAVS_PAYLOAD_BEFORE_NEXT_UNIT = 20; // AVS2 sequence header payloads are >= 21 bytes

  private static readonly Rational[] _FrameRates = [
    default,
    new(24000, 1001),
    new(24, 1),
    new(25, 1),
    new(30000, 1001),
    new(30, 1),
    new(50, 1),
    new(60000, 1001),
    new(60, 1),
  ];

  internal static bool LooksLikeByteStream(ReadOnlySpan<byte> data) {
    if (!TryParseSequenceHeader(data, out var hdr, out var payloadBytes))
      return false;

    // AVS2 sequence headers are >= 21 bytes after 00 00 01 B0; CAVS1 sequence headers are 14..20 bytes.
    if (payloadBytes >= 21)
      return false;

    // Verify at least one valid unit start code follows and reject undefined/MPEG-4-only start codes.
    var sawPic = false;
    var lastSlice = -1;
    for (var i = 4 + payloadBytes; i + 3 < data.Length; ++i) {
      if (data[i] != 0x00 || data[i + 1] != 0x00 || data[i + 2] != 0x01)
        continue;

      var code = data[i + 3];
      if (code == UndefStartCode || code > VideoEditCode)
        return false;

      if (code < SequenceStartCode) {
        if (code < lastSlice)
          return false;
        lastSlice = code;
      } else {
        lastSlice = -1;
        if (code is IntraPictureCode or InterPictureCode)
          sawPic = true;
      }

      i += 2;
    }

    return sawPic && hdr.Width > 0 && hdr.Height > 0;
  }

  internal static bool TryParseSequenceHeader(
    ReadOnlySpan<byte> data,
    out CavsSequenceHeader header,
    out int payloadLength) {
    header = default;
    payloadLength = 0;

    if (data.Length < _MIN_SEQUENCE_HEADER_BYTES)
      return false;

    if (data[0] != 0x00 || data[1] != 0x00 || data[2] != 0x01 || data[3] != SequenceStartCode)
      return false;

    var profile = data[4];
    if (profile is not (ProfileJizhun or ProfileBroadcasting))
      return false;

    // Find next start code to measure sequence header payload length (must not be MPEG-4's 5-byte VOS).
    var nextStart = _FindNextStartCode(data, 4);
    payloadLength = (nextStart >= 0 ? nextStart : data.Length) - 4;
    if (payloadLength < 14)
      return false;

    var level = data[5];
    var bitPos = 16; // relative to byte 4
    var payload = data.Slice(4, Math.Min(payloadLength, 16));

    var progressive = _ReadBits(payload, ref bitPos, 1) != 0;
    var width = _ReadBits(payload, ref bitPos, 14);
    var height = _ReadBits(payload, ref bitPos, 14);
    var chroma = _ReadBits(payload, ref bitPos, 2);
    var samplePrecision = _ReadBits(payload, ref bitPos, 3);
    var aspectRatio = _ReadBits(payload, ref bitPos, 4);
    var frameRateCode = _ReadBits(payload, ref bitPos, 4);
    _ReadBits(payload, ref bitPos, 18); // bit_rate_lower
    var marker1 = _ReadBits(payload, ref bitPos, 1);
    _ReadBits(payload, ref bitPos, 12); // bit_rate_upper
    _ReadBits(payload, ref bitPos, 1);  // low_delay
    var marker2 = _ReadBits(payload, ref bitPos, 1);

    if (width == 0 || height == 0 || chroma is not (1 or 2) || samplePrecision != 1)
      return false;
    if (aspectRatio == 0 || frameRateCode is < 1 or > 8)
      return false;
    if (marker1 != 1 || marker2 != 1)
      return false;

    var rawLen = Math.Min(4 + payloadLength, data.Length);
    header = new(
      ProfileId: profile,
      LevelId: level,
      Progressive: progressive,
      Width: width,
      Height: height,
      ChromaFormat: chroma,
      SamplePrecision: samplePrecision,
      AspectRatio: aspectRatio,
      FrameRateCode: frameRateCode,
      FrameRate: _FrameRates[frameRateCode],
      RawHeader: data[..rawLen].ToArray());
    return true;
  }

  public static CavsVideoContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static CavsVideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  private static CavsVideoContainer _Open(ReadOnlyMemory<byte> data) {
    if (!TryParseSequenceHeader(data.Span, out var header, out var payloadLen))
      throw new InvalidDataException("Data does not begin with a valid Chinese AVS1-P2 (CAVS) sequence header (00 00 01 B0).");

    if (payloadLen > _MAX_CAVS_PAYLOAD_BEFORE_NEXT_UNIT)
      throw new InvalidDataException("Sequence header payload exceeds AVS1-P2 size (this stream appears to be AVS2 or AVS3).");

    return new(data, header);
  }

  /// <summary>Splits an AVS1-P2 elementary stream into one packet per coded picture, matching FFmpeg <c>cavsvideo</c>.</summary>
  internal static IEnumerable<CodedPacket> Split(ReadOnlyMemory<byte> data) {
    var packetStart = 0;
    var pendingBoundary = -1;
    var sawPicture = false;
    var isKeyFrame = false;
    var nextIsKeyFrame = false;
    var ordinal = 0L;

    foreach (var (position, code) in _StartCodes(data)) {
      switch (code) {
        case < SequenceStartCode:
          // Slice data belongs to the open picture.
          pendingBoundary = -1;
          nextIsKeyFrame = false;
          continue;

        case IntraPictureCode:
        case InterPictureCode:
          if (sawPicture) {
            var boundary = pendingBoundary >= 0 ? pendingBoundary : position;
            yield return new(0, data[packetStart..boundary], PresentationTimestamp: null, DecodeTimestamp: ordinal, IsKeyFrame: isKeyFrame);
            ++ordinal;
            packetStart = boundary;
            isKeyFrame = nextIsKeyFrame || code == IntraPictureCode;
          } else
            isKeyFrame |= code == IntraPictureCode;

          sawPicture = true;
          pendingBoundary = -1;
          nextIsKeyFrame = false;
          continue;

        case SequenceEndCode:
          // Keep trailing sequence_end_code attached to the final picture (matches ffprobe -show_packets).
          pendingBoundary = -1;
          nextIsKeyFrame = false;
          continue;

        default:
          // Sequence header, extension, user data, or video edit code belongs to the picture that follows it.
          if (sawPicture) {
            if (pendingBoundary < 0)
              pendingBoundary = position;
            nextIsKeyFrame |= code == SequenceStartCode;
          } else
            isKeyFrame |= code == SequenceStartCode;

          continue;
      }
    }

    if (sawPicture)
      yield return new(0, data[packetStart..], PresentationTimestamp: null, DecodeTimestamp: ordinal, IsKeyFrame: isKeyFrame);
  }

  private static IEnumerable<(int Position, byte Code)> _StartCodes(ReadOnlyMemory<byte> data) {
    for (var i = 0; i + 3 < data.Length; ++i) {
      if (!_IsStartCode(data, i))
        continue;

      yield return (i, _At(data, i + 3));
      i += 2;
    }
  }

  private static bool _IsStartCode(ReadOnlyMemory<byte> data, int offset) {
    var s = data.Span;
    return s[offset] == 0x00 && s[offset + 1] == 0x00 && s[offset + 2] == 0x01;
  }

  private static byte _At(ReadOnlyMemory<byte> data, int offset) => data.Span[offset];

  private static int _FindNextStartCode(ReadOnlySpan<byte> data, int startOffset) {
    for (var i = startOffset; i + 3 < data.Length; ++i)
      if (data[i] == 0x00 && data[i + 1] == 0x00 && data[i + 2] == 0x01)
        return i;

    return -1;
  }

  private static int _ReadBits(ReadOnlySpan<byte> data, ref int bitPos, int count) {
    var value = 0;
    for (var i = 0; i < count; ++i) {
      var byteIdx = bitPos >> 3;
      var bitIdx = 7 - (bitPos & 7);
      value = (value << 1) | ((data[byteIdx] >> bitIdx) & 1);
      ++bitPos;
    }

    return value;
  }
}
