using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes AMV video using its fixed 8-bit 4:2:0 JPEG tables.</summary>
/// <remarks>
/// Registered under the AVI tag <c>AMVF</c>, the one FFmpeg's RIFF table maps to its <c>amv</c>
/// decoder; a stream requested as <c>AMV </c> (the native AMV container's video) keeps that tag.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class AmvVideoEncoder : IVideoCodecEncoder<AmvVideoEncoder> {

  private readonly MediaStreamInfo _stream;

  private AmvVideoEncoder(MediaStreamInfo stream) {
    AmvJpeg.ValidateGeometry(stream);
    var tag = stream.Codec.EqualsIgnoringCase(AmvJpeg.Tag) ? AmvJpeg.Tag : AmvJpeg.AviTag;
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = tag,
      Handler = tag, CodecId = "amv", Width = stream.Width, Height = stream.Height,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => AmvVideoDecoder.CodecName;
  public static CodecTag Codec => AmvJpeg.AviTag;
  public static bool Accepts(MediaStreamInfo stream) => AmvVideoDecoder.Accepts(stream);
  public static AmvVideoEncoder Create(MediaStreamInfo stream) => new(stream);
  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("AMV frame geometry or pixel buffer does not match the stream.");

    packet = new(StreamIndex: this._stream.Index, Data: AmvJpeg.Encode(frame),
      PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }
}
