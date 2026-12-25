using System;
using System.IO;
using FileFormat.Codecs.Vmix;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes vMix Video (<c>VMX1</c>): 8-bit 4:2:2 intra pictures at the best quality byte, in the header
/// form with a DC shift that the newer vMix samples use.
/// </summary>
/// <remarks>
/// See <see cref="VmixEncoder"/>. FFmpeg has no vMix encoder, so this one is this package's own; FFmpeg's
/// decoder is the oracle that reads what it writes. Lossy by construction, as the format is. The picture
/// must be an even number of samples wide: the decoder codes chroma over half the luma width rounded
/// down, so an odd width leaves the last chroma column uncoded.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class VmixVideoEncoder : IVideoCodecEncoder<VmixVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly VmixEncoder _encoder;

  private VmixVideoEncoder(MediaStreamInfo requested) {
    this._encoder = new(requested.Width, requested.Height);
    this._stream = new() {
      Index = requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = VmixVideoDecoder.Tag,
      Handler = VmixVideoDecoder.Tag,
      TimeBase = requested.TimeBase,
      FrameRate = requested.FrameRate,
      DeclaredFrameCount = requested.DeclaredFrameCount,
      Width = requested.Width,
      Height = requested.Height,
      BitsPerPixel = 16,
      Language = requested.Language,
      Name = requested.Name,
    };
  }

  public static string CodecName => VmixVideoDecoder.CodecName;
  public static CodecTag Codec => VmixVideoDecoder.Tag;

  public static VmixVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("vMix Video can only encode a video stream.");
    if (stream.Width < 2 || stream.Width % 2 != 0 || stream.Height <= 0 || stream.Width > 16384 || stream.Height > 16384
        || (long)stream.Width * stream.Height > VmixVideoDecoder.MaximumArea)
      throw new NotSupportedException(
        $"vMix Video codes chroma over half the luma width, so a picture must be a positive even number of samples wide; stream {stream.Index} states {stream.Width}x{stream.Height}.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException($"vMix Video geometry is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");

    var yuv = frame.Format == PixelFormat.Yuv422P8 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Yuv422P8);
    var (chromaWidth, chromaHeight) = yuv.GetPlaneDimensions(1);
    var data = this._encoder.Encode(yuv.GetPlaneData(0).ToArray(), yuv.GetPlaneData(1).ToArray(), yuv.GetPlaneData(2).ToArray(), chromaWidth, chromaHeight);
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp,
      Duration: 1, IsKeyFrame: true);
    return true;
  }
}
