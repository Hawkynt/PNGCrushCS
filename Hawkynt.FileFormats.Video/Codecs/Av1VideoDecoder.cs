using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using FileFormat.Avif.Codec;
using FileFormat.Codecs.DolbyVision;
using FileFormat.Core;
using FileFormat.Mj2;

namespace FileFormat.Codecs;

/// <summary>Decodes AV1 (AV1 Bitstream &amp; Decoding Process Specification) in all three profiles.</summary>
/// <remarks>
/// A packet is one temporal unit in the low-overhead format, with or without its temporal delimiter. The
/// decoder keeps the reference frames, so packets have to come in decoding order from a key frame on. It is
/// the decoder the AVIF reader uses; its specification is <c>Formats/Avif/SPEC.md</c> of the image package.
/// <para/>
/// The samples come out as decoded, film grain included: planar YUV at eight, ten or twelve bits, grey for
/// monochrome streams (<see cref="PixelFormat.Gray16"/> widened at twelve bits), and RGB for streams coded
/// with the identity matrix. Of a scalable stream the best layer of each temporal unit is shown. A packet
/// without a shown frame yields no picture, a damaged one is refused.
/// </remarks>
public sealed class Av1VideoDecoder : IVideoCodecDecoder<Av1VideoDecoder> {

  private static readonly CodecTag _TAG = CodecTag.FromCharacters("av01");

  private readonly Av1Decoder _decoder = new();

  private Av1VideoDecoder(MediaStreamInfo stream) {
    OpenWith(this._decoder, stream);
  }

  /// <summary>Hands a decoder the sequence header a container keeps beside the packets.</summary>
  internal static void OpenWith(Av1Decoder decoder, MediaStreamInfo stream) {
    // An MP4 file hands over its sample entry, Matroska the content of the av1C box alone.
    var entry = stream.CodecPrivateData.Span;
    var configuration = Mj2Container.SampleEntryBox(entry, "av1C", "av01")
      ?? Mj2Container.SampleEntryBox(entry, "av1C", "dav1")
      ?? (entry is [0x81, _, _, _, ..] ? entry.ToArray() : null);
    if (configuration is { Length: > 4 })
      decoder.Decode(configuration, 4, configuration.Length - 4);
  }

  public static string CodecName => "AV1";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(_TAG) || stream.CodecId is "av1" or "V_AV1")
      // Without its Dolby Vision metadata such a stream has wrong colours; DolbyVisionVideoDecoder takes it.
      && DolbyVisionConfiguration.Find(stream) is not { NeedsComposition: true };
  }

  public static Av1VideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("Expected an AV1 video stream.");
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var (data, offset) = MemoryMarshal.TryGetArray(packet.Data, out var segment)
      ? (segment.Array!, segment.Offset)
      : (packet.Data.ToArray(), 0);
    var pictures = this._decoder.Decode(data, offset, packet.Data.Length);
    if (pictures.Count == 0)
      return false;

    frame = ToRawImage(pictures[^1]);
    return true;
  }

  /// <summary>The picture as this package's frames carry pictures; see the class remarks for the layouts.</summary>
  internal static RawImage ToRawImage(Av1DecodeResult result) {
    var picture = result.Picture;
    var seq = result.Sequence;
    var depth = picture.BitDepth;
    var isRgb = picture.NumPlanes == 3 && seq.MatrixCoefficients == Av1MatrixCoefficients.Identity;
    var format = (picture.NumPlanes, isRgb, depth) switch {
      (1, _, 8) => PixelFormat.Gray8,
      (1, _, 10) => PixelFormat.Gray10,
      (1, _, _) => PixelFormat.Gray16,
      (_, true, 8) => PixelFormat.Rgb24,
      (_, true, _) => PixelFormat.Rgb48,
      _ => (picture.SubX[1], picture.SubY[1], depth) switch {
        (1, 1, 8) => PixelFormat.Yuv420P8,
        (1, 1, 10) => PixelFormat.Yuv420P10,
        (1, 1, _) => PixelFormat.Yuv420P12,
        (1, 0, 8) => PixelFormat.Yuv422P8,
        (1, 0, 10) => PixelFormat.Yuv422P10,
        (1, 0, _) => PixelFormat.Yuv422P12,
        (_, _, 8) => PixelFormat.Yuv444P8,
        (_, _, 10) => PixelFormat.Yuv444P10,
        _ => PixelFormat.Yuv444P12,
      },
    };

    return new() {
      Width = picture.Width,
      Height = picture.Height,
      Format = format,
      PixelData = isRgb ? _Interleaved(picture) : _Planar(picture, format == PixelFormat.Gray16),
      ColorInfo = RawImageColorInfo.FromCodePoints(
        (int)seq.ColorPrimaries, (int)seq.TransferCharacteristics, (int)seq.MatrixCoefficients, seq.ColorRange,
        seq.ChromaSamplePosition switch {
          Av1ChromaSamplePosition.Vertical => RawChromaLocation.Left,
          Av1ChromaSamplePosition.Colocated => RawChromaLocation.TopLeft,
          _ => RawChromaLocation.Unspecified,
        }),
    };
  }

  private static byte[] _Planar(Av1DecodedFrame picture, bool widened) {
    var sampleSize = picture.BitDepth > 8 ? 2 : 1;
    var length = 0;
    for (var plane = 0; plane < picture.NumPlanes; ++plane)
      length = checked(length + picture.Widths[plane] * picture.Heights[plane] * sampleSize);

    var result = new byte[length];
    var target = result.AsSpan();
    for (var plane = 0; plane < picture.NumPlanes; ++plane)
      for (var y = 0; y < picture.Heights[plane]; ++y) {
        var line = picture.Planes[plane].AsSpan(y * picture.Strides[plane], picture.Widths[plane]);
        if (sampleSize == 1)
          for (var x = 0; x < line.Length; ++x)
            target[x] = (byte)line[x];
        else if (widened)
          for (var x = 0; x < line.Length; ++x)
            BinaryPrimitives.WriteUInt16BigEndian(target[(2 * x)..], _Widen(line[x], picture.BitDepth));
        else
          for (var x = 0; x < line.Length; ++x)
            BinaryPrimitives.WriteInt16LittleEndian(target[(2 * x)..], line[x]);
        target = target[(line.Length * sampleSize)..];
      }

    return result;
  }

  /// <summary>Planes of the identity matrix hold green, blue and red.</summary>
  private static byte[] _Interleaved(Av1DecodedFrame picture) {
    var sampleSize = picture.BitDepth > 8 ? 2 : 1;
    var result = new byte[checked(picture.Width * picture.Height * 3 * sampleSize)];
    ReadOnlySpan<int> order = [2, 0, 1];
    for (var channel = 0; channel < 3; ++channel) {
      var plane = picture.Planes[order[channel]];
      var at = channel * sampleSize;
      for (var y = 0; y < picture.Height; ++y)
        foreach (var sample in plane.AsSpan(y * picture.Strides[order[channel]], picture.Width)) {
          if (sampleSize == 1)
            result[at] = (byte)sample;
          else
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(at), _Widen(sample, picture.BitDepth));
          at += 3 * sampleSize;
        }
    }

    return result;
  }

  private static ushort _Widen(int sample, int depth) => (ushort)((sample << (16 - depth)) | (sample >> (2 * depth - 16)));
}
