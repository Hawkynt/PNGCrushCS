using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Nxv;

namespace FileFormat.Codecs;

/// <summary>Encodes NXV 1.0.0 and 3.0.1 RGB565 pictures for the corresponding recording layout.</summary>
public sealed class NxvVideoEncoder : IVideoCodecEncoder<NxvVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly int _scale;

  private NxvVideoEncoder(MediaStreamInfo stream, int scale) {
    this._stream = stream;
    this._scale = scale;
  }

  public static string CodecName => NxvVideoDecoder.CodecName;
  public static CodecTag Codec => NxvContainer.VideoCodec;

  public static NxvVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("NXV RGB565 encoding requires a video stream.");
    return new(stream, NxvVideoDecoder.GetScale(stream));
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("NXV raster data does not match the stream geometry.");

    var rgb = frame.EnsureAnyFormat(PixelFormat.Rgb24).PixelData;
    var scale = this._scale;
    var output = new byte[width / scale * (height / scale) * 2];
    var offset = 0;
    for (var y = 0; y < height; y += scale)
      for (var x = 0; x < width; x += scale) {
        var pixel = (y * width + x) * 3;
        var packed = ((rgb[pixel] >> 3) << 11) | ((rgb[pixel + 1] >> 2) << 5) | (rgb[pixel + 2] >> 3);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(offset), (ushort)packed);
        offset += 2;
      }

    packet = new(this._stream.Index, output, presentationTimestamp, presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }
}
