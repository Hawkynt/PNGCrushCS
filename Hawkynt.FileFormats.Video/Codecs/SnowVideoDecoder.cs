using System;
using System.IO;
using FileFormat.Codecs.Snow;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Snow, FFmpeg's wavelet video codec: overlapped-block motion compensation, a 9/7 or 5/3
/// integer wavelet and a context-adaptive range coder, lossy or lossless.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/snowdec.c</c>, <c>snow.c</c>, <c>snow_dwt.c</c> and
/// <c>rangecoder.c</c>, copyright (C) 2004 Michael Niedermayer and others, LGPL-2.1-or-later; see
/// <c>Codecs/Snow/SPEC.md</c> and <c>THIRD-PARTY-NOTICE.FFmpeg-Snow.txt</c>.
/// <para/>
/// Everything FFmpeg's decoder accepts is decoded: keyframes and inter frames with up to eight
/// reference pictures, both wavelets at one to eight decompositions, 16x16 and 8x8 blocks, half-
/// and quarter-pixel vectors with the stream's own interpolation filter, lossless and quantised
/// coefficients, and 4:2:0, 4:4:4, 4:1:0 and grey 8-bit pictures. What FFmpeg refuses is refused
/// with a message that names it: any bitstream version but 0, other colour spaces or chroma shifts,
/// a wavelet type other than 0 and 1, a block depth above 1, more decompositions than the picture
/// has room for, and a change of pixel format part way through a stream.
/// <para/>
/// The contexts and header values carry over from frame to frame, so decoding has to start at a
/// keyframe; an inter frame with no reference before it is refused. A packet of no bytes is the
/// container's dropped frame and yields no picture, as it does from FFmpeg.
/// </remarks>
public sealed class SnowVideoDecoder : IVideoCodecDecoder<SnowVideoDecoder> {

  internal static readonly CodecTag SnowTag = CodecTag.FromCharacters("SNOW");

  /// <summary>The widest picture Snow codes, from FFmpeg's header check.</summary>
  internal const int MaxWidth = 65536 - 4;

  /// <summary>The largest picture this decoder buffers: its planes, references and transform buffer.</summary>
  internal const long MaxPixels = 16_777_216;

  private readonly SnowFrameDecoder _decoder;
  private readonly int _width;
  private readonly int _height;

  private SnowVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._decoder = new(width, height);
  }

  public static string CodecName => "Snow";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(SnowTag);
  }

  public static SnowVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    ValidateSize(stream.Width, stream.Height, stream.Index);
    return new(stream.Width, stream.Height);
  }

  /// <summary>Refuses a picture size Snow cannot code, or one too large to buffer, before anything is allocated.</summary>
  internal static void ValidateSize(int width, int height, int streamIndex) {
    if (width <= 0 || height <= 0)
      throw new InvalidDataException(
        $"Video stream {streamIndex} states a picture size of {width}x{height}, which no Snow frame can be decoded into.");

    if (width > MaxWidth)
      throw new NotSupportedException($"Video stream {streamIndex} is {width} samples wide; Snow codes at most {MaxWidth}.");

    if ((long)width * height > MaxPixels)
      throw new NotSupportedException(
        $"Video stream {streamIndex} states a {width}x{height} Snow picture, more than the {MaxPixels} pixels this decoder buffers.");
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.IsEmpty) {
      frame = null!;
      return false;
    }

    var picture = this._decoder.Decode(packet.Data.ToArray());
    frame = ToRawImage(picture, this._width, this._height);
    return true;
  }

  /// <summary>Lays a decoded picture's planes out one after another, as this package's planar formats are.</summary>
  internal static RawImage ToRawImage(SnowPicture picture, int width, int height) {
    var total = 0;
    foreach (var plane in picture.Planes)
      total += plane.Length;

    var data = new byte[total];
    var at = 0;
    foreach (var plane in picture.Planes) {
      plane.CopyTo(data, at);
      at += plane.Length;
    }

    var format = picture.Layout switch {
      SnowPixelLayout.Gray => PixelFormat.Gray8,
      SnowPixelLayout.Yuv444 => PixelFormat.Yuv444P8,
      SnowPixelLayout.Yuv410 => PixelFormat.Yuv410P8,
      _ => PixelFormat.Yuv420P8,
    };

    return new() { Width = width, Height = height, Format = format, PixelData = data };
  }
}
