using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg2000;

namespace FileFormat.Codecs;

/// <summary>Encodes independent lossless JPEG 2000 codestreams under the IPJ2 FourCC.</summary>
// The vendor decoder has not been exercised; do not claim a measured oracle yet.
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
    if (frame.Format is not (PixelFormat.Gray8 or PixelFormat.Rgb24))
      throw new NotSupportedException("IPJ2 encoding supports Gray8 and RGB24 only.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("IPJ2 frame pixel data is truncated.");

    var image = Jpeg2000File.FromRawImage(frame) with { DecompositionLevels = 5 };
    var bytes = Jpeg2000Writer.ToCodestreamBytes(image);
    packet = new(this._stream.Index, bytes, presentationTimestamp, presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}
