using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Vc1Video;

/// <summary>Parses SMPTE 421M Annex E start codes, emulation prevention and Advanced Profile sequence headers.</summary>
internal static class Vc1VideoReader {

  internal const byte CodeEndOfSequence = 0x0A;
  internal const byte CodeSlice = 0x0B;
  internal const byte CodeField = 0x0C;
  internal const byte CodeFrame = 0x0D;
  internal const byte CodeEntryPoint = 0x0E;
  internal const byte CodeSequenceHeader = 0x0F;

  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("WVC1");

  private static readonly int[] _FRAME_RATE_NUMERATORS = [0, 24_000, 25_000, 30_000, 50_000, 60_000, 48_000, 72_000];
  private static readonly int[] _FRAME_RATE_DENOMINATORS = [0, 1_000, 1_001];

  internal readonly record struct SequenceHeaderInfo(
    int Profile,
    int Level,
    int Width,
    int Height,
    bool Interlaced,
    Rational FrameRate);

  internal static bool LooksLikeByteStream(ReadOnlySpan<byte> data) {
    if (data.Length < 10)
      return false;

    if (data[0] != 0x00 || data[1] != 0x00 || data[2] != 0x01)
      return false;

    if (data[3] != CodeSequenceHeader)
      return false;

    // Advanced Profile sequence header: PROFILE(2)==3, LEVEL(3)<=4, COLORDIFF_FORMAT(2)==1.
    var b0 = data[4];
    var profile = (b0 >> 6) & 0x03;
    var level = (b0 >> 3) & 0x07;
    var colorDiff = (b0 >> 1) & 0x03;
    if (profile != 3 || level > 4 || colorDiff != 1)
      return false;

    var nextSc = _FindStartCode(data, 4);
    var ebdu = nextSc < 0 ? data[4..] : data[4..nextSc];
    return TryParseSequenceHeader(ebdu, out _);
  }

  internal static bool IsValidStartCode(ReadOnlySpan<byte> data)
    => data.Length >= 4
      && data[0] == 0x00 && data[1] == 0x00 && data[2] == 0x01
      && data[3] is CodeSequenceHeader or CodeEntryPoint or CodeFrame or CodeField or CodeSlice
        or CodeEndOfSequence or (>= 0x1B and <= 0x1F);

  /// <summary>Removes SMPTE 421M Annex E emulation-prevention <c>0x03</c> bytes from an EBDU payload.</summary>
  internal static byte[] RemoveEmulationPrevention(ReadOnlySpan<byte> ebdu) {
    var result = new byte[ebdu.Length];
    var dst = 0;
    var zeros = 0;
    for (var i = 0; i < ebdu.Length; ++i) {
      var b = ebdu[i];
      if (zeros >= 2 && b == 0x03 && i + 1 < ebdu.Length && ebdu[i + 1] <= 0x03) {
        zeros = 0;
        continue;
      }

      result[dst++] = b;
      zeros = b == 0x00 ? zeros + 1 : 0;
    }

    return dst == result.Length ? result : result[..dst];
  }

  /// <summary>Inserts SMPTE 421M Annex E emulation-prevention <c>0x03</c> bytes into an RBDU payload.</summary>
  internal static byte[] InsertEmulationPrevention(ReadOnlySpan<byte> rbdu) {
    var output = new List<byte>(rbdu.Length + 8);
    var zeros = 0;
    for (var i = 0; i < rbdu.Length; ++i) {
      var b = rbdu[i];
      if (zeros >= 2 && b <= 0x03) {
        output.Add(0x03);
        zeros = 0;
      }

      output.Add(b);
      zeros = b == 0x00 ? zeros + 1 : 0;
    }

    return [.. output];
  }

  internal static bool TryParseSequenceHeader(ReadOnlySpan<byte> ebdu, out SequenceHeaderInfo info) {
    info = default;
    var rbdu = RemoveEmulationPrevention(ebdu);
    if (rbdu.Length < 6)
      return false;

    var bits = new BitCursor(rbdu);
    if (!bits.TryRead(2, out var profile) || profile != 3)
      return false;
    if (!bits.TryRead(3, out var level) || level > 4)
      return false;
    if (!bits.TryRead(2, out var colorDiff) || colorDiff != 1)
      return false;

    if (!bits.TrySkip(3 + 5 + 1)) // FRMRTQ_POSTPROC, BITRTQ_POSTPROC, POSTPROCFLAG
      return false;

    if (!bits.TryRead(12, out var maxCodedWidth) || !bits.TryRead(12, out var maxCodedHeight))
      return false;

    var width = (maxCodedWidth + 1) * 2;
    var height = (maxCodedHeight + 1) * 2;
    if (width is <= 0 or > 16_384 || height is <= 0 or > 16_384)
      return false;

    if (!bits.TryRead(1, out _) // PULLDOWN
        || !bits.TryRead(1, out var interlace)
        || !bits.TrySkip(4)) // TFCNTRFLAG, FINTERPFLAG, RESERVED, PSF
      return false;

    Rational frameRate = default;
    if (bits.TryRead(1, out var displayExt) && displayExt == 1) {
      if (bits.TryRead(14, out var dispW) && bits.TryRead(14, out var dispH)) {
        width = dispW + 1;
        height = dispH + 1;
        if (bits.TryRead(1, out var arFlag) && arFlag == 1) {
          if (bits.TryRead(4, out var ar) && ar == 15)
            bits.TrySkip(16);
        }

        if (bits.TryRead(1, out var frFlag) && frFlag == 1) {
          if (bits.TryRead(1, out var frInd)) {
            if (frInd == 0) {
              if (bits.TryRead(8, out var nr) && bits.TryRead(4, out var dr)
                  && nr is > 0 and < 8 && dr is > 0 and < 3)
                frameRate = new Rational(_FRAME_RATE_NUMERATORS[nr], _FRAME_RATE_DENOMINATORS[dr]);
            } else if (bits.TryRead(16, out var frExp)) {
              frameRate = new Rational(frExp + 1, 32);
            }
          }
        }
      }
    }

    info = new(profile, level, width, height, interlace != 0, frameRate);
    return true;
  }

  internal static Vc1VideoContainer FromSpan(ReadOnlySpan<byte> data)
    => _Open(data.ToArray());

  internal static Vc1VideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  internal static IEnumerable<CodedPacket> Split(ReadOnlyMemory<byte> data, bool interlaced) {
    var packetStart = 0;
    var sawFrame = false;
    var isKeyFrame = false;
    long ordinal = 0;

    var pos = 0;
    while (pos <= data.Length - 4) {
      var next = _FindStartCode(data.Span, pos);
      if (next < 0)
        break;

      var code = data.Span[next + 3];

      if (code == CodeEndOfSequence) {
        pos = next + 4;
        continue;
      }

      if (sawFrame && code is CodeSequenceHeader or CodeEntryPoint or CodeFrame) {
        yield return new(
          StreamIndex: 0,
          Data: data.Slice(packetStart, next - packetStart),
          PresentationTimestamp: null,
          DecodeTimestamp: ordinal++,
          IsKeyFrame: isKeyFrame);

        packetStart = next;
        sawFrame = false;
        isKeyFrame = false;
      }

      if (code is CodeSequenceHeader or CodeEntryPoint) {
        isKeyFrame = true;
      } else if (code == CodeFrame) {
        sawFrame = true;
        if (!isKeyFrame && !interlaced && next + 4 < data.Length) {
          // Progressive AP PTYPE VLC: 0=P, 10=B, 110=I, 1110=BI, 1111=skipped.
          var b = data.Span[next + 4];
          if ((b & 0xE0) == 0xC0)
            isKeyFrame = true;
        }
      }

      pos = next + 4;
    }

    if (packetStart < data.Length && (sawFrame || ordinal == 0))
      yield return new(
        StreamIndex: 0,
        Data: data[packetStart..],
        PresentationTimestamp: null,
        DecodeTimestamp: ordinal,
        IsKeyFrame: isKeyFrame);
  }

  private static Vc1VideoContainer _Open(ReadOnlyMemory<byte> data) {
    if (!LooksLikeByteStream(data.Span))
      throw new InvalidDataException("The stream does not begin with a valid SMPTE 421M Annex E VC-1 Advanced Profile sequence header (00 00 01 0F).");

    var nextSc = _FindStartCode(data.Span, 4);
    var ebdu = nextSc < 0 ? data.Span[4..] : data.Span[4..nextSc];
    if (!TryParseSequenceHeader(ebdu, out var seq))
      throw new InvalidDataException("Failed to parse the VC-1 Advanced Profile sequence header.");

    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecId = "V_VC1",
      Width = seq.Width,
      Height = seq.Height,
      FrameRate = seq.FrameRate,
    };

    var metadata = new VideoMetadata {
      TextEntries = [
        new("profile", "Advanced"),
        new("level", seq.Level.ToString()),
        new("interlaced", seq.Interlaced ? "1" : "0"),
      ],
      Streams = [new(0, MediaStreamKind.Video, _CODEC)],
    };

    return new(data, stream, metadata, seq.Interlaced);
  }

  private static int _FindStartCode(ReadOnlySpan<byte> span, int offset) {
    for (var i = Math.Max(0, offset); i <= span.Length - 4; ++i)
      if (span[i] == 0x00 && span[i + 1] == 0x00 && span[i + 2] == 0x01)
        return i;
    return -1;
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
  }
}
