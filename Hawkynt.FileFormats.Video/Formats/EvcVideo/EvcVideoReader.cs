using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.EvcVideo;

/// <summary>Parsed core fields from an MPEG-5 EVC (ISO/IEC 23094-1) Sequence Parameter Set NAL unit.</summary>
internal readonly record struct EvcSequenceParameterSet(
  int SpsId,
  byte ProfileIdc,
  byte LevelIdc,
  int ChromaFormatIdc,
  int Width,
  int Height,
  int BitDepthLuma,
  int BitDepthChroma,
  byte[] RawSpsNal);

/// <summary>Parses and splits MPEG-5 EVC (ISO/IEC 23094-1) Annex B length-prefixed NAL unit streams into access units.</summary>
/// <remarks>
/// Framing and SPS parsing cross-checked against ISO/IEC 23094-1 and FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/evcdec.c</c>, <c>libavcodec/evc.h</c>, and <c>libavcodec/evc_ps.c</c>.
/// </remarks>
public static class EvcVideoReader {

  internal const int NalLengthPrefixSize = 4;
  internal const int NalHeaderSize = 2;

  internal const int NalNonIdr = 0;
  internal const int NalIdr = 1;
  internal const int NalSps = 24;
  internal const int NalPps = 25;
  internal const int NalAps = 26;
  internal const int NalFillerData = 27;
  internal const int NalSei = 28;

  private const int _MAX_EVC_WIDTH = 16888;
  private const int _MAX_EVC_HEIGHT = 16888;

  internal static bool LooksLikeByteStream(ReadOnlySpan<byte> data) {
    var pos = 0;
    var gotSps = false;
    var gotPps = false;
    var gotIdr = false;
    var gotNonIdr = 0;

    while (pos + NalLengthPrefixSize < data.Length) {
      var naluSize = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
      if (naluSize < NalHeaderSize || naluSize > int.MaxValue)
        return false;

      var remaining = data.Length - (pos + NalLengthPrefixSize);
      if (naluSize > (uint)remaining) {
        // Inside a truncated header probe window, stop cleanly once we have already seen SPS+PPS+slice.
        if (gotSps && gotPps && (gotIdr || gotNonIdr > 0))
          break;
        return false;
      }

      var nal = data.Slice(pos + NalLengthPrefixSize, (int)naluSize);
      if (!_TryParseNalHeader(nal, out var nalType))
        return false;

      if (nalType == NalSps) {
        if (!TryParseSps(nal, out _))
          return false;
        gotSps = true;
      } else if (nalType == NalPps)
        gotPps = true;
      else if (nalType == NalIdr)
        gotIdr = true;
      else if (nalType == NalNonIdr)
        ++gotNonIdr;

      pos += NalLengthPrefixSize + (int)naluSize;
    }

    return gotSps && gotPps && (gotIdr || gotNonIdr > 0);
  }

  public static EvcVideoContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static EvcVideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  private static EvcVideoContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < NalLengthPrefixSize + NalHeaderSize)
      throw new InvalidDataException("Data is too short to be an MPEG-5 EVC Annex B stream.");

    var pos = 0;
    EvcSequenceParameterSet? firstSps = null;
    var sawAnyNal = false;

    while (pos < span.Length) {
      if (span.Length - pos < NalLengthPrefixSize)
        throw new InvalidDataException($"Truncated 4-byte EVC NAL length prefix at offset {pos}.");

      var naluSize = BinaryPrimitives.ReadUInt32BigEndian(span[pos..]);
      if (naluSize < NalHeaderSize || naluSize > (uint)(span.Length - pos - NalLengthPrefixSize))
        throw new InvalidDataException($"Invalid or truncated EVC NAL unit length ({naluSize}) at offset {pos}.");

      var nal = span.Slice(pos + NalLengthPrefixSize, (int)naluSize);
      if (!_TryParseNalHeader(nal, out var nalType))
        throw new InvalidDataException($"Invalid 2-byte EVC NAL unit header at offset {pos + NalLengthPrefixSize}.");

      sawAnyNal = true;
      if (nalType == NalSps && firstSps == null) {
        if (!TryParseSps(nal, out var parsed))
          throw new InvalidDataException($"Malformed EVC SPS NAL unit at offset {pos + NalLengthPrefixSize}.");
        firstSps = parsed;
      }

      pos += NalLengthPrefixSize + (int)naluSize;
    }

    if (!sawAnyNal || firstSps is not { } sps)
      throw new InvalidDataException("MPEG-5 EVC stream does not contain a valid Sequence Parameter Set (SPS) NAL unit.");

    return new(data, sps);
  }

  /// <summary>Merges length-prefixed EVC NAL units into one access-unit packet per coded picture, matching FFmpeg <c>evc_frame_merge</c>.</summary>
  internal static IEnumerable<CodedPacket> Split(ReadOnlyMemory<byte> data) {
    var auStart = 0;
    var pendingNonVclStart = -1;
    var sawSlice = false;
    var isKeyFrame = false;
    var ordinal = 0L;

    foreach (var (offset, totalLen, nalType) in _EnumerateNalUnits(data)) {
      var isVcl = nalType is NalNonIdr or NalIdr;
      if (isVcl) {
        if (sawSlice) {
          var boundary = pendingNonVclStart >= 0 ? pendingNonVclStart : offset;
          yield return new(0, data[auStart..boundary], PresentationTimestamp: null, DecodeTimestamp: ordinal, IsKeyFrame: isKeyFrame);
          ++ordinal;
          auStart = boundary;
          isKeyFrame = nalType == NalIdr;
        } else
          isKeyFrame |= nalType == NalIdr;

        sawSlice = true;
        pendingNonVclStart = -1;
      } else if (sawSlice && pendingNonVclStart < 0 && nalType is NalSps or NalPps or NalAps or NalSei)
        pendingNonVclStart = offset;
    }

    if (sawSlice)
      yield return new(0, data[auStart..], PresentationTimestamp: null, DecodeTimestamp: ordinal, IsKeyFrame: isKeyFrame);
  }

  private static IEnumerable<(int Offset, int TotalLength, int NalType)> _EnumerateNalUnits(ReadOnlyMemory<byte> data) {
    var pos = 0;
    while (pos + NalLengthPrefixSize <= data.Length) {
      if (!_TryReadNalSpanInfo(data, pos, out var totalLen, out var nalType))
        yield break;

      yield return (pos, totalLen, nalType);
      pos += totalLen;
    }
  }

  private static bool _TryReadNalSpanInfo(ReadOnlyMemory<byte> data, int pos, out int totalLen, out int nalType) {
    totalLen = 0;
    nalType = -1;

    var span = data.Span;
    var naluSize = BinaryPrimitives.ReadUInt32BigEndian(span[pos..]);
    if (naluSize < NalHeaderSize || naluSize > (uint)(span.Length - pos - NalLengthPrefixSize))
      return false;

    if (!_TryParseNalHeader(span.Slice(pos + NalLengthPrefixSize, NalHeaderSize), out nalType))
      return false;

    totalLen = NalLengthPrefixSize + (int)naluSize;
    return true;
  }

  /// <summary>Parses a 2-byte ISO/IEC 23094-1 Table 4 EVC NAL unit header.</summary>
  internal static bool _TryParseNalHeader(ReadOnlySpan<byte> nal, out int nalType) {
    nalType = -1;
    if (nal.Length < NalHeaderSize)
      return false;

    var b0 = nal[0];
    var b1 = nal[1];
    // forbidden_zero_bit (bit 7 of b0) must be 0; nuh_reserved_zero_5bits (bits 5..1 of b1) and nuh_extension_flag (bit 0 of b1) must be 0.
    if ((b0 & 0x80) != 0 || (b1 & 0x3F) != 0)
      return false;

    var typePlus1 = (b0 >> 1) & 0x3F;
    if (typePlus1 == 0)
      return false;

    nalType = typePlus1 - 1;
    return true;
  }

  /// <summary>Parses core geometry and profile fields from an EVC SPS NAL unit (ISO/IEC 23094-1 7.3.2.1).</summary>
  internal static bool TryParseSps(ReadOnlySpan<byte> nal, out EvcSequenceParameterSet sps) {
    sps = default;
    if (!_TryParseNalHeader(nal, out var nalType) || nalType != NalSps || nal.Length < NalHeaderSize + 11)
      return false;

    var rbsp = _RemoveEmulationPreventionBytes(nal[NalHeaderSize..]);
    var reader = new _BitReader(rbsp);

    if (!reader.TryReadUe(out var spsId) || spsId >= 16)
      return false;
    if (!reader.TryReadBits(8, out var profileIdc) || profileIdc > 1)
      return false;
    if (!reader.TryReadBits(8, out var levelIdc))
      return false;
    if (!reader.TrySkip(64)) // toolset_idc_h (32) + toolset_idc_l (32)
      return false;
    if (!reader.TryReadUe(out var chromaFormatIdc) || chromaFormatIdc > 3)
      return false;
    if (!reader.TryReadUe(out var width) || width == 0 || width > _MAX_EVC_WIDTH)
      return false;
    if (!reader.TryReadUe(out var height) || height == 0 || height > _MAX_EVC_HEIGHT)
      return false;
    if (!reader.TryReadUe(out var bitDepthLumaMinus8) || bitDepthLumaMinus8 > 8)
      return false;
    if (!reader.TryReadUe(out var bitDepthChromaMinus8) || bitDepthChromaMinus8 > 8)
      return false;

    sps = new(
      SpsId: (int)spsId,
      ProfileIdc: (byte)profileIdc,
      LevelIdc: (byte)levelIdc,
      ChromaFormatIdc: (int)chromaFormatIdc,
      Width: (int)width,
      Height: (int)height,
      BitDepthLuma: 8 + (int)bitDepthLumaMinus8,
      BitDepthChroma: 8 + (int)bitDepthChromaMinus8,
      RawSpsNal: nal.ToArray());
    return true;
  }

  private static byte[] _RemoveEmulationPreventionBytes(ReadOnlySpan<byte> ebsp) {
    var rbsp = new byte[ebsp.Length];
    var dst = 0;
    var zeros = 0;
    for (var i = 0; i < ebsp.Length; ++i) {
      var b = ebsp[i];
      if (zeros == 2 && b == 0x03) {
        zeros = 0;
        continue;
      }

      rbsp[dst++] = b;
      zeros = b == 0 ? zeros + 1 : 0;
    }

    return dst == rbsp.Length ? rbsp : rbsp[..dst];
  }

  private ref struct _BitReader(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _bitPos = 0;

    public bool TrySkip(int count) {
      if (count < 0 || this._bitPos + count > this._data.Length * 8)
        return false;
      this._bitPos += count;
      return true;
    }

    public bool TryReadBits(int count, out uint value) {
      value = 0;
      if (count < 0 || count > 32 || this._bitPos + count > this._data.Length * 8)
        return false;

      for (var i = 0; i < count; ++i) {
        var b = (this._data[this._bitPos >> 3] >> (7 - (this._bitPos & 7))) & 1;
        value = (value << 1) | (uint)b;
        ++this._bitPos;
      }

      return true;
    }

    public bool TryReadUe(out uint value) {
      value = 0;
      var leadingZeros = 0;
      while (true) {
        if (!this.TryReadBits(1, out var bit))
          return false;
        if (bit == 1)
          break;
        if (++leadingZeros > 31)
          return false;
      }

      if (leadingZeros == 0)
        return true;

      if (!this.TryReadBits(leadingZeros, out var suffix))
        return false;

      value = ((1u << leadingZeros) - 1u) + suffix;
      return true;
    }
  }
}
