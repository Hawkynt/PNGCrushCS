using System;
using FileFormat.Codecs.NotchLc;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes NotchLC, Notch's GPU-friendly media-server codec (<c>nclc</c> in QuickTime, <c>nlc1</c> in AVI):
/// 12-bit 4:4:4 YUV with alpha, in all three of its frame packings — LZF, LZ4 and none.
/// </summary>
/// <remarks>
/// Adapted from FFmpeg's <c>libavcodec/notchlc.c</c>, LGPL-2.1-or-later; see
/// <c>NotchLc/THIRD-PARTY-NOTICE.FFmpeg.txt</c> and <c>NotchLc/SPEC.md</c>. An opaque picture comes out
/// as <see cref="PixelFormat.Yuv444P12"/>, its coded samples unchanged. No planar format here carries
/// alpha, so a picture with any transparency is converted to <see cref="PixelFormat.Rgba32"/>, alpha
/// narrowed from twelve bits to eight; its twelve-bit planes stay available to this package's own tests.
/// </remarks>
public sealed class NotchLcVideoDecoder : IVideoCodecDecoder<NotchLcVideoDecoder> {

  internal static readonly CodecTag QuickTimeTag = CodecTag.FromCharacters("nclc");
  internal static readonly CodecTag AviTag = CodecTag.FromCharacters("nlc1");

  private readonly NotchLcDecoder _decoder = new();

  private NotchLcVideoDecoder() { }

  public static string CodecName => "NotchLC";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
           && (stream.Codec.EqualsIgnoringCase(QuickTimeTag) || stream.Codec.EqualsIgnoringCase(AviTag));
  }

  public static NotchLcVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not NotchLC.");
    return new();
  }

  /// <summary>The last picture's planes as coded: Y, U, V and alpha, twelve bits each, cropped.</summary>
  internal (RawImage Yuv, ushort[] Alpha)? LastPlanes { get; private set; }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var picture = this._decoder.Decode(packet.Data.ToArray());
    int width = picture.Width, height = picture.Height, area = width * height;
    var yuv = new byte[area * 6];
    var alpha = new ushort[area];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var from = y * picture.Stride + x;
        var to = y * width + x;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(yuv.AsSpan(to * 2), picture.Y[from]);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(yuv.AsSpan((area + to) * 2), picture.U[from]);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(yuv.AsSpan((2 * area + to) * 2), picture.V[from]);
        alpha[to] = picture.A[from];
      }

    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv444P12, PixelData = yuv };
    this.LastPlanes = (image, alpha);
    if (Array.TrueForAll(alpha, static a => a == 4095)) {
      frame = image;
      return true;
    }

    var rgb = image.ToRgb24();
    var rgba = new byte[area * 4];
    for (var i = 0; i < area; ++i) {
      rgba[i * 4] = rgb[i * 3];
      rgba[i * 4 + 1] = rgb[i * 3 + 1];
      rgba[i * 4 + 2] = rgb[i * 3 + 2];
      rgba[i * 4 + 3] = (byte)((alpha[i] * 255 + 2047) / 4095);
    }
    frame = new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
    return true;
  }
}
