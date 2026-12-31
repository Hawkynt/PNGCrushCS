using System;
using System.IO;
using FileFormat.Codecs.JpegXs;
using FileFormat.Core;
using FileFormat.JpegXs;

namespace FileFormat.Codecs;

/// <summary>Decodes JPEG XS pictures (ISO/IEC 21122) as transport streams, MXF and MP4 carry them, at their own depth and sub-sampling.</summary>
/// <remarks>
/// A packet is a codestream, or two of them for the fields of an interlaced picture, which are woven into one with the
/// top field first unless the container names the other order. Pictures are coded on their own, or in the TDC profiles as
/// the difference to the one before; those build up over a few pictures when a stream is entered in its middle.
/// <para/>
/// What a codestream leaves open the container's description settles: whether 4:4:4 components are RGB or YCbCr, and the
/// colours. Without one they are YCbCr of BT.709 in limited range.
/// <para/>
/// There is no encoder: coding JPEG XS is covered by the patents of a licensing pool.
/// </remarks>
public sealed class JpegXsVideoDecoder : IVideoCodecDecoder<JpegXsVideoDecoder> {

  /// <summary>The largest picture taken from a packet whose container states a smaller one or none.</summary>
  internal const long MAXIMUM_UNSTATED_PIXELS = 1L << 24;

  private readonly JpegXsSequence _sequence;
  private readonly bool _bottomFieldFirst;
  private readonly bool _knowsColours;
  private readonly long _maximumPixels;

  private JpegXsVideoDecoder(MediaStreamInfo stream) {
    var info = JpegXsVideoInfo.Of(stream);
    this._sequence = new(info?.ColorInfo ?? new RawImageColorInfo { Range = RawColorRange.Limited }, info?.NamesRgb == true);
    this._knowsColours = info?.ColorInfo != null;
    this._bottomFieldFirst = info?.Fields == JpegXsFields.BottomFirst;
    this._maximumPixels = Math.Max((long)stream.Width * stream.Height, MAXIMUM_UNSTATED_PIXELS);
  }

  public static string CodecName => "JPEG XS";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(JpegXsVideoInfo.Codec) || stream.CodecId == "jpegxs");
  }

  public static JpegXsVideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("Expected a JPEG XS video stream.");
    return new(stream);
  }

  /// <exception cref="InvalidDataException">The packet is damaged or cut off.</exception>
  /// <exception cref="NotSupportedException">The picture is larger than the stream states, or has components without defined colours.</exception>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    if (packet.Data.IsEmpty)
      return false;

    var codestreams = JpegXsPicture.Split(packet.Data);
    var (width, height) = (codestreams[0].Info.Width, codestreams[0].Info.Height * codestreams.Length);
    if ((long)width * height > this._maximumPixels)
      throw new NotSupportedException($"A JPEG XS picture of {width}x{height} is larger than the stream states.");

    var picture = this._sequence.Decode(codestreams[0].Data);
    if (codestreams.Length == 2) {
      var second = this._sequence.Decode(codestreams[1].Data);
      picture = this._bottomFieldFirst ? _Weave(second, picture) : _Weave(picture, second);
    }

    // The limited range that is assumed without a description is that of YCbCr.
    if (!this._knowsColours && picture.ColorModel != JpegXsColorModel.YCbCr)
      picture = picture with { ColorInfo = null };
    frame = JpegXsFile.ToRawImage(picture);
    return true;
  }

  private static JpegXsFile _Weave(JpegXsFile top, JpegXsFile bottom) {
    var planes = new ushort[top.Planes.Length][];
    for (var i = 0; i < planes.Length; ++i) {
      ushort[] upper = top.Planes[i], lower = bottom.Planes[i];
      var width = (top.ColorModel == JpegXsColorModel.Bayer ? top.Width / 2 : top.Width) / top.Components[i].SubsamplingX;
      planes[i] = new ushort[2 * upper.Length];
      for (var at = 0; at < upper.Length; at += width) {
        upper.AsSpan(at, width).CopyTo(planes[i].AsSpan(2 * at));
        lower.AsSpan(at, width).CopyTo(planes[i].AsSpan(2 * at + width));
      }
    }

    return top with { Height = 2 * top.Height, Planes = planes };
  }
}
