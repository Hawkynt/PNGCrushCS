using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Avs2Video;

/// <summary>Parsed fields from an AVS2-P2 (IEEE 1857.4) sequence header (<c>00 00 01 B0</c>).</summary>
internal readonly record struct Avs2SequenceHeader(
  byte ProfileId,
  byte LevelId,
  bool Progressive,
  bool FieldCoded,
  int Width,
  int Height,
  int ChromaFormat,
  int SamplePrecisionBits,
  int EncodingPrecisionBits,
  bool Is10Bit,
  int BitDepth,
  int AspectRatio,
  int FrameRateCode,
  Rational FrameRate,
  bool LowDelay,
  byte[] RawHeader);

/// <summary>Parses and splits AVS2-P2 (IEEE 1857.4) elementary streams into picture packets.</summary>
/// <remarks>
/// Sequence header parsing and frame-boundary rules cross-checked against FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/avs2dec.c</c> and <c>libavcodec/avs2_parser.c</c>.
/// </remarks>
public static class Avs2VideoReader {

  internal const byte SequenceStartCode = 0xB0;
  internal const byte SequenceEndCode = 0xB1;
  internal const byte UserDataCode = 0xB2;
  internal const byte IntraPictureCode = 0xB3;
  internal const byte ExtensionStartCode = 0xB5;
  internal const byte InterPictureCode = 0xB6;
  internal const byte VideoEditCode = 0xB7;

  internal const byte ProfileMain = 0x20;
  internal const byte ProfileMain10 = 0x22;
  internal const byte ProfileMainPicture = 0x30;
  internal const byte ProfileMain10Picture = 0x32;

  private const int _MIN_SEQUENCE_PAYLOAD_BYTES = 15;
  private const int _PROBE_MIN_SEQUENCE_PAYLOAD_BYTES = 21; // matches FFmpeg avs2_probe (hds >= 21)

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
    new(100, 1),
    new(120, 1),
    new(200, 1),
    new(240, 1),
    new(300, 1),
  ];

  internal static bool LooksLikeByteStream(ReadOnlySpan<byte> data) {
    if (!TryParseSequenceHeader(data, out var hdr, out var payloadBytes))
      return false;

    // FFmpeg's avs2_probe requires sequence header length >= 21 bytes after 00 00 01 B0 to separate
    // AVS2 from CAVS1 (14-byte sequence header) and MPEG-4 (5-byte VOS).
    if (payloadBytes < _PROBE_MIN_SEQUENCE_PAYLOAD_BYTES)
      return false;

    var sawPic = false;
    for (var i = 4 + payloadBytes; i + 3 < data.Length; ++i) {
      if (data[i] != 0x00 || data[i + 1] != 0x00 || data[i + 2] != 0x01)
        continue;

      var code = data[i + 3];
      if (code is IntraPictureCode or InterPictureCode)
        sawPic = true;
      else if (code == SequenceEndCode)
        break;

      i += 2;
    }

    return sawPic && hdr.Width > 0 && hdr.Height > 0;
  }

  internal static bool TryParseSequenceHeader(
    ReadOnlySpan<byte> data,
    out Avs2SequenceHeader header,
    out int payloadLength) {
    header = default;
    payloadLength = 0;

    if (data.Length < 4 + _MIN_SEQUENCE_PAYLOAD_BYTES)
      return false;

    if (data[0] != 0x00 || data[1] != 0x00 || data[2] != 0x01 || data[3] != SequenceStartCode)
      return false;

    var profile = data[4];
    if (profile is not (ProfileMain or ProfileMain10 or ProfileMainPicture or ProfileMain10Picture))
      return false;

    var nextStart = _FindNextStartCode(data, 4);
    payloadLength = (nextStart >= 0 ? nextStart : data.Length) - 4;
    if (payloadLength < _MIN_SEQUENCE_PAYLOAD_BYTES)
      return false;

    var level = data[5];
    var bitPos = 16; // relative to byte 4
    var payload = data.Slice(4, Math.Min(payloadLength, 20));

    var progressive = _ReadBits(payload, ref bitPos, 1) != 0;
    var fieldCoded = _ReadBits(payload, ref bitPos, 1) != 0;
    var width = _ReadBits(payload, ref bitPos, 14);
    var height = _ReadBits(payload, ref bitPos, 14);
    var chroma = _ReadBits(payload, ref bitPos, 2);
    var samplePrecisionCode = _ReadBits(payload, ref bitPos, 3);
    var isMain10Profile = profile is ProfileMain10 or ProfileMain10Picture;
    var encodingPrecisionCode = isMain10Profile ? _ReadBits(payload, ref bitPos, 3) : 1;
    var aspectRatio = _ReadBits(payload, ref bitPos, 4);
    var frameRateCode = _ReadBits(payload, ref bitPos, 4);
    _ReadBits(payload, ref bitPos, 18); // bit_rate_lower
    var marker1 = _ReadBits(payload, ref bitPos, 1);
    _ReadBits(payload, ref bitPos, 12); // bit_rate_upper
    var lowDelay = _ReadBits(payload, ref bitPos, 1) != 0;

    if (width == 0 || height == 0 || chroma is not (1 or 2))
      return false;
    if (samplePrecisionCode is not (1 or 2) || encodingPrecisionCode is not (1 or 2))
      return false;
    if (aspectRatio == 0 || frameRateCode is < 1 or > 13 || marker1 != 1)
      return false;

    var sampleBits = samplePrecisionCode == 2 ? 10 : 8;
    var encodingBits = encodingPrecisionCode == 2 ? 10 : 8;
    var is10Bit = isMain10Profile || sampleBits == 10 || encodingBits == 10;

    var rawLen = Math.Min(4 + payloadLength, data.Length);
    header = new(
      ProfileId: profile,
      LevelId: level,
      Progressive: progressive,
      FieldCoded: fieldCoded,
      Width: width,
      Height: height,
      ChromaFormat: chroma,
      SamplePrecisionBits: sampleBits,
      EncodingPrecisionBits: encodingBits,
      Is10Bit: is10Bit,
      BitDepth: Math.Max(sampleBits, encodingBits),
      AspectRatio: aspectRatio,
      FrameRateCode: frameRateCode,
      FrameRate: _FrameRates[frameRateCode],
      LowDelay: lowDelay,
      RawHeader: data[..rawLen].ToArray());
    return true;
  }

  public static Avs2VideoContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static Avs2VideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  private static Avs2VideoContainer _Open(ReadOnlyMemory<byte> data) {
    if (!TryParseSequenceHeader(data.Span, out var header, out _))
      throw new InvalidDataException("Data does not begin with a valid AVS2-P2 (IEEE 1857.4) sequence header (00 00 01 B0).");

    return new(data, header);
  }

  /// <summary>Splits an AVS2-P2 elementary stream into one packet per coded picture, matching FFmpeg <c>avs2_parser.c</c>.</summary>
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
          pendingBoundary = -1;
          nextIsKeyFrame = false;
          continue;

        default:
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
