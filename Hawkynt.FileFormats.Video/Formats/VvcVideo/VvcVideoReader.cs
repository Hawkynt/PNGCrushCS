using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.VvcVideo;

/// <summary>Parses ITU-T H.266/VVC Annex B NAL units, SPS geometry/bit depth and access-unit boundaries.</summary>
internal static class VvcVideoReader {

  // ITU-T H.266 Table 5 NAL unit type codes.
  internal const int NalTrail = 0;
  internal const int NalStsa = 1;
  internal const int NalRadl = 2;
  internal const int NalRasl = 3;
  internal const int NalIdrWRadl = 7;
  internal const int NalIdrNLp = 8;
  internal const int NalCra = 9;
  internal const int NalGdr = 10;
  internal const int NalOpi = 12;
  internal const int NalDci = 13;
  internal const int NalVps = 14;
  internal const int NalSps = 15;
  internal const int NalPps = 16;
  internal const int NalPrefixAps = 17;
  internal const int NalSuffixAps = 18;
  internal const int NalPh = 19;
  internal const int NalAud = 20;
  internal const int NalEos = 21;
  internal const int NalEob = 22;
  internal const int NalPrefixSei = 23;
  internal const int NalSuffixSei = 24;
  internal const int NalFd = 25;

  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("vvc1");

  internal readonly record struct SpsInfo(int Width, int Height, int BitDepth, int ChromaFormatIdc, int MaxWidth = 0, int MaxHeight = 0);

  internal static bool LooksLikeByteStream(ReadOnlySpan<byte> data) {
    if (!_TryReadLeadingStartCode(data, out var hdrOffset))
      return false;

    if (hdrOffset + 2 > data.Length)
      return false;

    var b0 = data[hdrOffset];
    var b1 = data[hdrOffset + 1];

    // VVC 2-byte NAL header: forbidden_zero_bit(1)=0, nuh_reserved_zero_bit(1)=0, nuh_layer_id(6)=0..55.
    // Requiring b0 == 0x00 at offset 0 cleanly separates VVC from H.265 (b0 >= 0x26 for entry NALs)
    // and H.264 (b0 >= 0x09 for AUD / 0x67 for SPS / 0x65 for IDR).
    if (b0 != 0x00)
      return false;

    var temporalIdPlus1 = b1 & 0x07;
    if (temporalIdPlus1 == 0)
      return false;

    var nalType = (b1 >> 3) & 0x1F;
    return _IsEntryNalUnit(nalType);
  }

  internal static bool IsValidPacketStart(ReadOnlySpan<byte> data) {
    if (!_TryReadLeadingStartCode(data, out var hdrOffset) || hdrOffset + 2 > data.Length)
      return false;

    var b0 = data[hdrOffset];
    var b1 = data[hdrOffset + 1];
    return (b0 & 0xC0) == 0 && (b0 & 0x3F) <= 55 && (b1 & 0x07) != 0;
  }

  internal static VvcVideoContainer FromSpan(ReadOnlySpan<byte> data)
    => _Open(data.ToArray());

  internal static VvcVideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  /// <summary>Cuts the stream into access units: every layer's picture of one time instant.</summary>
  /// <remarks>
  /// Picture units are found as FFmpeg's <c>vvc_parser.c</c> finds frame ends: a picture header, or a
  /// slice whose <c>sh_picture_header_in_slice_header_flag</c> is set, opens a picture, and the
  /// parameter-set, AUD, prefix SEI and similar NAL units that come before it belong to it. Those
  /// picture units are then gathered into access units by ITU-T H.266 clause 7.4.2.4.4: a picture unit
  /// whose <c>nuh_layer_id</c> is not above the one before it begins a new access unit. On a stream of
  /// one layer that is one packet per picture, as ffprobe reports. On a multi-layer stream FFmpeg's
  /// parser hands each base-layer picture out together with the previous instant's enhancement-layer
  /// pictures instead; this reader keeps each instant's layers together.
  /// </remarks>
  internal static IEnumerable<CodedPacket> Split(ReadOnlyMemory<byte> data) {
    var auStart = -1;
    var auLayer = -1;
    var isKeyFrame = false;
    long ordinal = 0;

    foreach (var (start, layer, key) in _PictureUnits(data)) {
      if (auStart >= 0 && layer <= auLayer) {
        yield return new(
          StreamIndex: 0,
          Data: data[auStart..start],
          PresentationTimestamp: null,
          DecodeTimestamp: ordinal++,
          IsKeyFrame: isKeyFrame);
        auStart = -1;
      }

      if (auStart < 0) {
        auStart = start;
        isKeyFrame = key;
      }

      auLayer = layer;
    }

    if (auStart >= 0)
      yield return new(
        StreamIndex: 0,
        Data: data[auStart..],
        PresentationTimestamp: null,
        DecodeTimestamp: ordinal,
        IsKeyFrame: isKeyFrame);
  }

  /// <summary>Where each picture unit starts, the layer of its pictures, and whether it is IRAP or GDR.</summary>
  private static IEnumerable<(int Start, int Layer, bool IsKeyFrame)> _PictureUnits(ReadOnlyMemory<byte> data) {
    var pos = 0;
    var puStart = -1;
    var sawVcl = false;
    var layer = 0;
    var isKeyFrame = false;

    while (_TryFindNextStartCode(data.Span, pos, out var scPos, out var scLen)) {
      var hdrPos = scPos + scLen;
      if (hdrPos + 2 > data.Length)
        break;

      var b0 = data.Span[hdrPos];
      var b1 = data.Span[hdrPos + 1];
      var nalType = (b1 >> 3) & 0x1F;
      var payloadStart = hdrPos + 2;

      if (puStart < 0)
        puStart = scPos;

      if (sawVcl) {
        var startsNewPicture = _IsAuPrefixNal(nalType)
          || (_IsVclNal(nalType) && payloadStart < data.Length && (data.Span[payloadStart] & 0x80) != 0);
        if (startsNewPicture) {
          yield return (puStart, layer, isKeyFrame);
          puStart = scPos;
          sawVcl = false;
          isKeyFrame = false;
        }
      }

      if (_IsVclNal(nalType)) {
        sawVcl = true;
        layer = b0 & 0x3F;
        if (_IsIrapOrGdr(nalType))
          isKeyFrame = true;
      }

      pos = payloadStart;
    }

    if (puStart >= 0 && puStart < data.Length)
      yield return (puStart, layer, isKeyFrame);
  }

  /// <summary>Parses width, height and bit depth from a VVC SPS NAL unit payload (after the 2-byte NAL header).</summary>
  internal static bool TryParseSps(ReadOnlySpan<byte> nalPayload, out SpsInfo info) {
    info = default;
    var rbsp = _RemoveEmulationPrevention(nalPayload);
    if (rbsp.Length < 4)
      return false;

    var bits = new BitCursor(rbsp);
    if (!bits.TrySkip(4 + 4) // sps_seq_parameter_set_id, sps_video_parameter_set_id
        || !bits.TryRead(3, out var maxSublayersMinus1)
        || !bits.TryRead(2, out var chromaFormatIdc)
        || !bits.TryRead(2, out var log2CtuSizeMinus5)
        || !bits.TryRead(1, out var ptlDpbHrdPresent))
      return false;

    if (ptlDpbHrdPresent == 1 && !_TrySkipProfileTierLevel(ref bits, maxSublayersMinus1))
      return false;

    if (!bits.TrySkip(1) // sps_gdr_enabled_flag
        || !bits.TryRead(1, out var refPicResampling))
      return false;

    if (refPicResampling == 1 && !bits.TrySkip(1)) // sps_res_change_in_clvs_allowed_flag
      return false;

    if (!bits.TryReadUe(out var maxWidth)
        || !bits.TryReadUe(out var maxHeight)
        || maxWidth is <= 0 or > 32_768
        || maxHeight is <= 0 or > 32_768)
      return false;

    var width = maxWidth;
    var height = maxHeight;

    if (!bits.TryRead(1, out var conformanceWindow))
      return false;

    int left = 0, right = 0, top = 0, bottom = 0;
    if (conformanceWindow == 1) {
      if (!bits.TryReadUe(out left)
          || !bits.TryReadUe(out right)
          || !bits.TryReadUe(out top)
          || !bits.TryReadUe(out bottom))
        return false;

      var subWidthC = chromaFormatIdc is 1 or 2 ? 2 : 1;
      var subHeightC = chromaFormatIdc == 1 ? 2 : 1;
      var croppedW = width - subWidthC * (left + right);
      var croppedH = height - subHeightC * (top + bottom);
      if (croppedW > 0 && croppedH > 0) {
        width = croppedW;
        height = croppedH;
      }
    }

    var bitDepth = 8;
    if (bits.TryRead(1, out var subpicInfoPresent)
        && (subpicInfoPresent == 0 || _TrySkipSubpictureInfo(ref bits, maxWidth, maxHeight, log2CtuSizeMinus5 + 5)))
      if (bits.TryReadUe(out var bitDepthMinus8) && bitDepthMinus8 is >= 0 and <= 8)
        bitDepth = 8 + bitDepthMinus8;

    info = new(width, height, bitDepth, chromaFormatIdc, maxWidth, maxHeight);
    return true;
  }

  private static VvcVideoContainer _Open(ReadOnlyMemory<byte> data) {
    if (!LooksLikeByteStream(data.Span))
      throw new InvalidDataException("The stream does not begin with a valid ITU-T H.266/VVC Annex B NAL unit.");

    var width = 0;
    var height = 0;
    var bitDepth = 0;
    var pos = 0;
    var span = data.Span;
    SpsInfo? firstSps = null;
    var pictureSizes = new Dictionary<int, (int Width, int Height)>();

    // The size is the first picture's: its PPS states it, which under reference picture resampling
    // may be smaller than the SPS maximum. That is the size ffprobe reports.
    while (_TryFindNextStartCode(span, pos, out var scPos, out var scLen)) {
      var hdrPos = scPos + scLen;
      if (hdrPos + 2 > span.Length)
        break;

      var nalType = (span[hdrPos + 1] >> 3) & 0x1F;
      var payloadStart = hdrPos + 2;
      var nextSc = _TryFindNextStartCode(span, payloadStart, out var nextPos, out _) ? nextPos : span.Length;
      var payload = span[payloadStart..nextSc];

      if (nalType == NalSps && firstSps == null && TryParseSps(payload, out var sps)) {
        firstSps = sps;
        width = sps.Width;
        height = sps.Height;
        bitDepth = sps.BitDepth;
      } else if (nalType == NalPps && firstSps is { } active && _TryParsePpsSize(payload, active, out var ppsId, out var size)) {
        pictureSizes[ppsId] = size;
      } else if (nalType == NalPh || _IsVclNal(nalType)) {
        if (_TryReadPicturePpsId(payload, nalType == NalPh, out var usedPps) && pictureSizes.TryGetValue(usedPps, out var picture))
          (width, height) = picture;
        break;
      }

      pos = payloadStart;
    }

    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecId = "vvc",
      Width = width,
      Height = height,
      BitsPerPixel = bitDepth > 0 ? bitDepth * 3 : 0,
    };

    var textEntries = new List<TextMetadataEntry>();
    if (bitDepth > 0)
      textEntries.Add(new("bit_depth", bitDepth.ToString()));

    var metadata = new VideoMetadata {
      TextEntries = textEntries,
      Streams = [new(0, MediaStreamKind.Video, _CODEC)],
    };

    return new(data, stream, metadata);
  }

  /// <summary>The picture size a PPS states (ITU-T H.266 clause 7.3.2.5), cropped by its conformance window.</summary>
  private static bool _TryParsePpsSize(ReadOnlySpan<byte> nalPayload, SpsInfo sps, out int ppsId, out (int Width, int Height) size) {
    size = default;
    var bits = new BitCursor(_RemoveEmulationPrevention(nalPayload));
    if (!bits.TryRead(6, out ppsId)
        || !bits.TrySkip(4 + 1) // pps_seq_parameter_set_id, pps_mixed_nalu_types_in_pic_flag
        || !bits.TryReadUe(out var picWidth)
        || !bits.TryReadUe(out var picHeight)
        || !bits.TryRead(1, out var conformanceWindow)
        || picWidth is <= 0 or > 32_768 || picHeight is <= 0 or > 32_768)
      return false;

    if (conformanceWindow == 0) {
      // Without a window of its own, a picture of the SPS maximum size takes the SPS window.
      size = picWidth == sps.MaxWidth && picHeight == sps.MaxHeight ? (sps.Width, sps.Height) : (picWidth, picHeight);
      return true;
    }

    if (!bits.TryReadUe(out var left) || !bits.TryReadUe(out var right)
        || !bits.TryReadUe(out var top) || !bits.TryReadUe(out var bottom))
      return false;

    var subWidthC = sps.ChromaFormatIdc is 1 or 2 ? 2 : 1;
    var subHeightC = sps.ChromaFormatIdc == 1 ? 2 : 1;
    var width = picWidth - subWidthC * (left + right);
    var height = picHeight - subHeightC * (top + bottom);
    size = width > 0 && height > 0 ? (width, height) : (picWidth, picHeight);
    return true;
  }

  /// <summary>
  /// The <c>ph_pic_parameter_set_id</c> of a picture header, in a PH NAL unit or at the head of a slice
  /// whose <c>sh_picture_header_in_slice_header_flag</c> is set (ITU-T H.266 clause 7.3.2.8).
  /// </summary>
  private static bool _TryReadPicturePpsId(ReadOnlySpan<byte> nalPayload, bool isPictureHeaderNal, out int ppsId) {
    ppsId = 0;
    var bits = new BitCursor(_RemoveEmulationPrevention(nalPayload));
    if (!isPictureHeaderNal && (!bits.TryRead(1, out var headerInSlice) || headerInSlice == 0))
      return false;

    if (!bits.TryRead(1, out var gdrOrIrap) || !bits.TrySkip(1)) // ph_non_ref_pic_flag
      return false;
    if (gdrOrIrap == 1 && !bits.TrySkip(1)) // ph_gdr_pic_flag
      return false;
    if (!bits.TryRead(1, out var interAllowed))
      return false;
    if (interAllowed == 1 && !bits.TrySkip(1)) // ph_intra_slice_allowed_flag
      return false;

    return bits.TryReadUe(out ppsId);
  }

  /// <summary>
  /// Skips the SPS subpicture layout (ITU-T H.266 clause 7.3.2.4, <c>sps_subpic_info_present_flag</c>
  /// set), which stands between the conformance window and <c>sps_bitdepth_minus8</c>.
  /// </summary>
  /// <remarks>Field widths follow FFmpeg's <c>cbs_h266_syntax_template.c</c> (LGPL-2.1-or-later).</remarks>
  private static bool _TrySkipSubpictureInfo(ref BitCursor bits, int maxWidth, int maxHeight, int log2CtbSize) {
    if (!bits.TryReadUe(out var numSubpicsMinus1) || numSubpicsMinus1 > 1000)
      return false;

    var independent = 1;
    var sameSize = 0;
    if (numSubpicsMinus1 > 0 && (!bits.TryRead(1, out independent) || !bits.TryRead(1, out sameSize)))
      return false;

    if (numSubpicsMinus1 > 0) {
      var ctbSize = 1 << log2CtbSize;
      var widthInCtbs = (maxWidth + ctbSize - 1) >> log2CtbSize;
      var heightInCtbs = (maxHeight + ctbSize - 1) >> log2CtbSize;
      var widthBits = _CeilLog2(widthInCtbs);
      var heightBits = _CeilLog2(heightInCtbs);
      var wide = maxWidth > ctbSize;
      var tall = maxHeight > ctbSize;
      for (var i = 0; i <= numSubpicsMinus1; ++i) {
        if (i == 0 || sameSize == 0) {
          if (i > 0 && wide && !bits.TrySkip(widthBits)) // sps_subpic_ctu_top_left_x
            return false;
          if (i > 0 && tall && !bits.TrySkip(heightBits)) // sps_subpic_ctu_top_left_y
            return false;
          if (i < numSubpicsMinus1 && wide && !bits.TrySkip(widthBits)) // sps_subpic_width_minus1
            return false;
          if (i < numSubpicsMinus1 && tall && !bits.TrySkip(heightBits)) // sps_subpic_height_minus1
            return false;
        }

        if (independent == 0 && !bits.TrySkip(2)) // treated_as_pic, loop_filter_across_subpic
          return false;
      }
    }

    if (!bits.TryReadUe(out var idLenMinus1) || idLenMinus1 > 15
        || !bits.TryRead(1, out var mappingSignalled))
      return false;
    if (mappingSignalled == 1) {
      if (!bits.TryRead(1, out var mappingPresent))
        return false;
      if (mappingPresent == 1 && !bits.TrySkip((numSubpicsMinus1 + 1) * (idLenMinus1 + 1)))
        return false;
    }

    return true;
  }

  private static int _CeilLog2(int value) {
    var bits = 0;
    while ((1 << bits) < value)
      ++bits;
    return bits;
  }

  private static bool _TrySkipProfileTierLevel(ref BitCursor bits, int maxSublayersMinus1) {
    // profileTierPresentFlag == 1 for SPS (ITU-T H.266 clause 7.3.3.1).
    if (!bits.TrySkip(7 + 1 + 8 + 1 + 1)) // general_profile_idc, general_tier_flag, general_level_idc, frame_only, multilayer
      return false;

    // general_constraints_info() (clause 7.3.3.2).
    if (!bits.TryRead(1, out var gciPresent))
      return false;

    if (gciPresent == 1) {
      // The 71 constraint bits of the first edition, gci_num_additional_bits, then that many
      // additional and reserved bits (the six second-edition flags among them).
      if (!bits.TrySkip(71) || !bits.TryRead(8, out var numAdditional) || !bits.TrySkip(numAdditional))
        return false;
    }

    bits.AlignToByte();

    // ptl_sublayer_level_present_flag[i] for i = maxSublayersMinus1 - 1 down to 0
    var sublayerFlags = 0;
    for (var i = maxSublayersMinus1 - 1; i >= 0; --i) {
      if (!bits.TryRead(1, out var flag))
        return false;
      if (flag == 1)
        ++sublayerFlags;
    }

    bits.AlignToByte();

    if (!bits.TrySkip(sublayerFlags * 8))
      return false;

    if (!bits.TryRead(8, out var numSubProfiles) || !bits.TrySkip(numSubProfiles * 32))
      return false;

    return true;
  }

  private static byte[] _RemoveEmulationPrevention(ReadOnlySpan<byte> nal) {
    var result = new byte[nal.Length];
    var dst = 0;
    var zeros = 0;
    for (var i = 0; i < nal.Length; ++i) {
      var b = nal[i];
      if (zeros >= 2 && b == 0x03 && i + 1 < nal.Length && nal[i + 1] <= 0x03) {
        zeros = 0;
        continue;
      }

      result[dst++] = b;
      zeros = b == 0x00 ? zeros + 1 : 0;
    }

    return dst == result.Length ? result : result[..dst];
  }

  private static bool _IsVclNal(int nalType) => nalType <= NalGdr;

  private static bool _IsIrapOrGdr(int nalType) => nalType is NalIdrWRadl or NalIdrNLp or NalCra or NalGdr;

  private static bool _IsAuPrefixNal(int nalType)
    => nalType is NalOpi or NalDci or NalVps or NalSps or NalPps or NalPrefixAps or NalPh or NalAud or NalPrefixSei;

  private static bool _IsEntryNalUnit(int nalType)
    => _IsAuPrefixNal(nalType) || _IsIrapOrGdr(nalType);

  private static bool _TryReadLeadingStartCode(ReadOnlySpan<byte> data, out int headerOffset) {
    headerOffset = 0;
    if (data.Length >= 4 && data[0] == 0x00 && data[1] == 0x00 && data[2] == 0x00 && data[3] == 0x01) {
      headerOffset = 4;
      return true;
    }

    if (data.Length >= 3 && data[0] == 0x00 && data[1] == 0x00 && data[2] == 0x01) {
      headerOffset = 3;
      return true;
    }

    return false;
  }

  private static bool _TryFindNextStartCode(ReadOnlySpan<byte> span, int offset, out int startCodePos, out int startCodeLength) {
    startCodePos = -1;
    startCodeLength = 0;
    for (var i = Math.Max(0, offset); i <= span.Length - 3; ++i) {
      if (span[i] == 0x00 && span[i + 1] == 0x00) {
        if (span[i + 2] == 0x01) {
          startCodePos = i;
          startCodeLength = 3;
          return true;
        }

        if (i <= span.Length - 4 && span[i + 2] == 0x00 && span[i + 3] == 0x01) {
          startCodePos = i;
          startCodeLength = 4;
          return true;
        }
      }
    }

    return false;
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

    public void AlignToByte() {
      var rem = this._bitOffset & 7;
      if (rem != 0)
        this._bitOffset += 8 - rem;
    }

    public bool TryReadUe(out int value) {
      value = 0;
      var leadingZeros = 0;
      while (true) {
        if (!this.TryRead(1, out var bit))
          return false;
        if (bit == 1)
          break;
        if (++leadingZeros > 30)
          return false;
      }

      if (leadingZeros == 0)
        return true;

      if (!this.TryRead(leadingZeros, out var suffix))
        return false;

      value = ((1 << leadingZeros) - 1) + suffix;
      return true;
    }
  }
}
