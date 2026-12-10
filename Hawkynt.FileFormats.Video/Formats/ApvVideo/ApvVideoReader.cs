using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.ApvVideo;

/// <summary>Parses Samsung APV raw access units, PBU headers and <c>frame_info()</c> metadata.</summary>
internal static class ApvVideoReader {

  internal const uint SignatureApv1 = 0x61507631u; // "aPv1"
  internal const int MinAuSize = 12; // 4 ("aPv1") + 4 (pbu_size) + 4 (pbu_header)
  private const uint _MAX_AU_SIZE = 256u * 1024u * 1024u;

  internal const byte PbuPrimaryFrame = 1;
  internal const byte PbuNonPrimaryFrame = 2;
  internal const byte PbuPreviewFrame = 25;
  internal const byte PbuDepthFrame = 26;
  internal const byte PbuAlphaFrame = 27;
  internal const byte PbuAccessUnitInfo = 65;
  internal const byte PbuMetadata = 66;
  internal const byte PbuFiller = 67;

  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("apv1");

  internal readonly record struct FrameInfo(
    int ProfileIdc,
    int LevelIdc,
    int BandIdc,
    int Width,
    int Height,
    int ChromaFormatIdc,
    int BitDepth);

  internal static bool LooksLikeApvStream(ReadOnlySpan<byte> header) {
    if (header.Length < 16)
      return false;

    var auSize = BinaryPrimitives.ReadUInt32BigEndian(header);
    if (auSize is < MinAuSize or > _MAX_AU_SIZE)
      return false;

    if (BinaryPrimitives.ReadUInt32BigEndian(header[4..]) != SignatureApv1)
      return false;

    var pbuSize = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
    if (pbuSize < 4u || 8UL + pbuSize > auSize)
      return false;

    var pbuType = header[12];
    var reserved = header[15];
    return reserved == 0 && _IsKnownPbuType(pbuType);
  }

  internal static bool IsValidAccessUnitPayload(ReadOnlySpan<byte> payload) {
    if (payload.Length < MinAuSize)
      return false;
    if (BinaryPrimitives.ReadUInt32BigEndian(payload) != SignatureApv1)
      return false;

    var pbuSize = BinaryPrimitives.ReadUInt32BigEndian(payload[4..]);
    return pbuSize >= 4u && 8UL + pbuSize <= (ulong)payload.Length
      && payload[11] == 0
      && _IsKnownPbuType(payload[8]);
  }

  internal static ApvVideoContainer FromSpan(ReadOnlySpan<byte> data)
    => _Open(data.ToArray());

  internal static ApvVideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  internal static IEnumerable<CodedPacket> Split(ReadOnlyMemory<byte> data) {
    var pos = 0;
    long ordinal = 0;

    while (pos < data.Length) {
      if (data.Length - pos < 4)
        throw new InvalidDataException(
          $"APV access unit {ordinal} at byte {pos} is truncated inside its 4-byte au_size field.");

      var auSize = BinaryPrimitives.ReadUInt32BigEndian(data.Span[pos..]);
      pos += 4;

      if (auSize < MinAuSize || auSize > (uint)(data.Length - pos))
        throw new InvalidDataException(
          $"APV access unit {ordinal} at byte {pos - 4} declares au_size={auSize}, outside the remaining {data.Length - pos} bytes.");

      var auSpan = data.Span.Slice(pos, (int)auSize);
      if (BinaryPrimitives.ReadUInt32BigEndian(auSpan) != SignatureApv1)
        throw new InvalidDataException(
          $"APV access unit {ordinal} at byte {pos} does not begin with the 'aPv1' signature.");

      _ValidatePbus(auSpan, pos);

      yield return new(
        StreamIndex: 0,
        Data: data.Slice(pos, (int)auSize),
        PresentationTimestamp: ordinal,
        DecodeTimestamp: ordinal,
        IsKeyFrame: true);

      pos += (int)auSize;
      ++ordinal;
    }
  }

  internal static bool TryParseFrameInfo(ReadOnlySpan<byte> pbuBody, out FrameInfo info) {
    info = default;
    // IETF draft-lim-apv frame_info():
    // profile_idc(8), level_idc(8), band_idc(3)+reserved(5), frame_width(24), frame_height(24),
    // chroma_format_idc(4)+bit_depth_minus8(4), capture_time_distance(8), reserved_zero_8bits(8) = 12 bytes.
    if (pbuBody.Length < 12)
      return false;

    var profileIdc = pbuBody[0];
    var levelIdc = pbuBody[1];
    var bandIdc = (pbuBody[2] >> 5) & 0x07;
    if ((pbuBody[2] & 0x1F) != 0)
      return false;

    var width = (pbuBody[3] << 16) | (pbuBody[4] << 8) | pbuBody[5];
    var height = (pbuBody[6] << 16) | (pbuBody[7] << 8) | pbuBody[8];
    if (width is <= 0 or > 65_536 || height is <= 0 or > 65_536)
      return false;

    var chromaFormatIdc = (pbuBody[9] >> 4) & 0x0F;
    var bitDepth = 8 + (pbuBody[9] & 0x0F);
    if (pbuBody[11] != 0)
      return false;

    info = new(profileIdc, levelIdc, bandIdc, width, height, chromaFormatIdc, bitDepth);
    return true;
  }

  private static void _ValidatePbus(ReadOnlySpan<byte> auPayload, int auFileOffset) {
    var pos = 4; // skip "aPv1"
    while (pos < auPayload.Length) {
      if (auPayload.Length - pos < 8)
        throw new InvalidDataException($"APV PBU at byte {auFileOffset + pos} is truncated inside its size/header.");

      var pbuSize = BinaryPrimitives.ReadUInt32BigEndian(auPayload[pos..]);
      pos += 4;
      if (pbuSize < 4u || pbuSize > (uint)(auPayload.Length - pos))
        throw new InvalidDataException(
          $"APV PBU at byte {auFileOffset + pos - 4} declares pbu_size={pbuSize}, exceeding AU remainder {auPayload.Length - pos}.");

      var pbuType = auPayload[pos];
      var reserved = auPayload[pos + 3];
      if (reserved != 0 || !_IsKnownPbuType(pbuType))
        throw new InvalidDataException(
          $"APV PBU at byte {auFileOffset + pos} has invalid pbu_type={pbuType} or reserved={reserved}.");

      pos += (int)pbuSize;
    }
  }

  private static ApvVideoContainer _Open(ReadOnlyMemory<byte> data) {
    if (!LooksLikeApvStream(data.Span))
      throw new InvalidDataException("The stream does not begin with a valid Samsung APV access unit ('aPv1').");

    var auSize = BinaryPrimitives.ReadUInt32BigEndian(data.Span);
    if (4UL + auSize > (ulong)data.Length)
      throw new InvalidDataException(
        $"APV opening access unit declares {auSize} bytes, exceeding the {data.Length - 4} bytes available.");

    var auSpan = data.Span.Slice(4, (int)auSize);
    var width = 0;
    var height = 0;
    var bitDepth = 0;
    var profileIdc = 0;
    var levelIdc = 0;

    var pos = 4;
    while (pos + 8 <= auSpan.Length) {
      var pbuSize = BinaryPrimitives.ReadUInt32BigEndian(auSpan[pos..]);
      pos += 4;
      if (pbuSize < 4u || pbuSize > (uint)(auSpan.Length - pos))
        break;

      var pbuType = auSpan[pos];
      if (pbuType == PbuPrimaryFrame && pbuSize >= 16u && TryParseFrameInfo(auSpan.Slice(pos + 4, (int)pbuSize - 4), out var fi)) {
        width = fi.Width;
        height = fi.Height;
        bitDepth = fi.BitDepth;
        profileIdc = fi.ProfileIdc;
        levelIdc = fi.LevelIdc;
        break;
      }

      pos += (int)pbuSize;
    }

    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecId = "apv",
      Width = width,
      Height = height,
      BitsPerPixel = bitDepth > 0 ? bitDepth * 3 : 0,
    };

    var textEntries = new List<TextMetadataEntry>();
    if (profileIdc > 0) {
      textEntries.Add(new("profile_idc", profileIdc.ToString()));
      textEntries.Add(new("level_idc", levelIdc.ToString()));
      textEntries.Add(new("bit_depth", bitDepth.ToString()));
    }

    var metadata = new VideoMetadata {
      TextEntries = textEntries,
      Streams = [new(0, MediaStreamKind.Video, _CODEC)],
    };

    return new(data, stream, metadata);
  }

  private static bool _IsKnownPbuType(byte type)
    => type is PbuPrimaryFrame or PbuNonPrimaryFrame or PbuPreviewFrame or PbuDepthFrame
      or PbuAlphaFrame or PbuAccessUnitInfo or PbuMetadata or PbuFiller;
}
