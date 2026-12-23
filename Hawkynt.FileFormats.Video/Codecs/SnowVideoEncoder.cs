using System;
using System.IO;
using FileFormat.Codecs.Snow;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Snow, FFmpeg's wavelet video codec, as 4:2:0, 4:4:4, 4:1:0 or grey 8-bit.
/// </summary>
/// <remarks>
/// The bitstream writing is converted from FFmpeg's <c>libavcodec/snowenc.c</c>, copyright (C) 2004
/// Michael Niedermayer, LGPL-2.1-or-later; see <c>Codecs/Snow/SPEC.md</c>.
/// <para/>
/// By default every pixel round-trips: the 5/3 wavelet at quantiser log -128, FFmpeg's
/// <c>-qscale 0 -pred 1</c>. <see cref="SnowEncoderOptions"/> switches to quantised 9/7 or 5/3
/// coding at a fixed <c>-qscale</c>. Keyframes recur at a fixed interval; the frames between are
/// inter frames predicting 16x16 blocks from the previous picture with a full-pixel motion search,
/// or flat intra blocks where those predict better. That is a subset of what FFmpeg's encoder
/// decides — it adds 8x8 blocks, quarter-pixel search, several references and rate control — but
/// every frame is an ordinary Snow frame, and FFmpeg's decoder reproduces the pictures this
/// encoder used as references sample for sample.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class SnowVideoEncoder : IVideoCodecEncoder<SnowVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly PixelFormat _format;
  private readonly SnowFrameEncoder _encoder;

  private SnowVideoEncoder(MediaStreamInfo stream, PixelFormat format, SnowEncoderOptions options) {
    this._format = format;
    var layout = format switch {
      PixelFormat.Gray8 => SnowPixelLayout.Gray,
      PixelFormat.Yuv444P8 => SnowPixelLayout.Yuv444,
      PixelFormat.Yuv410P8 => SnowPixelLayout.Yuv410,
      _ => SnowPixelLayout.Yuv420,
    };
    this._encoder = new(stream.Width, stream.Height, layout, options);
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = SnowVideoDecoder.SnowTag,
      Handler = SnowVideoDecoder.SnowTag,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = RawImage.BitsPerPixel(format),
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "Snow";

  public static CodecTag Codec => SnowVideoDecoder.SnowTag;

  /// <summary>
  /// Builds a lossless encoder whose sample layout follows the stream's stated depth: 8 bits grey,
  /// 9 bits 4:1:0, 24 bits 4:4:4, anything else 4:2:0.
  /// </summary>
  public static SnowVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var format = stream.BitsPerPixel switch {
      8 => PixelFormat.Gray8,
      9 => PixelFormat.Yuv410P8,
      24 => PixelFormat.Yuv444P8,
      _ => PixelFormat.Yuv420P8,
    };

    return Create(stream, format, new SnowEncoderOptions());
  }

  /// <summary>Builds an encoder for one of Snow's four sample layouts with explicit options.</summary>
  public static SnowVideoEncoder Create(MediaStreamInfo stream, PixelFormat format, SnowEncoderOptions options) {
    ArgumentNullException.ThrowIfNull(stream);
    ArgumentNullException.ThrowIfNull(options);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException($"Snow codes video, and stream {stream.Index} is {stream.Kind}.");

    if (format is not (PixelFormat.Yuv420P8 or PixelFormat.Yuv444P8 or PixelFormat.Yuv410P8 or PixelFormat.Gray8))
      throw new NotSupportedException($"Snow codes 4:2:0, 4:4:4, 4:1:0 and grey 8-bit pictures, not {format}.");

    SnowVideoDecoder.ValidateSize(stream.Width, stream.Height, stream.Index);

    if (options.Quality is < 1 or > 31)
      throw new ArgumentOutOfRangeException(nameof(options), options.Quality, "A Snow quantiser scale runs from 1 to 31.");

    if (options.KeyFrameInterval < 1)
      throw new ArgumentOutOfRangeException(nameof(options), options.KeyFrameInterval, "A Snow keyframe interval is at least one frame.");

    var (hs, vs) = format switch {
      PixelFormat.Yuv420P8 => (1, 1),
      PixelFormat.Yuv410P8 => (2, 2),
      _ => (0, 0),
    };
    if ((stream.Width >> (hs + 1)) == 0 || (stream.Height >> (vs + 1)) == 0)
      throw new NotSupportedException(
        $"A {stream.Width}x{stream.Height} {format} picture is too small for even one Snow wavelet decomposition.");

    return new(stream, format, options);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException(
        $"The encoder describes {this._stream.Width}x{this._stream.Height} pictures, and this one is {frame.Width}x{frame.Height}.");

    var source = frame.Format == this._format ? frame : FastRawImageConverter.Convert(frame, this._format);
    if (!source.HasEnoughPixelData)
      throw new InvalidDataException(
        $"A {source.Width}x{source.Height} {source.Format} picture needs {source.MinimumPixelDataLength} bytes and carries {source.PixelData.Length}.");

    var state = this._encoder.State;
    var planes = new byte[state.PlaneCount][];
    var at = 0;
    for (var plane = 0; plane < planes.Length; ++plane) {
      var length = state.Planes[plane].Width * state.Planes[plane].Height;
      planes[plane] = source.PixelData.AsSpan(at, length).ToArray();
      at += length;
    }

    var data = this._encoder.Encode(planes);
    packet = new(
      StreamIndex: this._stream.Index,
      Data: data,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: state.KeyFrame);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}
