using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent lossless BL16 mode-0 RGB565 packets.</summary>
/// <remarks>Only native RGB565 is accepted; no quantization is performed. FFmpeg has no encoder,
/// and independent decoding of these packets has not yet been verified.</remarks>
public sealed class SanmVideoEncoder : IVideoCodecEncoder<SanmVideoEncoder> {

  private readonly MediaStreamInfo _stream;

  public static string CodecName => SanmVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("sanm");

  private SanmVideoEncoder(MediaStreamInfo stream) {
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = Codec,
      Handler = Codec,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 16,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static SanmVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Width is < 8 or > 800 || stream.Height is < 8 or > 600)
      throw new NotSupportedException("SANM BL16 requires a video stream of 8x8 through 800x600.");
    if (stream.BitsPerPixel is not (0 or 16))
      throw new NotSupportedException($"SANM encoder does not support {stream.BitsPerPixel}-bit input; RGB565 is required.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Format != PixelFormat.Rgb565)
      throw new NotSupportedException($"SANM encoder requires native RGB565, not {frame.Format}.");
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("SANM input geometry or pixel buffer is invalid.");

    var size = frame.Width * frame.Height * 2;
    var data = new byte[560 + size];
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), frame.Width);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), frame.Height);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(36), size);
    frame.PixelData.AsSpan(0, size).CopyTo(data.AsSpan(560));
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }
}
