using System;
using System.IO;
using FileFormat.Codecs.Mdec;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes pictures for the PlayStation's motion decoder (MDEC), as bitstream version 2.</summary>
/// <remarks>
/// This package's own, FFmpeg having no MDEC encoder; FFmpeg's decoder is the oracle that reads what
/// this writes. A picture the console can show is held to what its drive delivers at double speed while
/// one sector in eight carries sound: each gets the finest quantiser scale that fits. A picture larger
/// than 640x512 no console plays, and it is written at scale 2. Lossy by construction.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class MdecVideoEncoder : IVideoCodecEncoder<MdecVideoEncoder> {

  private const int _LARGEST_WIDTH = 640, _LARGEST_HEIGHT = 512;
  private const int _SCALE_OF_LARGE_PICTURES = 2;
  private const int _SECTORS_PER_SECOND = 150, _BYTES_PER_SECTOR = 2016;

  private readonly MediaStreamInfo _stream;
  private readonly MdecPictureWriter _writer;
  private readonly int _finest, _limit;

  private MdecVideoEncoder(MediaStreamInfo requested) {
    var rate = requested.FrameRate.IsKnown ? requested.FrameRate : new Rational(15, 1);
    this._stream = new() {
      Index = requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = Codec,
      Handler = Codec,
      TimeBase = requested.TimeBase.IsKnown ? requested.TimeBase : new Rational(rate.Denominator, rate.Numerator),
      FrameRate = rate,
      DeclaredFrameCount = requested.DeclaredFrameCount,
      Width = requested.Width,
      Height = requested.Height,
      BitsPerPixel = 12,
      Language = requested.Language,
      Name = requested.Name,
    };
    this._writer = new(requested.Width, requested.Height);

    var playable = requested.Width <= _LARGEST_WIDTH && requested.Height <= _LARGEST_HEIGHT;
    this._finest = playable ? 1 : _SCALE_OF_LARGE_PICTURES;
    var sectors = Math.Clamp(_SECTORS_PER_SECOND * 7d / 8 * rate.Denominator / rate.Numerator, 1, _SECTORS_PER_SECOND);
    this._limit = playable ? (int)sectors * _BYTES_PER_SECTOR : int.MaxValue;
  }

  public static string CodecName => MdecVideoDecoder.CodecName;
  public static CodecTag Codec => MdecVideoDecoder.Tag;
  public static bool Accepts(MediaStreamInfo stream) => MdecVideoDecoder.Accepts(stream);

  public static MdecVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("MDEC can only encode a video stream.");
    if (stream.Width is < 1 or > ushort.MaxValue || stream.Height is < 1 or > ushort.MaxValue || (long)stream.Width * stream.Height > 1 << 24)
      throw new NotSupportedException($"MDEC cannot encode a picture of {stream.Width}x{stream.Height}.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException($"The picture size is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");

    var yuv = frame is { Format: PixelFormat.Yuv420P8, ColorInfo: { Range: RawColorRange.Full, Matrix: RawMatrixCoefficients.Bt601 } }
      ? frame
      : FastRawImageConverter.Convert(frame, PixelFormat.Yuv420P8, MdecPicture.Color);
    packet = new(
      this._stream.Index,
      this._writer.Write(yuv.PixelData, this._finest, this._limit),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }
}
