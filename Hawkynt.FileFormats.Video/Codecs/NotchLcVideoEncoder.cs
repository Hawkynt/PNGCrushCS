using System;
using System.IO;
using FileFormat.Codecs.NotchLc;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes NotchLC frames, LZ4-packed, with alpha where the picture has any.</summary>
/// <remarks>
/// See <see cref="NotchLcEncoder"/>. FFmpeg has no NotchLC encoder, so this one is this package's own;
/// FFmpeg's decoder is the oracle that reads what it writes. Lossy, as the format is. Writes the
/// QuickTime tag <c>nclc</c> unless the AVI tag <c>nlc1</c> is asked for.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class NotchLcVideoEncoder : IVideoCodecEncoder<NotchLcVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly NotchLcEncoder _encoder;

  private NotchLcVideoEncoder(MediaStreamInfo requested, CodecTag tag) {
    this._encoder = new(requested.Width, requested.Height);
    this._stream = new() {
      Index = requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = tag,
      Handler = tag,
      TimeBase = requested.TimeBase,
      FrameRate = requested.FrameRate,
      DeclaredFrameCount = requested.DeclaredFrameCount,
      Width = requested.Width,
      Height = requested.Height,
      BitsPerPixel = 32,
      Language = requested.Language,
      Name = requested.Name,
      CodecPrivateData = tag == NotchLcVideoDecoder.QuickTimeTag
        ? QuickTimeSampleEntry.Visual("nclc", requested.Width, requested.Height, 32, "NotchLC")
        : null,
    };
  }

  public static string CodecName => NotchLcVideoDecoder.CodecName;
  public static CodecTag Codec => NotchLcVideoDecoder.QuickTimeTag;

  public static bool Accepts(MediaStreamInfo stream) => NotchLcVideoDecoder.Accepts(stream);

  public static NotchLcVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("NotchLC can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width > 16384 || stream.Height > 16384
        || (long)stream.Width * stream.Height > NotchLcDecoder.MaximumArea)
      throw new NotSupportedException($"NotchLC stream {stream.Index} states an unusable picture size {stream.Width}x{stream.Height}.");
    var tag = stream.Codec.EqualsIgnoringCase(NotchLcVideoDecoder.AviTag) ? NotchLcVideoDecoder.AviTag : NotchLcVideoDecoder.QuickTimeTag;
    return new(stream, tag);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException($"NotchLC geometry is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");

    var yuv = frame.Format == PixelFormat.Yuv444P12 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Yuv444P12);
    ushort[]? alpha = null;
    if (frame.Format != PixelFormat.Yuv444P12) {
      var rgba = frame.ToRgba32();
      for (var i = 0; i < frame.Width * frame.Height; ++i) {
        if (rgba[i * 4 + 3] == 255)
          continue;
        alpha ??= new ushort[frame.Width * frame.Height];
        break;
      }
      if (alpha != null)
        for (var i = 0; i < alpha.Length; ++i)
          alpha[i] = (ushort)((rgba[i * 4 + 3] * 4095 + 127) / 255);
    }

    packet = new(this._stream.Index, this.EncodePlanes(yuv, alpha), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }

  /// <summary>Encodes twelve-bit planes directly, alpha included, for callers that already hold them.</summary>
  internal byte[] EncodePlanes(RawImage yuv444P12, ushort[]? alpha) {
    var area = yuv444P12.Width * yuv444P12.Height;
    var planes = new ushort[3][];
    for (var p = 0; p < 3; ++p) {
      var data = yuv444P12.GetPlaneData(p);
      planes[p] = new ushort[area];
      for (var i = 0; i < area; ++i)
        planes[p][i] = (ushort)Math.Min(System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]), (ushort)4095);
    }
    return this._encoder.Encode(planes[0], planes[1], planes[2], alpha);
  }
}
