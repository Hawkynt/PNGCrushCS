using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Apv;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Advanced Professional Video (APV), RFC 9924: Samsung's intra-only, tile-based 8x8-transform
/// codec for professional recording and editing.
/// </summary>
/// <remarks>
/// <b>Sources.</b> The decoding process is RFC 9924, 5 to 7. The code is converted from the two
/// licence-compatible implementations of it: FFmpeg's <c>apv_decode.c</c> and <c>apv_dsp.c</c>
/// (LGPL-2.1-or-later; the tile walk, the scaling and the inverse transform) and OpenAPV's
/// <c>oapv_vlc.c</c> (BSD-3-Clause, the reference codec; the variable-length codes and the
/// coefficient syntax). See <c>Codecs/Apv/SPEC.md</c> and the notice beside it.
/// <para/>
/// <b>Measured.</b> Every frame of the thirteen OpenAPV decoder conformance streams, of FFmpeg's FATE
/// <c>apv/</c> samples and of an OpenAPV-encoded stream for each of the seven RFC 9924 profiles was
/// decoded here, by FFmpeg and by OpenAPV's <c>oapv_app_dec</c>, and compared sample for sample on the
/// planes: all three agree exactly, everywhere.
/// <para/>
/// <b>What comes out.</b> One picture per access unit: the primary frame, cropped to the frame size.
/// 4:0:0 is <see cref="PixelFormat.Gray10"/> at ten bits and <see cref="PixelFormat.Gray16"/> above;
/// 4:2:2 and 4:4:4 are the planar YUV formats of their depth, the samples exactly as decoded — 11, 13 and
/// 15 bits, which no profile uses and no planar format stores, are widened into the sixteen-bit one;
/// 4:4:4:4 is <see cref="PixelFormat.Rgba64"/> through the header's colour matrix, alpha widened.
/// <para/>
/// <b>What is left out, and what refuses.</b> Non-primary, preview, depth and alpha frames (PBU types 2,
/// 25, 26 and 27), access unit information, metadata and filler are read past: they describe or
/// accompany the primary picture and are not it, which is FFmpeg's behaviour too;
/// <see cref="ApvMetadata.Read"/> lists the metadata of a packet. A PBU whose
/// reserved byte is set is ignored as RFC 9924, 5.3.3 requires. Refused by name: an access unit
/// without a primary frame or with more than one, a reserved chroma format or bit depth, OpenAPV's
/// companded 16C12 profiles (they set reserved <c>frame_info()</c> bits), and every structural
/// inconsistency — sizes that do not fit, a tile index out of place, a coefficient out of range, a
/// codeword running past its tile component.
/// </remarks>
public sealed class ApvVideoDecoder : IVideoCodecDecoder<ApvVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("apv1");

  private ApvVideoDecoder() { }

  public static string CodecName => "Advanced Professional Video (APV)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(_Tag) || stream.CodecId is "apv" or "V_APV");
  }

  /// <summary>
  /// Builds a decoder. An APV stream needs no configuration: every frame restates its size, format,
  /// quantisation and tiling, and the MP4 <c>apvC</c> record only summarises them.
  /// </summary>
  public static ApvVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("APV is a video codec; this stream is not video.");

    return new();
  }

  /// <summary>Decodes one access unit into its primary picture.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var picture = DecodePrimary(packet.Data.Span, out var header);
    frame = ToRawImage(picture, header);
    return true;
  }

  /// <summary>Decodes the primary frame of an access unit as far as its planes.</summary>
  internal static ApvPicture DecodePrimary(ReadOnlySpan<byte> accessUnit, out ApvFrameHeader header) {
    ApvPbu? primary = null;
    foreach (var unit in ApvAccessUnit.Split(accessUnit)) {
      if (unit.Type != ApvPbu.PRIMARY_FRAME)
        continue;

      if (primary != null)
        throw new InvalidDataException("An APV access unit carries a second primary frame; RFC 9924, 5.3.1 allows exactly one.");

      primary = unit;
    }

    if (primary is not { } found)
      throw new InvalidDataException("An APV access unit carries no primary frame (PBU type 1), so there is no picture to decode.");

    return ApvFrameDecoder.Decode(accessUnit.Slice(found.Offset, found.Length), out header);
  }

  /// <summary>
  /// Decodes every frame an access unit carries — primary, non-primary, preview, depth and alpha — with
  /// the PBU each came from, and collects its metadata payloads.
  /// </summary>
  internal static List<(ApvPbu Unit, ApvFrameHeader Header, ApvPicture Picture)> DecodeAll(
    ReadOnlySpan<byte> accessUnit, out List<(int GroupId, ApvMetadataPayload Payload)> metadata) {
    var frames = new List<(ApvPbu, ApvFrameHeader, ApvPicture)>();
    metadata = [];
    foreach (var unit in ApvAccessUnit.Split(accessUnit)) {
      var payload = accessUnit.Slice(unit.Offset, unit.Length);
      if (unit.IsFrame) {
        var picture = ApvFrameDecoder.Decode(payload, out var header);
        frames.Add((unit, header, picture));
      } else if (unit.Type == ApvPbu.METADATA)
        foreach (var item in ApvMetadata.Parse(payload))
          metadata.Add((unit.GroupId, item));
    }

    return frames;
  }

  /// <summary>The picture as this package's frames carry pictures; see the class remarks for the layouts.</summary>
  internal static RawImage ToRawImage(ApvPicture picture, ApvFrameHeader header) {
    var colour = header.ColorDescriptionPresent
      ? RawImageColorInfo.FromCodePoints(header.ColorPrimaries, header.TransferCharacteristics, header.MatrixCoefficients, header.FullRange)
      : null;
    var depth = picture.BitDepth;

    if (picture.ChromaFormatIdc == 4)
      return new() {
        Width = picture.Width, Height = picture.Height, Format = PixelFormat.Rgba64,
        PixelData = ApvColour.ToRgba64(picture, header.MatrixCoefficients, header.FullRange), ColorInfo = colour,
      };

    if (picture.ChromaFormatIdc == 0) {
      var grey = picture.Cropped(0);
      var bytes = new byte[grey.Length * 2];
      for (var i = 0; i < grey.Length; ++i)
        if (depth == 10)
          BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), grey[i]);
        else
          BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), ApvColour.Widen(grey[i], depth));

      return new() {
        Width = picture.Width, Height = picture.Height, Format = depth == 10 ? PixelFormat.Gray10 : PixelFormat.Gray16,
        PixelData = bytes, ColorInfo = colour,
      };
    }

    var fourTwoTwo = picture.ChromaFormatIdc == 2;
    var (format, stored) = depth switch {
      10 => (fourTwoTwo ? PixelFormat.Yuv422P10 : PixelFormat.Yuv444P10, false),
      12 => (fourTwoTwo ? PixelFormat.Yuv422P12 : PixelFormat.Yuv444P12, false),
      14 => (fourTwoTwo ? PixelFormat.Yuv422P14 : PixelFormat.Yuv444P14, false),
      16 => (fourTwoTwo ? PixelFormat.Yuv422P16 : PixelFormat.Yuv444P16, false),
      _ => (fourTwoTwo ? PixelFormat.Yuv422P16 : PixelFormat.Yuv444P16, true),
    };

    var data = picture.ToPlanarLittleEndian();
    if (stored)
      for (var i = 0; i < data.Length; i += 2)
        BinaryPrimitives.WriteUInt16LittleEndian(
          data.AsSpan(i), ApvColour.Widen(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i)), depth));

    return new() { Width = picture.Width, Height = picture.Height, Format = format, PixelData = data, ColorInfo = colour };
  }
}
