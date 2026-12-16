using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes AMV video using its fixed 8-bit 4:2:0 JPEG tables.</summary>
// No external oracle claim until the AMV container integration is measured.
public sealed class AmvVideoEncoder : IVideoCodecEncoder<AmvVideoEncoder> {

  private readonly MediaStreamInfo _stream;

  private AmvVideoEncoder(MediaStreamInfo stream) {
    AmvJpeg.ValidateGeometry(stream);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = AmvJpeg.Tag,
      Handler = AmvJpeg.Tag, CodecId = "amv", Width = stream.Width, Height = stream.Height,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => AmvVideoDecoder.CodecName;
  public static CodecTag Codec => AmvJpeg.Tag;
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
