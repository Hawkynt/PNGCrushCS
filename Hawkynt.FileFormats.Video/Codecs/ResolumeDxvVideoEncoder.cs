using System;
using System.IO;
using FileFormat.Codecs.ResolumeDxv;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes Resolume DXV 3 (<c>DXD3</c>) in its normal-quality DXT1 form, the one FFmpeg's <c>dxvenc</c> writes.</summary>
/// <remarks>
/// See <see cref="DxvEncoder"/>. Lossy, as DXT1 is: each 4x4 block keeps two 5-6-5 colours and two bits a
/// pixel. Alpha is not carried. DXT5 and the high-quality YCoCg forms are read but not written, as FFmpeg
/// writes none of them either.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class ResolumeDxvVideoEncoder : IVideoCodecEncoder<ResolumeDxvVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly DxvEncoder _encoder;

  private ResolumeDxvVideoEncoder(MediaStreamInfo requested) {
    this._encoder = new(requested.Width, requested.Height);
    this._stream = new() {
      Index = requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = ResolumeDxvVideoDecoder.Dxv3Tag,
      Handler = ResolumeDxvVideoDecoder.Dxv3Tag,
      TimeBase = requested.TimeBase,
      FrameRate = requested.FrameRate,
      DeclaredFrameCount = requested.DeclaredFrameCount,
      Width = requested.Width,
      Height = requested.Height,
      BitsPerPixel = 24,
      Language = requested.Language,
      Name = requested.Name,
      CodecPrivateData = QuickTimeSampleEntry.Visual("DXD3", requested.Width, requested.Height, 24, "Resolume DXV"),
    };
  }

  public static string CodecName => ResolumeDxvVideoDecoder.CodecName;
  public static CodecTag Codec => ResolumeDxvVideoDecoder.Dxv3Tag;

  public static bool Accepts(MediaStreamInfo stream) => ResolumeDxvVideoDecoder.Accepts(stream);

  public static ResolumeDxvVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Resolume DXV can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height < 5 || stream.Width > 16384 || stream.Height > 16384
        || (long)stream.Width * stream.Height > ResolumeDxvVideoDecoder.MaximumArea)
      throw new NotSupportedException($"Resolume DXV needs at least eight coded rows; stream {stream.Index} states {stream.Width}x{stream.Height}.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException($"DXV geometry is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");
    packet = new(this._stream.Index, this._encoder.Encode(frame.ToRgba32()), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }
}
