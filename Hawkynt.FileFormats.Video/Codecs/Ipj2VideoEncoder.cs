using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg2000;

namespace FileFormat.Codecs;

/// <summary>Encodes independent lossless JPEG 2000 codestreams under the IPJ2 FourCC.</summary>
// The vendor driver (jp2avi.dll under Wine) decodes this output exactly; it cannot run in CI, so no oracle is claimed.
[VerifiedBy(ConformanceOracle.None)]
public sealed class Ipj2VideoEncoder : IVideoCodecEncoder<Ipj2VideoEncoder> {

  private static readonly CodecTag _codec = CodecTag.FromCharacters("IPJ2");
  private readonly MediaStreamInfo _stream;

  private Ipj2VideoEncoder(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Width <= 0 || stream.Height <= 0
        || stream.Width > Ipj2VideoDecoder.MaximumAxis || stream.Height > Ipj2VideoDecoder.MaximumAxis
        || (long)stream.Width * stream.Height > Ipj2VideoDecoder.MaximumPixels)
      throw new NotSupportedException("IPJ2 requires video dimensions within the bounded frame profile.");

    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _codec, Handler = _codec,
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 24,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => Ipj2VideoDecoder.CodecName;
  public static CodecTag Codec => _codec;
  public static Ipj2VideoEncoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException("IPJ2 frame geometry changed.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("IPJ2 frame pixel data is truncated.");

    if (frame.Format is PixelFormat.Rgba32 or PixelFormat.Bgra32 or PixelFormat.Argb32) {
      var rgba = frame.ToRgba32();
      for (var i = 3; i < frame.Width * frame.Height * 4; i += 4)
        if (rgba[i] != byte.MaxValue)
          throw new NotSupportedException("IPJ2 encoding refuses non-opaque alpha.");
    } else if (frame.Format is not (PixelFormat.Gray8 or PixelFormat.Rgb24 or PixelFormat.Bgr24))
      throw new NotSupportedException("IPJ2 encoding requires Gray8 or eight-bit packed RGB, without transparency.");

    var color = frame.Format != PixelFormat.Gray8;
    var pixels = color ? frame.ToRgb24() : frame.PixelData;
    var image = new Jpeg2000File {
      Width = frame.Width, Height = frame.Height, ComponentCount = color ? 3 : 1,
      BitsPerComponent = 8, DecompositionLevels = 5,
      PixelData = pixels.AsSpan(0, checked(frame.Width * frame.Height * (color ? 3 : 1))).ToArray(),
    };
    var bytes = Jpeg2000Writer.ToCodestreamBytes(image);
    packet = new(this._stream.Index, bytes, presentationTimestamp, presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}
