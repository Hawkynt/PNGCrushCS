using System;
using System.Buffers.Binary;
using FileFormat.Codecs.Pixlet;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Apple Pixlet (<c>pxlt</c>), the wavelet codec Apple built for Final Cut Pro: intra-only 4:2:0
/// at up to fifteen bits, luma on a square-root scale.
/// </summary>
/// <remarks>
/// Adapted from FFmpeg's <c>libavcodec/pixlet.c</c>; see <c>Pixlet/THIRD-PARTY-NOTICE.FFmpeg.txt</c> and
/// <c>Pixlet/SPEC.md</c>. Produces <see cref="PixelFormat.Yuv420P16"/>, full range, cropped to the
/// picture's own size.
/// </remarks>
public sealed class PixletVideoDecoder : IVideoCodecDecoder<PixletVideoDecoder> {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("pxlt");

  private readonly PixletDecoder _decoder = new();

  private PixletVideoDecoder() { }

  public static string CodecName => "Apple Pixlet";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec == Tag;
  }

  public static PixletVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not Apple Pixlet.");
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var picture = this._decoder.Decode(packet.Data.ToArray());
    frame = ToImage(picture);
    return true;
  }

  internal static RawImage ToImage(PixletPicture picture) {
    int width = picture.Width, height = picture.Height;
    int chromaWidth = (width + 1) / 2, chromaHeight = (height + 1) / 2;
    var area = width * height;
    var chromaArea = chromaWidth * chromaHeight;
    var data = new byte[(area + 2 * chromaArea) * 2];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((y * width + x) * 2), picture.Y[y * picture.CodedWidth + x]);
    var stride = picture.CodedWidth / 2;
    for (var y = 0; y < chromaHeight; ++y)
      for (var x = 0; x < chromaWidth; ++x) {
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((area + y * chromaWidth + x) * 2), picture.U[y * stride + x]);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((area + chromaArea + y * chromaWidth + x) * 2), picture.V[y * stride + x]);
      }
    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Yuv420P16,
      PixelData = data,
      ColorInfo = new() { Range = RawColorRange.Full },
    };
  }
}
