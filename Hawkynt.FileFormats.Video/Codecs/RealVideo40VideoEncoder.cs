using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.RealVideo34;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes RealVideo 4 (<c>RV40</c>): 16x16-predicted intra pictures and skip-or-residual predicted pictures.</summary>
/// <remarks>
/// A deliberately small subset of the format: one slice per picture, intra pictures of 16x16-predicted
/// macroblocks, and predicted pictures whose macroblocks are skipped or code a residual over the co-located
/// block (a zero vector). No motion search, 4x4 intra prediction, B pictures or rate control; the quantiser
/// is fixed. Every reference is the decoder's own output for the bytes just written, loop filter included.
/// See Codecs/RealVideo34/SPEC.md.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class RealVideo40VideoEncoder : IVideoCodecEncoder<RealVideo40VideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("RV40");

  /// <summary>
  /// Private data as RealMedia carries it: bytes 0-3 flags (byte 1's low bits: no extra picture sizes),
  /// bytes 4-7 the bitstream version 0x40002000, as RealProducer writes for RealVideo 4.
  /// </summary>
  private static readonly byte[] _PrivateData = [0x01, 0x08, 0x10, 0x20, 0x40, 0x00, 0x20, 0x00];

  private const int _QUANTISER = 10;
  private const int _GROUP_SIZE = 12;

  private readonly MediaStreamInfo _requested;
  private readonly Rv34Encoder _encoder;
  private readonly Rv34Decoder _reconstruction;
  private MediaStreamInfo? _stream;
  private int _groupPosition;
  private int _pictureNumber;

  private RealVideo40VideoEncoder(MediaStreamInfo requested) {
    this._requested = requested;
    this._encoder = new(false, requested.Width, requested.Height, _QUANTISER);
    this._reconstruction = new(false, requested.Width, requested.Height, _PrivateData);
  }

  public static string CodecName => "RealVideo 4 (RV40)";

  public static CodecTag Codec => _Tag;

  public static RealVideo40VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("RealVideo 4 can only encode a video stream.");

    Rv34Encoder.CheckSize(stream.Width, stream.Height, false);
    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._requested.Width || frame.Height != this._requested.Height)
      throw new InvalidDataException(
        $"This RealVideo 4 stream is {this._requested.Width}x{this._requested.Height}; a picture of {frame.Width}x{frame.Height} arrived.");

    var reference = this._groupPosition == 0 ? null : this._reconstruction.LastDecoded;
    var source = Rv34EncoderInput.ToPicture(frame);
    var bytes = this._encoder.Encode(source, reference, this._pictureNumber);
    packet = new(
      this._requested.Index,
      bytes,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: reference == null,
      FragmentOffsets: [0]);

    this._reconstruction.Decode(bytes, [0]);
    this._groupPosition = (this._groupPosition + 1) % _GROUP_SIZE;
    ++this._pictureNumber;
    return true;
  }

  public IEnumerable<CodedPacket> Flush() => [];

  public MediaStreamInfo DescribeStream() => this._stream ??= new() {
    Index = this._requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = _Tag,
    Handler = _Tag,
    CodecId = "V_REAL/RV40",
    TimeBase = this._requested.TimeBase,
    FrameRate = this._requested.FrameRate,
    Width = this._requested.Width,
    Height = this._requested.Height,
    BitsPerPixel = 12,
    CodecPrivateData = _PrivateData,
    Language = this._requested.Language,
    Name = this._requested.Name,
  };
}
