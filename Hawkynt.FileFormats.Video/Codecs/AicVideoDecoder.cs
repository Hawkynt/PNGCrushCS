using System;
using FileFormat.Codecs.Aic;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes the Apple Intermediate Codec (<c>icod</c>), the intra-only editing codec iMovie and Final Cut
/// Express transcode HDV and AVCHD into: 8-bit 4:2:0, progressive or field-interleaved.
/// </summary>
/// <remarks>
/// Adapted from FFmpeg's <c>libavcodec/aic.c</c>, LGPL-2.1-or-later; see
/// <c>Aic/THIRD-PARTY-NOTICE.FFmpeg.txt</c> and <c>Aic/SPEC.md</c>. Pictures come out as
/// <see cref="PixelFormat.Yuv420P8"/>, cropped from the macroblock-aligned planes. A damaged slice
/// refuses the whole picture, as it does in FFmpeg.
/// </remarks>
public sealed class AicVideoDecoder : IVideoCodecDecoder<AicVideoDecoder> {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("icod");

  private readonly AicDecoder _decoder;
  private readonly int _width;
  private readonly int _height;

  private AicVideoDecoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._decoder = new(stream.Width, stream.Height);
  }

  /// <summary>
  /// The largest side accepted. The format's sixteen-bit fields reach 65535, but AIC was made for HD
  /// capture; a picture past this is taken for damage rather than allocated.
  /// </summary>
  internal const int MaximumSide = 8192;

  public static string CodecName => "Apple Intermediate Codec";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec == Tag;
  }

  public static AicVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not the Apple Intermediate Codec.");
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width > MaximumSide || stream.Height > MaximumSide)
      throw new NotSupportedException($"Apple Intermediate Codec stream {stream.Index} states an unusable picture size {stream.Width}x{stream.Height}.");
    return new(stream);
  }

  /// <summary>Whether the last picture was coded as two interleaved fields.</summary>
  internal bool LastWasInterlaced => this._decoder.Interlaced;

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var picture = this._decoder.Decode(packet.Data.ToArray());
    var chromaWidth = (this._width + 1) / 2;
    var chromaHeight = (this._height + 1) / 2;
    var lumaSize = this._width * this._height;
    var chromaSize = chromaWidth * chromaHeight;
    var yuv = new byte[lumaSize + 2 * chromaSize];
    _Crop(picture.Y, picture.Stride, this._width, this._height, yuv.AsSpan(0, lumaSize));
    _Crop(picture.U, picture.ChromaStride, chromaWidth, chromaHeight, yuv.AsSpan(lumaSize, chromaSize));
    _Crop(picture.V, picture.ChromaStride, chromaWidth, chromaHeight, yuv.AsSpan(lumaSize + chromaSize, chromaSize));
    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Yuv420P8, PixelData = yuv };
    return true;
  }

  private static void _Crop(byte[] plane, int stride, int width, int height, Span<byte> destination) {
    for (var y = 0; y < height; ++y)
      plane.AsSpan(y * stride, width).CopyTo(destination.Slice(y * width, width));
  }
}
