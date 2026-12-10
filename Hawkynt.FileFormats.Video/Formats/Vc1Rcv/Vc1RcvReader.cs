using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Vc1Rcv;

/// <summary>Parses SMPTE 421M Annex L (RCV v1 and v2) headers and per-frame layers.</summary>
internal static class Vc1RcvReader {

  internal const byte MarkerV1 = 0x85;
  internal const byte MarkerV2 = 0xC5;
  internal const uint StructBSizeMarker = 0x0000000Cu;
  internal const int UnknownFrameCount = 0xFFFFFF;
  private const uint _MAX_STRUCT_C_SIZE = 64u;
  private const uint _MAX_DIMENSION = 16_384u;

  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("WMV3");

  internal static bool LooksLikeRcv(ReadOnlySpan<byte> header) {
    if (header.Length < 20)
      return false;

    var marker = header[3];
    if (marker is not (MarkerV1 or MarkerV2))
      return false;

    var structCSize = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
    if (structCSize is < 4u or > _MAX_STRUCT_C_SIZE)
      return false;

    var structAOffset = 8 + (int)structCSize;
    if (header.Length < structAOffset + 8)
      return false;

    var height = BinaryPrimitives.ReadUInt32LittleEndian(header[structAOffset..]);
    var width = BinaryPrimitives.ReadUInt32LittleEndian(header[(structAOffset + 4)..]);
    if (width is 0 or > _MAX_DIMENSION || height is 0 or > _MAX_DIMENSION)
      return false;

    if (marker == MarkerV2) {
      var markerOffset = structAOffset + 8;
      if (header.Length < markerOffset + 4)
        return false;
      if (BinaryPrimitives.ReadUInt32LittleEndian(header[markerOffset..]) != StructBSizeMarker)
        return false;
    }

    return true;
  }

  internal static Vc1RcvContainer FromSpan(ReadOnlySpan<byte> data)
    => _Open(data.ToArray());

  internal static Vc1RcvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  internal static IEnumerable<CodedPacket> ReadPackets(Vc1RcvContainer container) {
    var data = container.Data;
    var pos = container.DataOffset;
    var frameHeaderSize = container.IsVersion2 ? 8 : 4;
    long ordinal = 0;

    while (pos < data.Length) {
      if (pos + frameHeaderSize > data.Length)
        throw new InvalidDataException(
          $"VC-1 RCV frame {ordinal} header at byte {pos} is truncated ({data.Length - pos} bytes remaining, need {frameHeaderSize}).");

      var rawSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[pos..]);
      int frameSize;
      bool isKeyFrame;
      long? pts;

      if (container.IsVersion2) {
        isKeyFrame = (rawSize & 0x80000000u) != 0;
        frameSize = (int)(rawSize & 0x00FFFFFFu);
        var timestamp = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(pos + 4)..]);
        pts = timestamp;
        pos += 8;
      } else {
        isKeyFrame = ordinal == 0;
        if (rawSize > (uint)(data.Length - (pos + 4)))
          throw new InvalidDataException(
            $"VC-1 RCV frame {ordinal} at byte {pos} declares {rawSize} bytes, exceeding remaining {data.Length - (pos + 4)} bytes.");
        frameSize = (int)rawSize;
        pts = ordinal;
        pos += 4;
      }

      if (frameSize < 0 || pos + frameSize > data.Length)
        throw new InvalidDataException(
          $"VC-1 RCV frame {ordinal} at byte {pos} declares {frameSize} bytes, exceeding remaining {data.Length - pos} bytes.");

      yield return new(
        StreamIndex: 0,
        Data: data.Slice(pos, frameSize),
        PresentationTimestamp: pts,
        DecodeTimestamp: container.IsVersion2 ? pts : ordinal,
        IsKeyFrame: isKeyFrame);

      pos += frameSize;
      ++ordinal;
    }
  }

  private static Vc1RcvContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (!LooksLikeRcv(span))
      throw new InvalidDataException("The stream does not begin with a valid SMPTE 421M Annex L (RCV) sequence header.");

    var declaredFrames = span[0] | (span[1] << 8) | (span[2] << 16);
    var isV2 = span[3] == MarkerV2;
    var structCSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[4..]);
    var structC = span.Slice(8, structCSize).ToArray();

    var structAOffset = 8 + structCSize;
    var height = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[structAOffset..]);
    var width = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[(structAOffset + 4)..]);

    int dataOffset;
    Rational frameRate = default;
    Rational timeBase = default;
    var textEntries = new List<TextMetadataEntry>();

    if (isV2) {
      dataOffset = structAOffset + 8 + 4 + 12;
      if (span.Length < dataOffset)
        throw new InvalidDataException(
          $"VC-1 RCV v2 header requires {dataOffset} bytes, but only {span.Length} bytes are present.");

      var structBOffset = structAOffset + 12;
      var levelCbrBuf = BinaryPrimitives.ReadUInt32LittleEndian(span[structBOffset..]);
      var level = (int)(levelCbrBuf >> 29);
      var cbr = ((levelCbrBuf >> 28) & 1u) != 0;
      var fps = BinaryPrimitives.ReadUInt32LittleEndian(span[(structBOffset + 8)..]);

      if (fps is > 0 and < 0xFFFFFFFFu)
        frameRate = new Rational((int)fps, 1);

      timeBase = new Rational(1, 1000);
      textEntries.Add(new("rcv_version", "2"));
      textEntries.Add(new("level", level.ToString()));
      textEntries.Add(new("cbr", cbr ? "1" : "0"));
    } else {
      dataOffset = structAOffset + 8;
      textEntries.Add(new("rcv_version", "1"));
    }

    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecId = "WMV3",
      Width = width,
      Height = height,
      FrameRate = frameRate,
      TimeBase = timeBase,
      DeclaredFrameCount = declaredFrames == UnknownFrameCount ? null : declaredFrames,
      CodecPrivateData = structC,
    };

    var metadata = new VideoMetadata {
      TextEntries = textEntries,
      Streams = [new(0, MediaStreamKind.Video, _CODEC)],
    };

    return new(data, isV2, declaredFrames, dataOffset, stream, metadata);
  }
}
