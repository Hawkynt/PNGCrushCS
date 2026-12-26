using System;
using System.IO;
using FileFormat.Codecs.Aic;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes progressive Apple Intermediate Codec (<c>icod</c>) pictures, 8-bit 4:2:0.</summary>
/// <remarks>
/// See <see cref="AicEncoder"/>. FFmpeg has no AIC encoder and Apple's is the only other, so this one is
/// this package's own; FFmpeg's decoder is the oracle that reads what it writes. Lossy by construction:
/// AIC is a quantised DCT codec with no lossless form. Field-interleaved coding is read but not written.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class AicVideoEncoder : IVideoCodecEncoder<AicVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly AicEncoder _encoder;

  private AicVideoEncoder(MediaStreamInfo requested) {
    this._encoder = new(requested.Width, requested.Height);
    this._stream = new() {
      Index = requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = AicVideoDecoder.Tag,
      Handler = AicVideoDecoder.Tag,
      TimeBase = requested.TimeBase,
      FrameRate = requested.FrameRate,
      DeclaredFrameCount = requested.DeclaredFrameCount,
      Width = requested.Width,
      Height = requested.Height,
      BitsPerPixel = 12,
      Language = requested.Language,
      Name = requested.Name,
      CodecPrivateData = QuickTimeSampleEntry.Visual("icod", requested.Width, requested.Height, 24, "Apple Intermediate Codec"),
    };
  }

  public static string CodecName => AicVideoDecoder.CodecName;
  public static CodecTag Codec => AicVideoDecoder.Tag;

  public static AicVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("The Apple Intermediate Codec can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width > AicVideoDecoder.MaximumSide || stream.Height > AicVideoDecoder.MaximumSide)
      throw new NotSupportedException($"The Apple Intermediate Codec is read here up to 8192 samples a side; stream {stream.Index} states {stream.Width}x{stream.Height}.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException($"AIC geometry is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");

    var yuv = frame.Format == PixelFormat.Yuv420P8 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Yuv420P8);
    var (chromaWidth, chromaHeight) = yuv.GetPlaneDimensions(1);
    var data = this._encoder.Encode(yuv.GetPlaneData(0).ToArray(), yuv.GetPlaneData(1).ToArray(), yuv.GetPlaneData(2).ToArray(), chromaWidth, chromaHeight);
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp,
      Duration: 1, IsKeyFrame: true);
    return true;
  }
}
