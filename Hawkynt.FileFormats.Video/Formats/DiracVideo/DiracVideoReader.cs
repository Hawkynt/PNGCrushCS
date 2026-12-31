using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DiracVideo;

/// <summary>Parses Dirac / VC-2 <c>BBCD</c> parse-info headers, offset chains and sequence headers.</summary>
internal static class DiracVideoReader {

  internal const int ParseInfoSize = 13;
  internal const uint MagicBbcd = 0x42424344u; // "BBCD"
  internal const byte ParseCodeSequenceHeader = 0x00;
  internal const byte ParseCodeEndOfSequence = 0x10;
  internal const byte ParseCodeAuxiliaryData = 0x20;
  internal const byte ParseCodePaddingData = 0x30;

  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("drac");

  // SMPTE ST 2042-1 Table 11.1 / Dirac spec Table 10.3 preset video formats: (Width, Height, FpsNum, FpsDen).
  private static readonly (int Width, int Height, int FpsNum, int FpsDen)[] _BASE_VIDEO_FORMATS = [
    (640, 480, 24_000, 1_001),     // 0: Custom
    (176, 120, 15_000, 1_001),     // 1: QSIF525
    (176, 144, 25, 2),             // 2: QCIF
    (352, 240, 15_000, 1_001),     // 3: SIF525
    (352, 288, 25, 2),             // 4: CIF
    (704, 480, 15_000, 1_001),     // 5: 4SIF525
    (704, 576, 25, 2),             // 6: 4CIF
    (720, 480, 30_000, 1_001),     // 7: SD480i-60
    (720, 576, 25, 1),             // 8: SD576i-50
    (1280, 720, 60_000, 1_001),    // 9: HD720p-60
    (1280, 720, 50, 1),            // 10: HD720p-50
    (1920, 1080, 30_000, 1_001),   // 11: HD1080i-60
    (1920, 1080, 25, 1),           // 12: HD1080i-50
    (1920, 1080, 60_000, 1_001),   // 13: HD1080p-60
    (1920, 1080, 50, 1),           // 14: HD1080p-50
    (2048, 1080, 24, 1),           // 15: DC2K24
    (4096, 2160, 24, 1),           // 16: DC4K24
    (3840, 2160, 60_000, 1_001),   // 17: UHDTV 4K-60
    (3840, 2160, 50, 1),           // 18: UHDTV 4K-50
    (7680, 4320, 60_000, 1_001),   // 19: UHDTV 8K-60
    (7680, 4320, 50, 1),           // 20: UHDTV 8K-50
    (1920, 1080, 24_000, 1_001),   // 21: HD1080p-24
    (720, 486, 30_000, 1_001),     // 22: SD Pro486
  ];

  private static readonly (int Num, int Den)[] _PRESET_FRAME_RATES = [
    (0, 1),             // 0: custom
    (24_000, 1_001),    // 1
    (24, 1),            // 2
    (25, 1),            // 3
    (30_000, 1_001),    // 4
    (30, 1),            // 5
    (50, 1),            // 6
    (60_000, 1_001),    // 7
    (60, 1),            // 8
    (15_000, 1_001),    // 9
    (25, 2),            // 10
  ];

  internal static bool LooksLikeDiracStream(ReadOnlySpan<byte> header) {
    if (header.Length < ParseInfoSize)
      return false;

    if (BinaryPrimitives.ReadUInt32BigEndian(header) != MagicBbcd)
      return false;

    var code = header[4];
    if (!_IsKnownParseCode(code))
      return false;

    var nextOffset = BinaryPrimitives.ReadUInt32BigEndian(header[5..]);
    if (nextOffset != 0) {
      if (nextOffset < ParseInfoSize)
        return false;

      if (nextOffset <= (uint)(header.Length - ParseInfoSize)) {
        if (BinaryPrimitives.ReadUInt32BigEndian(header[(int)nextOffset..]) != MagicBbcd)
          return false;
        var nextPrev = BinaryPrimitives.ReadUInt32BigEndian(header[((int)nextOffset + 9)..]);
        if (nextPrev != nextOffset && !(code == ParseCodeEndOfSequence && nextPrev == 0))
          return false;
      }
    }

    return true;
  }

  internal static bool IsPictureParseCode(byte code)
    => (code & 0x08) != 0;

  internal static bool IsIntraPictureParseCode(byte code)
    => (code & 0x08) != 0 && (code & 0x03) == 0;

  /// <summary>ST 2042-1 10.5.2 <c>is_fragment</c>; before version 3 the same codes marked a picture kept as reference.</summary>
  private static bool _IsFragment(byte code, int majorVersion)
    => majorVersion >= 3 && (code & 0x8C) == 0x8C;

  /// <summary>
  /// Whether the next picture unit from <paramref name="position"/> on is a fragment that brings slices, and so
  /// goes on with the picture before it (ST 2042-1 14.1).
  /// </summary>
  private static bool _MoreSlicesFollow(ReadOnlySpan<byte> data, int position, int majorVersion) {
    const int sliceCountAt = ParseInfoSize + 6;
    while (data.Length - position >= sliceCountAt + 2 && BinaryPrimitives.ReadUInt32BigEndian(data[position..]) == MagicBbcd) {
      var code = data[position + 4];
      if (IsPictureParseCode(code))
        return _IsFragment(code, majorVersion) && BinaryPrimitives.ReadUInt16BigEndian(data[(position + sliceCountAt)..]) != 0;

      var length = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 5)..]);
      if (code == ParseCodeEndOfSequence || length < ParseInfoSize || length > (uint)(data.Length - position))
        return false;
      position += (int)length;
    }

    return false;
  }

  internal static DiracVideoContainer FromSpan(ReadOnlySpan<byte> data)
    => _Open(data.ToArray());

  internal static DiracVideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  internal static IEnumerable<CodedPacket> Split(ReadOnlyMemory<byte> data) {
    var pos = 0;
    var packetStart = 0;
    var expectedPrev = 0u;
    var prevWasEos = false;
    var majorVersion = 0;
    long ordinal = 0;

    while (pos < data.Length) {
      if (data.Length - pos < ParseInfoSize)
        throw new InvalidDataException(
          $"Dirac/VC-2 parse unit at byte {pos} is truncated ({data.Length - pos} bytes remaining, need {ParseInfoSize}).");

      var header = data.Span.Slice(pos, ParseInfoSize);
      if (BinaryPrimitives.ReadUInt32BigEndian(header) != MagicBbcd)
        throw new InvalidDataException($"Dirac/VC-2 parse unit at byte {pos} does not start with 'BBCD'.");

      var code = header[4];
      var nextOffset = BinaryPrimitives.ReadUInt32BigEndian(header[5..]);
      var prevOffset = BinaryPrimitives.ReadUInt32BigEndian(header[9..]);

      if (pos > 0 && prevOffset != expectedPrev && !(prevWasEos && prevOffset == 0))
        throw new InvalidDataException(
          $"Dirac/VC-2 parse-offset chain broken at byte {pos}: prev_parse_offset={prevOffset}, expected {expectedPrev}.");

      int unitLength;
      if (nextOffset == 0) {
        if (code == ParseCodeEndOfSequence) {
          unitLength = ParseInfoSize;
        } else {
          unitLength = data.Length - pos;
        }
      } else {
        if (nextOffset < ParseInfoSize || nextOffset > (uint)(data.Length - pos))
          throw new InvalidDataException(
            $"Dirac/VC-2 parse unit at byte {pos} states next_parse_offset={nextOffset}, outside the {data.Length - pos} remaining bytes.");
        unitLength = (int)nextOffset;
      }

      // A packet is every unit up to and including the next picture, as FFmpeg's dirac_parser.c
      // gathers them: sequence headers, auxiliary and padding data travel with the picture after
      // them, and whatever follows the last picture (normally the end-of-sequence unit) is a packet
      // of its own. The fragments of a VC-2 version 3 picture stay together, for only the last makes a picture.
      if (code == ParseCodeSequenceHeader) {
        var bits = new ExpGolombCursor(data.Span.Slice(pos + ParseInfoSize, unitLength - ParseInfoSize));
        if (bits.TryReadUint(out var version))
          majorVersion = version;
      }

      pos += unitLength;
      expectedPrev = (uint)unitLength;
      prevWasEos = code == ParseCodeEndOfSequence;

      if (IsPictureParseCode(code) && !(_IsFragment(code, majorVersion) && _MoreSlicesFollow(data.Span, pos, majorVersion))) {
        yield return new(
          StreamIndex: 0,
          Data: data.Slice(packetStart, pos - packetStart),
          PresentationTimestamp: null,
          DecodeTimestamp: ordinal++,
          IsKeyFrame: IsIntraPictureParseCode(code));

        packetStart = pos;
      }

      // An end-of-sequence unit may state no next offset and still be followed by a new sequence.
      if (nextOffset == 0
          && (code != ParseCodeEndOfSequence
              || data.Length - pos < ParseInfoSize
              || BinaryPrimitives.ReadUInt32BigEndian(data.Span[pos..]) != MagicBbcd))
        break;
    }

    if (packetStart < pos)
      yield return new(
        StreamIndex: 0,
        Data: data[packetStart..pos],
        PresentationTimestamp: null,
        DecodeTimestamp: ordinal,
        IsKeyFrame: false);
  }

  private static DiracVideoContainer _Open(ReadOnlyMemory<byte> data) {
    if (!LooksLikeDiracStream(data.Span))
      throw new InvalidDataException("The stream does not begin with a valid Dirac/VC-2 'BBCD' parse-info header.");

    // Validate the opening sequence header if present.
    var width = 0;
    var height = 0;
    Rational frameRate = default;
    var profile = 0;
    var level = 0;

    var span = data.Span;
    if (span[4] == ParseCodeSequenceHeader) {
      var nextOffset = BinaryPrimitives.ReadUInt32BigEndian(span[5..]);
      var seqLen = nextOffset == 0 ? span.Length : (int)Math.Min(nextOffset, (uint)span.Length);
      if (seqLen > ParseInfoSize)
        _TryParseSequenceHeader(span[ParseInfoSize..seqLen], out width, out height, out frameRate, out profile, out level);
    }

    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecId = "dirac",
      Width = width,
      Height = height,
      FrameRate = frameRate,
    };

    var metadata = new VideoMetadata {
      TextEntries = [
        new("profile", profile.ToString()),
        new("level", level.ToString()),
      ],
      Streams = [new(0, MediaStreamKind.Video, _CODEC)],
    };

    return new(data, stream, metadata);
  }

  private static bool _TryParseSequenceHeader(
    ReadOnlySpan<byte> payload,
    out int width,
    out int height,
    out Rational frameRate,
    out int profile,
    out int level) {
    width = 0;
    height = 0;
    frameRate = default;
    profile = 0;
    level = 0;

    var bits = new ExpGolombCursor(payload);
    if (!bits.TryReadUint(out _) // version_major
        || !bits.TryReadUint(out _) // version_minor
        || !bits.TryReadUint(out profile)
        || !bits.TryReadUint(out level)
        || !bits.TryReadUint(out var baseFormat))
      return false;

    var preset = baseFormat < _BASE_VIDEO_FORMATS.Length ? _BASE_VIDEO_FORMATS[baseFormat] : _BASE_VIDEO_FORMATS[0];
    width = preset.Width;
    height = preset.Height;
    frameRate = new Rational(preset.FpsNum, preset.FpsDen);

    if (bits.TryReadBit(out var customDims) && customDims == 1) {
      if (!bits.TryReadUint(out width) || !bits.TryReadUint(out height))
        return false;
    }

    if (bits.TryReadBit(out var customChroma) && customChroma == 1)
      if (!bits.TryReadUint(out _))
        return true;

    if (bits.TryReadBit(out var customScan) && customScan == 1)
      if (!bits.TryReadUint(out _))
        return true;

    if (bits.TryReadBit(out var customFps) && customFps == 1) {
      if (bits.TryReadUint(out var fpsIndex)) {
        if (fpsIndex == 0) {
          if (bits.TryReadUint(out var num) && bits.TryReadUint(out var den) && num > 0 && den > 0)
            frameRate = new Rational(num, den);
        } else if (fpsIndex < _PRESET_FRAME_RATES.Length) {
          var rate = _PRESET_FRAME_RATES[fpsIndex];
          frameRate = new Rational(rate.Num, rate.Den);
        }
      }
    }

    return width > 0 && height > 0;
  }

  private static bool _IsKnownParseCode(byte code)
    => code is ParseCodeSequenceHeader or ParseCodeEndOfSequence or ParseCodeAuxiliaryData or ParseCodePaddingData
      || IsPictureParseCode(code);

  private ref struct ExpGolombCursor(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _bitOffset;

    public bool TryReadBit(out int bit) {
      bit = 0;
      if (this._bitOffset >= this._data.Length * 8)
        return false;

      var byteIdx = this._bitOffset >> 3;
      var bitIdx = 7 - (this._bitOffset & 7);
      bit = (this._data[byteIdx] >> bitIdx) & 1;
      ++this._bitOffset;
      return true;
    }

    /// <summary>Reads an unsigned interleaved Exp-Golomb code per SMPTE ST 2042-1 Annex A.3.2.</summary>
    public bool TryReadUint(out int value) {
      value = 0;
      uint accum = 1;
      var bitsRead = 0;
      while (true) {
        if (!this.TryReadBit(out var stop))
          return false;
        if (stop == 1)
          break;

        if (++bitsRead > 30 || !this.TryReadBit(out var dataBit))
          return false;
        accum = (accum << 1) | (uint)dataBit;
      }

      value = (int)(accum - 1);
      return true;
    }
  }
}
