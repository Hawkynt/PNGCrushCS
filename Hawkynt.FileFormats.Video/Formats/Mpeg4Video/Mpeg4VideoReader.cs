using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Codecs.Mpeg4;
using FileFormat.Core;

namespace FileFormat.Mpeg4Video;

/// <summary>Parses start-code framing, VOL geometry and user data of a raw MPEG-4 Part 2 Visual stream.</summary>
internal static class Mpeg4VideoReader {

  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("mp4v");

  internal static bool LooksLikeByteStream(ReadOnlySpan<byte> data) {
    if (data.Length < 5)
      return false;

    // Must begin at byte 0 with a 3-byte start code prefix (00 00 01).
    if (data[0] != 0x00 || data[1] != 0x00 || data[2] != 0x01)
      return false;

    var code = data[3];

    // VOS start (00 00 01 B0 <profile_and_level_indication>): 5 bytes, typically followed by 00 00 01 (B5/00..2F/B2/B6).
    if (code == Mpeg4StartCode.VisualObjectSequence) {
      if (data.Length >= 9)
        return data[5] == 0x00 && data[6] == 0x00 && data[7] == 0x01 && _IsValidHeaderFollower(data[8]);
      return data[4] != 0x00;
    }

    // Visual Object start (00 00 01 B5): must be followed by a VO or VOL or VOP start code within the probe window.
    if (code == Mpeg4StartCode.VisualObject)
      return _ContainsStartCodeIn(data[4..], static c => c <= Mpeg4StartCode.LastVideoObjectLayer || c == Mpeg4StartCode.VideoObjectPlane);

    // Video Object start (00 00 01 00..1F): ISO/IEC 14496-2 VO has zero payload bytes, so VOL (00 00 01 20..2F) follows immediately at offset 4.
    // Checking offset 4 strictly prevents collision with VC-1 (00 00 01 0F/0E/0D) and H.264/H.265/VVC.
    if (code <= Mpeg4StartCode.LastVideoObject)
      return data.Length >= 8
        && data[4] == 0x00 && data[5] == 0x00 && data[6] == 0x01
        && data[7] is >= Mpeg4StartCode.FirstVideoObjectLayer and <= Mpeg4StartCode.LastVideoObjectLayer;

    // Video Object Layer start (00 00 01 20..2F): validate marker bits & dimensions from the VOL header.
    if (code is >= Mpeg4StartCode.FirstVideoObjectLayer and <= Mpeg4StartCode.LastVideoObjectLayer)
      return _TryParseVolHeader(data[4..], out _, out _, out _, out _);

    // Raw VOP-only stream (00 00 01 B6) with valid VOP header bytes.
    if (code == Mpeg4StartCode.VideoObjectPlane)
      return data.Length >= 6 && _HasVopMarkerBit(data[4..]);

    return false;
  }

  internal static Mpeg4VideoContainer FromSpan(ReadOnlySpan<byte> data)
    => _Open(data.ToArray());

  internal static Mpeg4VideoContainer FromMemory(ReadOnlyMemory<byte> data)
    => _Open(data);

  internal static bool IsRectangularVol(ReadOnlySpan<byte> payload)
    => _TryParseVolHeader(payload, out var width, out var height, out _, out _) && width > 0 && height > 0;

  internal static Mpeg4VideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  internal static bool IsValidPacketStart(ReadOnlySpan<byte> data)
    => data.Length >= 4
      && data[0] == 0x00 && data[1] == 0x00 && data[2] == 0x01
      && (data[3] is Mpeg4StartCode.VisualObjectSequence
        or Mpeg4StartCode.VisualObject
        or Mpeg4StartCode.GroupOfVideoObjectPlanes
        or Mpeg4StartCode.VideoObjectPlane
        or Mpeg4StartCode.UserData
        or <= Mpeg4StartCode.LastVideoObjectLayer);

  internal static IEnumerable<CodedPacket> Split(ReadOnlyMemory<byte> data) {
    var packetStart = 0;
    var sawVop = false;
    var isKeyFrame = false;
    var studio = false;
    long ordinal = 0;

    var pos = 0;
    while (pos <= data.Length - 4) {
      var next = _FindStartCode(data.Span, pos);
      if (next < 0)
        break;

      var code = data.Span[next + 3];

      if (code == Mpeg4StartCode.VisualObjectSequenceEnd) {
        // VOS end (00 00 01 B1) closes the trailing access unit.
        pos = next + 4;
        continue;
      }

      if (sawVop && _StartsNewAccessUnit(code)) {
        yield return new(
          StreamIndex: 0,
          Data: data.Slice(packetStart, next - packetStart),
          PresentationTimestamp: null,
          DecodeTimestamp: ordinal++,
          IsKeyFrame: isKeyFrame);

        packetStart = next;
        sawVop = false;
        isKeyFrame = false;
      }

      if (code is >= Mpeg4StartCode.FirstVideoObjectLayer and <= Mpeg4StartCode.LastVideoObjectLayer)
        studio = _IsStudioVol(data.Span[(next + 4)..]);

      if (code == Mpeg4StartCode.VideoObjectPlane) {
        sawVop = true;
        if (next + 4 < data.Length) {
          var codingType = studio
            ? _StudioVopCodingType(data.Span[(next + 4)..])
            : (data.Span[next + 4] >> 6) & 0x03;
          isKeyFrame = codingType == Mpeg4VideoObjectPlane.IntraCoded;
        }
      }

      pos = next + 4;
    }

    if (packetStart < data.Length && sawVop)
      yield return new(
        StreamIndex: 0,
        Data: data[packetStart..],
        PresentationTimestamp: null,
        DecodeTimestamp: ordinal,
        IsKeyFrame: isKeyFrame);
  }

  /// <summary>Returns whether a VOP packet is an N-VOP (non-coded frame, <c>vop_coded == 0</c>).</summary>
  internal static bool IsNonCodedVop(ReadOnlySpan<byte> packet, int timeIncrementBits) {
    var vopOffset = _FindStartCode(packet, 0, Mpeg4StartCode.VideoObjectPlane);
    if (vopOffset < 0 || vopOffset + 5 > packet.Length || timeIncrementBits < 1)
      return false;

    var reader = new Mpeg4BitReader(packet[(vopOffset + 4)..]);
    try {
      // vop_coding_type (2 bits)
      reader.ReadBits(2);
      // modulo_time_base: unary 1s terminated by 0
      var ones = 0;
      while (reader.ReadBit() == 1) {
        if (++ones > 32)
          return false;
      }
      // marker_bit
      if (reader.ReadBit() != 1)
        return false;
      // vop_time_increment
      reader.ReadBits(timeIncrementBits);
      // marker_bit
      if (reader.ReadBit() != 1)
        return false;
      // vop_coded
      return reader.ReadBit() == 0;
    } catch (EndOfStreamException) {
      return false;
    } catch (InvalidDataException) {
      return false;
    }
  }

  private static Mpeg4VideoContainer _Open(ReadOnlyMemory<byte> data) {
    if (!LooksLikeByteStream(data.Span))
      throw new InvalidDataException("The stream does not begin with a valid MPEG-4 Part 2 Visual start code.");

    var span = data.Span;
    var width = 0;
    var height = 0;
    var timeResolution = 0;
    var fixedIncrement = 0;
    var isPacked = false;
    string? encoderSoftware = null;

    var pos = 0;
    while (pos <= span.Length - 4) {
      var sc = _FindStartCode(span, pos);
      if (sc < 0)
        break;

      var code = span[sc + 3];
      var payloadStart = sc + 4;

      if (width == 0 && code is >= Mpeg4StartCode.FirstVideoObjectLayer and <= Mpeg4StartCode.LastVideoObjectLayer) {
        _TryParseVolHeader(span[payloadStart..], out width, out height, out timeResolution, out fixedIncrement);
      } else if (code == Mpeg4StartCode.UserData) {
        var nextSc = _FindStartCode(span, payloadStart);
        var payloadEnd = nextSc < 0 ? span.Length : nextSc;
        var userData = span[payloadStart..payloadEnd];
        _InspectUserData(userData, ref isPacked, ref encoderSoftware);
      } else if (code == Mpeg4StartCode.VideoObjectPlane && width > 0) {
        break;
      }

      pos = payloadStart;
    }

    var timeBase = timeResolution > 0 ? new Rational(1, timeResolution) : default;
    var frameRate = timeResolution > 0 && fixedIncrement > 0
      ? new Rational(timeResolution, fixedIncrement)
      : default;

    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecId = "mp4v",
      Width = width,
      Height = height,
      TimeBase = timeBase,
      FrameRate = frameRate,
    };

    var metadata = new VideoMetadata {
      EncodedBy = encoderSoftware,
      Streams = [new(0, MediaStreamKind.Video, _CODEC)],
    };

    return new(data, stream, metadata, isPacked);
  }

  private static void _InspectUserData(ReadOnlySpan<byte> userData, ref bool isPacked, ref string? encoderSoftware) {
    if (userData.IsEmpty)
      return;

    var end = userData.Length;
    while (end > 0 && userData[end - 1] == 0)
      --end;

    if (end == 0)
      return;

    // Only keep printable ASCII strings.
    var len = Math.Min(end, 128);
    var text = Encoding.ASCII.GetString(userData[..len]);
    if (encoderSoftware == null)
      encoderSoftware = text;

    // DivX packed bitstream marker: "DivX<ver>b<build>p" (trailing 'p' after build number).
    if (text.StartsWith("DivX", StringComparison.Ordinal) && text.EndsWith('p'))
      isPacked = true;
  }

  private static bool _StartsNewAccessUnit(byte code)
    => code is Mpeg4StartCode.VisualObjectSequence
      or Mpeg4StartCode.VisualObject
      or Mpeg4StartCode.GroupOfVideoObjectPlanes
      or Mpeg4StartCode.VideoObjectPlane
      or <= Mpeg4StartCode.LastVideoObjectLayer;

  private static bool _IsValidHeaderFollower(byte code)
    => code is Mpeg4StartCode.VisualObject
      or Mpeg4StartCode.UserData
      or Mpeg4StartCode.GroupOfVideoObjectPlanes
      or Mpeg4StartCode.VideoObjectPlane
      or <= Mpeg4StartCode.LastVideoObjectLayer;

  private static bool _ContainsStartCodeIn(ReadOnlySpan<byte> span, Func<byte, bool> predicate) {
    var limit = Math.Min(span.Length, 256);
    for (var i = 0; i <= limit - 4; ++i)
      if (span[i] == 0x00 && span[i + 1] == 0x00 && span[i + 2] == 0x01 && predicate(span[i + 3]))
        return true;
    return false;
  }

  private static bool _HasVopMarkerBit(ReadOnlySpan<byte> payload) {
    // Skip vop_coding_type (2 bits), modulo_time_base (zero or more 1-bits followed by 0-bit), then marker_bit == 1.
    var reader = new Mpeg4BitReader(payload);
    try {
      reader.ReadBits(2);
      var ones = 0;
      while (reader.ReadBit() == 1) {
        if (++ones > 16)
          return false;
      }
      return reader.ReadBit() == 1;
    } catch (EndOfStreamException) {
      return false;
    }
  }

  /// <summary>Simple Studio (14) and Core Studio (15) object types, whose VOL and VOP headers differ.</summary>
  private static bool _IsStudioObjectType(int objectType) => objectType is 14 or 15;

  /// <summary>Whether a VOL payload names a Studio object type (the eight bits after random_accessible_vol).</summary>
  private static bool _IsStudioVol(ReadOnlySpan<byte> payload)
    => payload.Length >= 2 && _IsStudioObjectType(((payload[0] << 1) | (payload[1] >> 7)) & 0xFF);

  /// <summary>
  /// The rectangle of a Studio profile VOL (ISO/IEC 14496-2 Amd. 1, studio_video_object_layer), whose
  /// header after video_object_type_indication follows FFmpeg's <c>decode_studio_vol_header</c>.
  /// </summary>
  private static bool _TryParseStudioVolHeader(ref Mpeg4BitReader reader, out int width, out int height) {
    width = 0;
    height = 0;
    reader.ReadBits(4); // video_object_layer_verid
    var shape = reader.ReadBits(2); // video_object_layer_shape
    reader.ReadBits(4); // video_object_layer_shape_extension
    reader.ReadBit(); // progressive_sequence
    if (shape != 2) {
      reader.ReadBit(); // rgb_components
      reader.ReadBits(2); // chroma_format
      reader.ReadBits(4); // bit_depth
    }

    if (shape != 0)
      return false;

    if (reader.ReadBit() != 1)
      return false;
    width = reader.ReadBits(14);
    if (reader.ReadBit() != 1)
      return false;
    height = reader.ReadBits(14);
    return reader.ReadBit() == 1 && width > 0 && height > 0;
  }

  /// <summary>
  /// The vop_coding_type of a Studio VOP: after a 64-bit SMPTE time code with four marker bits and four
  /// reserved bits, ten bits of temporal_reference and two of vop_structure.
  /// </summary>
  private static int _StudioVopCodingType(ReadOnlySpan<byte> payload) {
    const int bit = 64 + 4 + 4 + 10 + 2;
    return payload.Length < (bit >> 3) + 2 ? -1 : ((payload[bit >> 3] << 8 | payload[(bit >> 3) + 1]) >> (14 - (bit & 7))) & 0x03;
  }

  private static bool _TryParseVolHeader(
    ReadOnlySpan<byte> payload,
    out int width,
    out int height,
    out int timeResolution,
    out int fixedIncrement) {
    width = 0;
    height = 0;
    timeResolution = 0;
    fixedIncrement = 0;

    if (payload.Length < 6)
      return false;

    var reader = new Mpeg4BitReader(payload);
    try {
      reader.ReadBit(); // random_accessible_vol
      var objectType = reader.ReadBits(8); // video_object_type_indication
      if (_IsStudioObjectType(objectType))
        return _TryParseStudioVolHeader(ref reader, out width, out height);

      var verid = 1;
      if (reader.ReadBit() == 1) {
        verid = reader.ReadBits(4); // video_object_layer_verid
        reader.ReadBits(3); // video_object_layer_priority
      }

      var aspectRatioInfo = reader.ReadBits(4);
      if (aspectRatioInfo == 0x0F) {
        reader.ReadBits(8); // par_width
        reader.ReadBits(8); // par_height
      }

      if (reader.ReadBit() == 1) {
        // vol_control_parameters
        reader.ReadBits(2); // chroma_format
        reader.ReadBit(); // low_delay
        if (reader.ReadBit() == 1) {
          // vbv_parameters: 79 bits total
          reader.ReadBits(15);
          if (reader.ReadBit() != 1) return false;
          reader.ReadBits(15);
          if (reader.ReadBit() != 1) return false;
          reader.ReadBits(15);
          if (reader.ReadBit() != 1) return false;
          reader.ReadBits(3);
          reader.ReadBits(11);
          if (reader.ReadBit() != 1) return false;
          reader.ReadBits(15);
          if (reader.ReadBit() != 1) return false;
        }
      }

      var shape = reader.ReadBits(2);
      if (shape == 3 && verid != 1)
        reader.ReadBits(4); // video_object_layer_shape_extension

      if (reader.ReadBit() != 1)
        return false;

      var resolution = reader.ReadBits(16);
      if (resolution == 0)
        return false;

      if (reader.ReadBit() != 1)
        return false;

      var fixedRate = reader.ReadBit() == 1;
      var fixedInc = 0;
      if (fixedRate) {
        var bits = _BitWidth(resolution - 1);
        fixedInc = reader.ReadBits(bits);
      }

      if (shape == 0) {
        if (reader.ReadBit() != 1) return false;
        var w = reader.ReadBits(13);
        if (reader.ReadBit() != 1) return false;
        var h = reader.ReadBits(13);
        if (reader.ReadBit() != 1) return false;
        if (w == 0 || h == 0)
          return false;

        width = w;
        height = h;
      }

      timeResolution = resolution;
      fixedIncrement = fixedInc;
      return true;
    } catch (EndOfStreamException) {
      return false;
    }
  }

  private static int _BitWidth(int maxValue) {
    if (maxValue <= 0)
      return 1;
    var bits = 0;
    while (maxValue > 0) {
      ++bits;
      maxValue >>= 1;
    }
    return bits;
  }

  private static int _FindStartCode(ReadOnlySpan<byte> span, int offset) {
    for (var i = Math.Max(0, offset); i <= span.Length - 4; ++i)
      if (span[i] == 0x00 && span[i + 1] == 0x00 && span[i + 2] == 0x01)
        return i;
    return -1;
  }

  private static int _FindStartCode(ReadOnlySpan<byte> span, int offset, byte code) {
    for (var i = Math.Max(0, offset); i <= span.Length - 4; ++i)
      if (span[i] == 0x00 && span[i + 1] == 0x00 && span[i + 2] == 0x01 && span[i + 3] == code)
        return i;
    return -1;
  }
}
