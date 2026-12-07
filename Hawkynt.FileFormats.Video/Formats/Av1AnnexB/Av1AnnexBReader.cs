using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Av1AnnexB;

/// <summary>Parses AV1 Annex B LEB128-delimited temporal/frame units and converts OBUs to/from low-overhead framing.</summary>
internal static class Av1AnnexBReader {

  internal const int ObuSequenceHeader = 1;
  internal const int ObuTemporalDelimiter = 2;
  internal const int ObuFrameHeader = 3;
  internal const int ObuTileGroup = 4;
  internal const int ObuMetadata = 5;
  internal const int ObuFrame = 6;
  internal const int ObuRedundantFrameHeader = 7;
  internal const int ObuTileList = 8;
  internal const int ObuPadding = 15;

  private const uint _MAX_UNIT_SIZE = 128u * 1024u * 1024u;
  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("av01");

  internal static bool LooksLikeAnnexB(ReadOnlySpan<byte> header) {
    if (header.Length < 4)
      return false;

    // Explicitly reject low-overhead OBU streams (0x12 0x00) owned by Av1VideoContainer.
    if (header[0] == 0x12 && header[1] == 0x00)
      return false;

    var pos = 0;
    if (!TryReadLeb128(header, ref pos, out var tuSize) || tuSize is 0 or > _MAX_UNIT_SIZE)
      return false;

    var tuStart = pos;
    if (!TryReadLeb128(header, ref pos, out var fuSize) || fuSize == 0 || (ulong)(pos - tuStart) + fuSize > tuSize)
      return false;

    var fuStart = pos;
    if (!TryReadLeb128(header, ref pos, out var obuLength) || obuLength == 0 || (ulong)(pos - fuStart) + obuLength > fuSize)
      return false;

    if (pos >= header.Length)
      return false;

    var obuHeader = header[pos];
    // forbidden_bit (bit 7) == 0, reserved_1bit (bit 0) == 0, obu_has_size_field (bit 1) == 0 in Annex B.
    if ((obuHeader & 0x83) != 0)
      return false;

    var obuType = (obuHeader >> 3) & 0x0F;
    var hasExt = (obuHeader & 0x04) != 0;
    var minHdrLen = hasExt ? 2u : 1u;
    if (obuLength < minHdrLen)
      return false;

    if (hasExt) {
      if (pos + 1 >= header.Length || (header[pos + 1] & 0x07) != 0)
        return false;
    }

    // First OBU of an Annex B temporal unit must be a Temporal Delimiter (type 2, empty payload)
    // or a Sequence Header (type 1, payload >= 4 bytes).
    if (obuType == ObuTemporalDelimiter) {
      if (obuLength != minHdrLen)
        return false;

      // If another OBU fits inside the probe window, verify its header too.
      var nextPos = pos + (int)obuLength;
      if (nextPos < header.Length && (ulong)(nextPos - fuStart) < fuSize) {
        if (!TryReadLeb128(header, ref nextPos, out var nextObuLen) || nextObuLen == 0)
          return false;
        if (nextPos < header.Length && (header[nextPos] & 0x83) != 0)
          return false;
      }

      return true;
    }

    if (obuType == ObuSequenceHeader)
      return obuLength >= minHdrLen + 4;

    return false;
  }

  internal static Av1AnnexBContainer FromSpan(ReadOnlySpan<byte> data)
    => _Open(data.ToArray());

  internal static Av1AnnexBContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  internal static IEnumerable<CodedPacket> Split(ReadOnlyMemory<byte> data) {
    var pos = 0;
    long ordinal = 0;

    while (pos < data.Length) {
      var tuStartPos = pos;
      if (!TryReadLeb128(data.Span, ref pos, out var tuSize) || tuSize == 0)
        throw new InvalidDataException($"Invalid AV1 Annex B temporal_unit_size at byte {tuStartPos}.");

      if (tuSize > (uint)(data.Length - pos))
        throw new InvalidDataException(
          $"AV1 Annex B temporal unit at byte {tuStartPos} declares {tuSize} bytes, exceeding remaining {data.Length - pos} bytes.");

      var tuEnd = pos + (int)tuSize;
      var lowOverhead = _ConvertTemporalUnitToLowOverhead(data.Span[pos..tuEnd], tuStartPos, out var hasSequenceHeader);

      yield return new(
        StreamIndex: 0,
        Data: lowOverhead,
        PresentationTimestamp: null,
        DecodeTimestamp: ordinal++,
        IsKeyFrame: hasSequenceHeader);

      pos = tuEnd;
    }
  }

  internal static bool TryReadLeb128(ReadOnlySpan<byte> data, ref int position, out uint value) {
    value = 0;
    var cursor = position;
    for (var i = 0; i < 8; ++i) {
      if (cursor >= data.Length)
        return false;

      var b = data[cursor++];
      var chunk = (ulong)(b & 0x7F) << (i * 7);
      if (chunk > uint.MaxValue || (ulong)value + chunk > uint.MaxValue)
        return false;

      value |= (uint)chunk;
      if ((b & 0x80) == 0) {
        position = cursor;
        return true;
      }
    }

    return false;
  }

  internal static int WriteLeb128(Span<byte> destination, uint value) {
    var written = 0;
    do {
      var b = (byte)(value & 0x7F);
      value >>= 7;
      if (value != 0)
        b |= 0x80;
      destination[written++] = b;
    } while (value != 0);

    return written;
  }

  private static byte[] _ConvertTemporalUnitToLowOverhead(ReadOnlySpan<byte> tuSpan, int fileOffset, out bool hasSequenceHeader) {
    hasSequenceHeader = false;
    using var ms = new MemoryStream(tuSpan.Length + 16);
    Span<byte> lebBuf = stackalloc byte[8];

    var pos = 0;
    while (pos < tuSpan.Length) {
      var fuHeaderPos = pos;
      if (!TryReadLeb128(tuSpan, ref pos, out var fuSize) || fuSize == 0)
        throw new InvalidDataException($"Invalid AV1 Annex B frame_unit_size at byte {fileOffset + fuHeaderPos}.");

      if (fuSize > (uint)(tuSpan.Length - pos))
        throw new InvalidDataException(
          $"AV1 Annex B frame unit at byte {fileOffset + fuHeaderPos} declares {fuSize} bytes, exceeding temporal unit remainder {tuSpan.Length - pos}.");

      var fuEnd = pos + (int)fuSize;
      while (pos < fuEnd) {
        var obuHeaderPos = pos;
        if (!TryReadLeb128(tuSpan, ref pos, out var obuLength) || obuLength == 0)
          throw new InvalidDataException($"Invalid AV1 Annex B obu_length at byte {fileOffset + obuHeaderPos}.");

        if (obuLength > (uint)(fuEnd - pos))
          throw new InvalidDataException(
            $"AV1 Annex B OBU at byte {fileOffset + obuHeaderPos} declares {obuLength} bytes, exceeding frame unit remainder {fuEnd - pos}.");

        var obuSpan = tuSpan.Slice(pos, (int)obuLength);
        var hdr = obuSpan[0];
        if ((hdr & 0x81) != 0)
          throw new InvalidDataException($"AV1 Annex B OBU at byte {fileOffset + pos} has invalid forbidden/reserved bits.");

        var obuType = (hdr >> 3) & 0x0F;
        if (obuType == ObuSequenceHeader)
          hasSequenceHeader = true;

        var hasExt = (hdr & 0x04) != 0;
        var hasSize = (hdr & 0x02) != 0;
        var hdrLen = hasExt ? 2 : 1;
        if (obuSpan.Length < hdrLen)
          throw new InvalidDataException($"AV1 Annex B OBU at byte {fileOffset + pos} is truncated inside its header.");

        if (hasSize) {
          // Already carries obu_size — copy verbatim.
          ms.Write(obuSpan);
        } else {
          // Re-frame to canonical low-overhead OBU by setting obu_has_size_field and emitting LEB128 payload size.
          ms.WriteByte((byte)(hdr | 0x02));
          if (hasExt)
            ms.WriteByte(obuSpan[1]);
          var payloadLen = (uint)(obuSpan.Length - hdrLen);
          var lebLen = WriteLeb128(lebBuf, payloadLen);
          ms.Write(lebBuf[..lebLen]);
          if (payloadLen > 0)
            ms.Write(obuSpan[hdrLen..]);
        }

        pos += (int)obuLength;
      }
    }

    return ms.ToArray();
  }

  private static Av1AnnexBContainer _Open(ReadOnlyMemory<byte> data) {
    if (!LooksLikeAnnexB(data.Span))
      throw new InvalidDataException("The stream does not begin with a valid AV1 Annex B length-delimited temporal unit.");

    var width = 0;
    var height = 0;
    var profile = -1;

    // Inspect the first temporal unit for an OBU_SEQUENCE_HEADER to extract dimensions and profile.
    var pos = 0;
    if (TryReadLeb128(data.Span, ref pos, out var tuSize) && tuSize > 0 && tuSize <= (uint)(data.Length - pos)) {
      var tuSpan = data.Span.Slice(pos, (int)tuSize);
      var tuPos = 0;
      while (tuPos < tuSpan.Length && width == 0) {
        if (!TryReadLeb128(tuSpan, ref tuPos, out var fuSize) || fuSize == 0 || fuSize > (uint)(tuSpan.Length - tuPos))
          break;
        var fuEnd = tuPos + (int)fuSize;
        while (tuPos < fuEnd && width == 0) {
          if (!TryReadLeb128(tuSpan, ref tuPos, out var obuLen) || obuLen == 0 || obuLen > (uint)(fuEnd - tuPos))
            break;
          var obu = tuSpan.Slice(tuPos, (int)obuLen);
          var hdr = obu[0];
          var obuType = (hdr >> 3) & 0x0F;
          var hdrLen = (hdr & 0x04) != 0 ? 2 : 1;
          if (obuType == ObuSequenceHeader && obu.Length > hdrLen)
            _TryParseSequenceHeader(obu[hdrLen..], out width, out height, out profile);
          tuPos += (int)obuLen;
        }
      }
    }

    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecId = "av1",
      Width = width,
      Height = height,
    };

    var textEntries = new List<TextMetadataEntry> { new("framing", "annex-b") };
    if (profile >= 0)
      textEntries.Add(new("profile", profile.ToString()));

    var metadata = new VideoMetadata {
      TextEntries = textEntries,
      Streams = [new(0, MediaStreamKind.Video, _CODEC)],
    };

    return new(data, stream, metadata);
  }

  private static bool _TryParseSequenceHeader(ReadOnlySpan<byte> payload, out int width, out int height, out int profile) {
    width = 0;
    height = 0;
    profile = -1;

    var bits = new BitCursor(payload);
    if (!bits.TryRead(3, out profile)
        || !bits.TryRead(1, out _) // still_picture
        || !bits.TryRead(1, out var reducedStill))
      return false;

    if (reducedStill == 1) {
      if (!bits.TrySkip(5)) // seq_level_idx[0]
        return false;
    } else {
      var decoderModelPresent = 0;
      var bufferDelayLen = 0;
      if (!bits.TryRead(1, out var timingPresent))
        return false;

      if (timingPresent == 1) {
        if (!bits.TrySkip(64) || !bits.TryRead(1, out var equalInterval))
          return false;
        if (equalInterval == 1 && !bits.TrySkipUvlc())
          return false;

        if (!bits.TryRead(1, out decoderModelPresent))
          return false;
        if (decoderModelPresent == 1) {
          if (!bits.TryRead(5, out var bufDelayMinus1) || !bits.TrySkip(32 + 5 + 5))
            return false;
          bufferDelayLen = bufDelayMinus1 + 1;
        }
      }

      if (!bits.TryRead(1, out var initialDelayPresent)
          || !bits.TryRead(5, out var opCountMinus1))
        return false;

      for (var i = 0; i <= opCountMinus1; ++i) {
        if (!bits.TrySkip(12) || !bits.TryRead(5, out var levelIdx))
          return false;
        if (levelIdx > 7 && !bits.TrySkip(1))
          return false;
        if (decoderModelPresent == 1) {
          if (!bits.TryRead(1, out var dmForOp))
            return false;
          if (dmForOp == 1 && !bits.TrySkip(bufferDelayLen * 2 + 1))
            return false;
        }

        if (initialDelayPresent == 1) {
          if (!bits.TryRead(1, out var idForOp))
            return false;
          if (idForOp == 1 && !bits.TrySkip(4))
            return false;
        }
      }
    }

    if (!bits.TryRead(4, out var widthBitsMinus1)
        || !bits.TryRead(4, out var heightBitsMinus1)
        || !bits.TryRead(widthBitsMinus1 + 1, out var maxWidthMinus1)
        || !bits.TryRead(heightBitsMinus1 + 1, out var maxHeightMinus1))
      return false;

    width = maxWidthMinus1 + 1;
    height = maxHeightMinus1 + 1;
    return width > 0 && height > 0;
  }

  private ref struct BitCursor(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _bitOffset;

    public bool TryRead(int count, out int value) {
      value = 0;
      if (this._bitOffset + count > this._data.Length * 8)
        return false;

      for (var i = 0; i < count; ++i) {
        var byteIdx = this._bitOffset >> 3;
        var bitIdx = 7 - (this._bitOffset & 7);
        value = (value << 1) | ((this._data[byteIdx] >> bitIdx) & 1);
        ++this._bitOffset;
      }

      return true;
    }

    public bool TrySkip(int count) {
      if (this._bitOffset + count > this._data.Length * 8)
        return false;
      this._bitOffset += count;
      return true;
    }

    public bool TrySkipUvlc() {
      var leadingZeros = 0;
      while (true) {
        if (!this.TryRead(1, out var bit))
          return false;
        if (bit == 1)
          break;
        if (++leadingZeros >= 32)
          return true;
      }

      return this.TrySkip(leadingZeros);
    }
  }
}
