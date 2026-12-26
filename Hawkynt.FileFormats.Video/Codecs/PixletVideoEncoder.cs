using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Pixlet;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes Apple Pixlet (<c>pxlt</c>) pictures at fifteen bits.</summary>
/// <remarks>
/// See <see cref="PixletEncoder"/>. FFmpeg has no Pixlet encoder, so this one is this package's own; FFmpeg's
/// decoder is the oracle that reads what it writes. Lossy, as Pixlet is. Pictures must be more than 32
/// samples in each direction.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class PixletVideoEncoder : IVideoCodecEncoder<PixletVideoEncoder> {

  /// <summary>The largest picture area accepted, the one the decoder reads.</summary>
  internal const long MaximumArea = PixletDecoder.MaximumArea;

  private readonly MediaStreamInfo _stream;
  private readonly PixletEncoder _encoder;

  private PixletVideoEncoder(MediaStreamInfo requested) {
    this._encoder = new(requested.Width, requested.Height);
    this._stream = new() {
      Index = requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = PixletVideoDecoder.Tag,
      Handler = PixletVideoDecoder.Tag,
      TimeBase = requested.TimeBase,
      FrameRate = requested.FrameRate,
      DeclaredFrameCount = requested.DeclaredFrameCount,
      Width = requested.Width,
      Height = requested.Height,
      BitsPerPixel = 24,
      Language = requested.Language,
      Name = requested.Name,
      CodecPrivateData = QuickTimeSampleEntry.Visual("pxlt", requested.Width, requested.Height, 24, "Apple Pixlet"),
    };
  }

  public static string CodecName => PixletVideoDecoder.CodecName;
  public static CodecTag Codec => PixletVideoDecoder.Tag;

  public static bool Accepts(MediaStreamInfo stream) => PixletVideoDecoder.Accepts(stream);

  public static PixletVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Apple Pixlet can only encode a video stream.");
    if (stream.Width <= 32 || stream.Height <= 32 || (long)stream.Width * stream.Height > MaximumArea)
      throw new NotSupportedException(
        $"Apple Pixlet encodes pictures larger than 32x32 and up to {MaximumArea} samples; stream {stream.Index} states {stream.Width}x{stream.Height}.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException($"Pixlet geometry is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");
    var yuv = frame.Format == PixelFormat.Yuv420P16 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Yuv420P16, new() { Range = RawColorRange.Full });
    packet = new(this._stream.Index, this.EncodePlanes(yuv), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }

  internal byte[] EncodePlanes(RawImage yuv420P16) {
    var planes = new ushort[3][];
    for (var p = 0; p < 3; ++p) {
      var data = yuv420P16.GetPlaneData(p);
      planes[p] = new ushort[data.Length / 2];
      for (var i = 0; i < planes[p].Length; ++i)
        planes[p][i] = BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]);
    }
    return this._encoder.Encode(planes[0], planes[1], planes[2]);
  }
}
