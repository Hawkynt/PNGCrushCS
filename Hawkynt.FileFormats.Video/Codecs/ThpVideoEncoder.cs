using System;
using System.IO;
using FileFormat.Codecs.Thp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes the pictures of THP and MTH films with the image package's JPEG encoder.</summary>
/// <remarks>
/// 4:2:0 at JPEG quality 90 with Huffman tables made for each picture, in the order of markers the films have.
/// Pictures in full-range BT.601 4:2:0 are coded as they are, all others converted first. Lossy by construction.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class ThpVideoEncoder : IVideoCodecEncoder<ThpVideoEncoder> {

  private readonly MediaStreamInfo _stream;

  private ThpVideoEncoder(MediaStreamInfo stream) => this._stream = new() {
    Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec, CodecId = ThpVideoDecoder.CodecId,
    TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
    Width = stream.Width, Height = stream.Height, BitsPerPixel = 12, Language = stream.Language, Name = stream.Name,
  };

  public static string CodecName => ThpVideoDecoder.CodecName;
  public static CodecTag Codec => ThpVideoDecoder.Tag;
  public static bool Accepts(MediaStreamInfo stream) => ThpVideoDecoder.Accepts(stream);

  public static ThpVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("THP can only encode a video stream.");
    if (stream.Width < 1 || stream.Height < 1 || (long)stream.Width * stream.Height > ThpPicture.MaximumPixels
        || stream.Width > ushort.MaxValue || stream.Height > ushort.MaxValue)
      throw new NotSupportedException($"THP cannot encode a picture of {stream.Width}x{stream.Height}.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException($"The picture size is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");

    var yuv = frame is { Format: PixelFormat.Yuv420P8, ColorInfo: { Range: RawColorRange.Full, Matrix: RawMatrixCoefficients.Bt601 } }
      ? frame
      : FastRawImageConverter.Convert(frame, PixelFormat.Yuv420P8, ThpPicture.Color);
    packet = new(
      this._stream.Index,
      ThpPicture.Encode(yuv.PixelData, frame.Width, frame.Height),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }
}
