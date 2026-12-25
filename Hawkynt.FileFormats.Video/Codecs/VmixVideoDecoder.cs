using System;
using FileFormat.Codecs.Vmix;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes vMix Video (<c>VMX1</c>), the free intra-only DCT codec vMix records with: 8-bit 4:2:2 in
/// sixteen-row slices, in either of its two header forms and at any quality byte.
/// </summary>
/// <remarks>
/// Adapted from FFmpeg's <c>libavcodec/vmixdec.c</c>, LGPL-2.1-or-later; see
/// <c>Vmix/THIRD-PARTY-NOTICE.FFmpeg.txt</c> and <c>Vmix/SPEC.md</c>. Pictures come out as
/// <see cref="PixelFormat.Yuv422P8"/>, the codec's own layout. A slice that runs out of bits is left as
/// far as it got, as FFmpeg leaves it, rather than refusing the picture.
/// </remarks>
public sealed class VmixVideoDecoder : IVideoCodecDecoder<VmixVideoDecoder> {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("VMX1");

  private readonly VmixDecoder _decoder;

  private VmixVideoDecoder(MediaStreamInfo stream) => this._decoder = new(stream.Width, stream.Height);

  /// <summary>
  /// The largest picture area accepted: sixteen megasamples, which holds 4K UHD. Empty slices make a small
  /// packet valid for a picture of any size, so a larger one is taken for damage.
  /// </summary>
  internal const long MaximumArea = 4096L * 4096;

  public static string CodecName => "vMix Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(Tag);
  }

  public static VmixVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not vMix Video.");
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width > 16384 || stream.Height > 16384
        || (long)stream.Width * stream.Height > MaximumArea)
      throw new NotSupportedException($"vMix Video stream {stream.Index} states an unusable picture size {stream.Width}x{stream.Height}.");
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var picture = this._decoder.Decode(packet.Data.ToArray());
    var width = this._decoder.Width;
    var height = this._decoder.Height;
    var chromaWidth = (width + 1) / 2;
    var lumaSize = width * height;
    var chromaSize = chromaWidth * height;
    var yuv = new byte[lumaSize + 2 * chromaSize];
    _Crop(picture.Y, picture.Stride, width, height, yuv.AsSpan(0, lumaSize));
    _Crop(picture.U, picture.ChromaStride, chromaWidth, height, yuv.AsSpan(lumaSize, chromaSize));
    _Crop(picture.V, picture.ChromaStride, chromaWidth, height, yuv.AsSpan(lumaSize + chromaSize, chromaSize));
    frame = new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = yuv };
    return true;
  }

  private static void _Crop(byte[] plane, int stride, int width, int height, Span<byte> destination) {
    for (var y = 0; y < height; ++y)
      plane.AsSpan(y * stride, width).CopyTo(destination.Slice(y * width, width));
  }
}
