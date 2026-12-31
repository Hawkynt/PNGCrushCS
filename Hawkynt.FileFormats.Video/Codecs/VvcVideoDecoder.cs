using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.H266;
using FileFormat.Core;
using FileFormat.Mj2;

namespace FileFormat.Codecs;

/// <summary>Decodes H.266 / VVC, ITU-T H.266 | ISO/IEC 23090-3, range extensions and several layers included.</summary>
/// <remarks>
/// A packet is one access unit, either as a byte stream (Annex B) or with a length before every NAL unit as MP4 and
/// Matroska store it. Pictures come out in output order, so a packet may yield none and the rest arrives with
/// <see cref="Flush"/>.
/// <para/>
/// The samples come out as decoded and cropped to the conformance window: planar YUV at the depth of the stream, grey
/// for monochrome streams (<see cref="PixelFormat.Gray16"/> widened beyond ten bits), and RGB for streams coded with
/// the identity matrix. Depths without a layout of their own (11, 13 and 15 bits) are shifted up by one. Of a stream
/// with several layers the highest output layer is shown. A damaged packet is refused.
/// </remarks>
public sealed class VvcVideoDecoder : IVideoCodecDecoder<VvcVideoDecoder> {

  private static readonly CodecTag[] _TAGS = [
    CodecTag.FromCharacters("vvc1"),
    CodecTag.FromCharacters("vvi1"),
    CodecTag.FromCharacters("H266"),
  ];

  private readonly H266DecoderConfiguration? _configuration;
  private readonly H266Decoder _decoder = new();
  private readonly Queue<RawImage> _ready = [];

  private VvcVideoDecoder(MediaStreamInfo stream) {
    // An MP4 file hands over its sample entry, Matroska the content of the vvcC box without version and flags.
    var data = stream.CodecPrivateData.Span;
    var box = Mj2Container.SampleEntryBox(data, "vvcC", "vvc1") ?? Mj2Container.SampleEntryBox(data, "vvcC", "vvi1");
    if (box is { Length: > 4 })
      this._configuration = H266DecoderConfiguration.Read(box.AsSpan(4));
    else if (data is [>= 0xF8, ..])
      this._configuration = H266DecoderConfiguration.Read(data);
    else if (H266NalUnit.LooksLikeAnnexB(data))
      this._decoder.Decode(H266NalUnit.SplitAnnexB(data));

    if (this._configuration != null)
      this._decoder.Decode(this._configuration.Units);
  }

  public static string CodecName => "H.266/VVC (ITU-T H.266 | ISO/IEC 23090-3)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (Array.Exists(_TAGS, tag => stream.Codec.EqualsIgnoringCase(tag)) || stream.CodecId is "vvc" or "V_MPEGI/ISO/VVC");
  }

  public static VvcVideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("Expected an H.266 video stream.");

    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (this._configuration == null && !data.IsEmpty && !H266NalUnit.LooksLikeAnnexB(data))
      throw new InvalidDataException("An H.266 packet has no start code, and the container says nothing of the lengths it may hold instead.");

    this._decoder.Decode(
      this._configuration != null
        ? H266NalUnit.SplitLengthPrefixed(data, this._configuration.LengthSize)
        : H266NalUnit.SplitAnnexB(data));
    this._Collect();
    return this._ready.TryDequeue(out frame!);
  }

  public IEnumerable<RawImage> Flush() {
    this._decoder.Flush();
    this._Collect();
    while (this._ready.TryDequeue(out var picture))
      yield return picture;
  }

  private void _Collect() {
    while (this._decoder.TryTakePicture(out var picture))
      if (this._decoder.HighestOutputLayer < 0 || picture.LayerId == this._decoder.HighestOutputLayer)
        this._ready.Enqueue(_ToRawImage(picture));
  }

  private static RawImage _ToRawImage(H266Picture picture) {
    var sps = picture.Sps;
    var depth = sps.BitDepth;
    var isGrey = picture.Planes.Length == 1;
    var isRgb = !isGrey && sps is { Matrix: 0, ShiftX: 0, ShiftY: 0 };
    var named = depth is 11 or 13 or 15 ? depth + 1 : depth;
    var format = isGrey
      ? depth switch { 8 => PixelFormat.Gray8, 10 => PixelFormat.Gray10, _ => PixelFormat.Gray16 }
      : isRgb
        ? depth == 8 ? PixelFormat.Rgb24 : PixelFormat.Rgb48
        : _PlanarFormat(sps.ShiftX + sps.ShiftY, named);
    var crop = picture.Pps.Cropping;
    return new() {
      Width = picture.Pps.Width - crop.Left - crop.Right,
      Height = picture.Pps.Height - crop.Top - crop.Bottom,
      Format = format,
      PixelData = isRgb ? _Interleaved(picture) : _Planar(picture, format == PixelFormat.Gray16, named - depth),
      ColorInfo = RawImageColorInfo.FromCodePoints(
        sps.ColourPrimaries, sps.Transfer, sps.Matrix, sps.IsFullRange,
        sps.ChromaLocation switch {
          0 => RawChromaLocation.Left,
          1 => RawChromaLocation.Center,
          2 => RawChromaLocation.TopLeft,
          3 => RawChromaLocation.Top,
          4 => RawChromaLocation.BottomLeft,
          5 => RawChromaLocation.Bottom,
          _ => RawChromaLocation.Unspecified,
        }),
    };
  }

  private static PixelFormat _PlanarFormat(int halvings, int depth) => (halvings, depth) switch {
    (2, 8) => PixelFormat.Yuv420P8,
    (2, 9) => PixelFormat.Yuv420P9,
    (2, 10) => PixelFormat.Yuv420P10,
    (2, 12) => PixelFormat.Yuv420P12,
    (2, 14) => PixelFormat.Yuv420P14,
    (2, _) => PixelFormat.Yuv420P16,
    (1, 8) => PixelFormat.Yuv422P8,
    (1, 9) => PixelFormat.Yuv422P9,
    (1, 10) => PixelFormat.Yuv422P10,
    (1, 12) => PixelFormat.Yuv422P12,
    (1, 14) => PixelFormat.Yuv422P14,
    (1, _) => PixelFormat.Yuv422P16,
    (_, 8) => PixelFormat.Yuv444P8,
    (_, 9) => PixelFormat.Yuv444P9,
    (_, 10) => PixelFormat.Yuv444P10,
    (_, 12) => PixelFormat.Yuv444P12,
    (_, 14) => PixelFormat.Yuv444P14,
    _ => PixelFormat.Yuv444P16,
  };

  private static byte[] _Planar(H266Picture picture, bool isWidened, int shift) {
    var depth = picture.Sps.BitDepth;
    var sampleSize = depth > 8 ? 2 : 1;
    var length = 0;
    for (var plane = 0; plane < picture.Planes.Length; ++plane) {
      var (_, _, width, height) = _Visible(picture, plane);
      length = checked(length + width * height * sampleSize);
    }

    var result = new byte[length];
    var target = result.AsSpan();
    for (var plane = 0; plane < picture.Planes.Length; ++plane) {
      var (left, top, width, height) = _Visible(picture, plane);
      for (var y = 0; y < height; ++y, target = target[(width * sampleSize)..]) {
        var line = picture.Planes[plane].AsSpan((top + y) * picture.Widths[plane] + left, width);
        if (sampleSize == 1)
          for (var x = 0; x < line.Length; ++x)
            target[x] = (byte)line[x];
        else if (isWidened)
          for (var x = 0; x < line.Length; ++x)
            BinaryPrimitives.WriteUInt16BigEndian(target[(2 * x)..], _Widen(line[x], depth));
        else
          for (var x = 0; x < line.Length; ++x)
            BinaryPrimitives.WriteUInt16LittleEndian(target[(2 * x)..], (ushort)(line[x] << shift));
      }
    }

    return result;
  }

  /// <summary>Planes of the identity matrix hold green, blue and red.</summary>
  private static byte[] _Interleaved(H266Picture picture) {
    var depth = picture.Sps.BitDepth;
    var sampleSize = depth > 8 ? 2 : 1;
    var (left, top, width, height) = _Visible(picture, 0);
    var result = new byte[checked(width * height * 3 * sampleSize)];
    ReadOnlySpan<int> order = [2, 0, 1];
    for (var channel = 0; channel < 3; ++channel) {
      var plane = picture.Planes[order[channel]];
      var at = channel * sampleSize;
      for (var y = 0; y < height; ++y)
        foreach (var sample in plane.AsSpan((top + y) * picture.Widths[0] + left, width)) {
          if (sampleSize == 1)
            result[at] = (byte)sample;
          else
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(at), _Widen(sample, depth));
          at += 3 * sampleSize;
        }
    }

    return result;
  }

  /// <summary>The part of a plane inside the conformance window.</summary>
  private static (int Left, int Top, int Width, int Height) _Visible(H266Picture picture, int plane) {
    var crop = picture.Pps.Cropping;
    var (shiftX, shiftY) = plane == 0 ? (0, 0) : (picture.Sps.ShiftX, picture.Sps.ShiftY);
    var left = crop.Left >> shiftX;
    var top = crop.Top >> shiftY;
    return (left, top, picture.Widths[plane] - left - (crop.Right >> shiftX), picture.Heights[plane] - top - (crop.Bottom >> shiftY));
  }

  private static ushort _Widen(int sample, int depth) => (ushort)((sample << (16 - depth)) | (sample >> (2 * depth - 16)));
}
