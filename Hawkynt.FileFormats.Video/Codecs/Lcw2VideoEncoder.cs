using System;
using System.IO;
using FileFormat.Codecs.Lcw2;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes LEAD MCMW 2.0 (LCW2) intra pictures: 4:2:0 colour or 8-bit grey, quality 2.</summary>
/// <remarks>
/// Writes what the vendor's encoder filter writes for a BGR24 DIB: the codec's own luma weighting
/// of the DIB bytes, colour differences point-sampled at the even positions of the coded grid,
/// five 9/7 levels and the base step of quality setting 2. See Codecs/Lcw2/LCW2.md.
/// </remarks>
// Checked against the vendor's LCMW2.dll under Wine and OpenJPEG; neither runs in CI.
[VerifiedBy(ConformanceOracle.None)]
public sealed class Lcw2VideoEncoder : IVideoCodecEncoder<Lcw2VideoEncoder> {

  private static readonly CodecTag _codec = CodecTag.FromCharacters("LCW2");

  // The codec's forward luma and colour-difference weights, applied to the DIB's bytes in order.
  private const float _FIRST_TO_LUMA = 0.299f;
  private const float _MIDDLE_TO_LUMA = 0.587f;
  private const float _LAST_TO_LUMA = 0.114f;
  private const float _LAST_TO_CB = 0.5643340945f;
  private const float _FIRST_TO_CR = 0.7132667899f;

  /// <summary>The vendor filter's default quality setting.</summary>
  private const int _QUALITY = 2;

  private readonly Lcw2Parameters _parameters;
  private readonly MediaStreamInfo _stream;

  private Lcw2VideoEncoder(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Width <= 0 || stream.Height <= 0
        || stream.Width > Lcw2Parameters.MaximumAxis || stream.Height > Lcw2Parameters.MaximumAxis
        || (long)stream.Width * stream.Height > Lcw2Parameters.MaximumPixels)
      throw new NotSupportedException("LCW2 requires video dimensions within the bounded frame profile.");

    var grey = stream.BitsPerPixel == 8;
    this._parameters = new(stream.Width, stream.Height, grey ? 8 : 24, grey ? 1 : 2, _QUALITY);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _codec, Handler = _codec,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height,
      BitsPerPixel = this._parameters.BitsPerPixel,
      CodecPrivateData = this._parameters.ToFormat(stream.Width * stream.Height * this._parameters.Components),
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => Lcw2VideoDecoder.CodecName;
  public static CodecTag Codec => _codec;
  public static Lcw2VideoEncoder Create(MediaStreamInfo stream) => new(stream);
  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var parameters = this._parameters;
    var width = parameters.Width;
    var height = parameters.Height;
    if (frame.Width != width || frame.Height != height)
      throw new InvalidDataException($"LCW2 geometry is fixed at {width}x{height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("LCW2 frame pixel data is truncated.");

    var planes = parameters.Components == 1 ? _GreyPlanes(frame, width, height) : _ColourPlanes(frame, width, height, parameters);
    var data = Lcw2Codestream.Encode(parameters, planes);
    packet = new(this._stream.Index, data, presentationTimestamp, presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private static float[][] _GreyPlanes(RawImage frame, int width, int height) {
    if (frame.Format != PixelFormat.Gray8)
      throw new NotSupportedException("An 8-bit LCW2 stream codes Gray8 frames.");

    var plane = new float[width * height];
    for (var y = 0; y < height; ++y) {
      var source = (height - 1 - y) * width;
      for (var x = 0; x < width; ++x)
        plane[y * width + x] = frame.PixelData[source + x] - 128;
    }

    return [plane];
  }

  private static float[][] _ColourPlanes(RawImage frame, int width, int height, Lcw2Parameters parameters) {
    var rgb = frame.ToRgb24();
    var factor = parameters.ChromaFactor;
    var chromaWidth = parameters.ChromaWidth;
    var luma = new float[width * height];
    var cb = new float[chromaWidth * parameters.ChromaHeight];
    var cr = new float[cb.Length];

    for (var y = 0; y < height; ++y) {
      var source = (height - 1 - y) * width;
      for (var x = 0; x < width; ++x) {
        var pixel = 3 * (source + x);
        float blue = rgb[pixel + 2] - 128;
        float green = rgb[pixel + 1] - 128;
        float red = rgb[pixel] - 128;
        var l = blue * _FIRST_TO_LUMA + green * _MIDDLE_TO_LUMA + red * _LAST_TO_LUMA;
        luma[y * width + x] = l;
        if (y % factor != 0 || x % factor != 0)
          continue;

        var chroma = y / factor * chromaWidth + x / factor;
        cb[chroma] = (red - l) * _LAST_TO_CB;
        cr[chroma] = (blue - l) * _FIRST_TO_CR;
      }
    }

    return [luma, cb, cr];
  }
}
