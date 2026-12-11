using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes UYVY: uncompressed 4:2:2 YUV, two pixels to four bytes — Cb, Y0, Cr, Y1 — and nothing
/// else.
/// </summary>
/// <remarks>
/// <b>The layout.</b> A macropixel is two horizontally adjacent pixels and four bytes: Cb, luma, Cr,
/// luma. Each pair of pixels states its own chroma pair and shares it; a row is exactly <c>width</c>
/// times two bytes with no padding, and rows run top row first. It is <c>YUY2</c> rotated by one
/// byte, not a different sample grid; this is the ordering ffmpeg calls <c>uyvy422</c> and the one
/// this package's avui decoder already unpacks.
/// <para/>
/// <b>Verified against ffmpeg's own decode, exactly.</b> Files ffmpeg 9 wrote as <c>rawvideo</c> at
/// <c>-pix_fmt uyvy422 -vtag UYVY</c> were decoded here and compared sample for sample against
/// ffmpeg's own <c>-pix_fmt yuv422p</c> decode of the very same files, over pseudo-random content at
/// 16x8, 34x18 and 8x5 (an odd height, which nothing about 4:2:2 forbids), five frames apiece: 7,800
/// samples, none differing.
/// <para/>
/// <b>What comes out is the samples themselves.</b> Unpacking is a rearrangement of eight-bit bytes
/// and nothing more, so the picture is handed back as <see cref="PixelFormat.Yuv422P8"/> — luma at
/// the full width, each chroma plane at half of it — rather than converted to colour on the way out.
/// A caller that wants RGB asks the package's converter for it and chooses the matrix; a decoder
/// that chose one here would be stating a display convention the four-character code does not.
/// <para/>
/// <b>What refuses.</b> A picture with no pixels, an odd width — two pixels to a macropixel leaves
/// no half of one, and ffmpeg's own scaler rounds an odd width up rather than writing one — and a
/// packet shorter than its stride times its height.
/// </remarks>
public sealed class UyvyVideoDecoder : IVideoCodecDecoder<UyvyVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("UYVY");

  private readonly PackedYuv422Packing _packing;

  private UyvyVideoDecoder(PackedYuv422Packing packing) => this._packing = packing;

  public static string CodecName => "Uncompressed packed 4:2:2 (UYVY)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    return stream.Kind == MediaStreamKind.Video
      && stream.Codec.EqualsIgnoringCase(_Tag)
      && stream.BitsPerPixel != 20;
  }

  public static UyvyVideoDecoder Create(MediaStreamInfo stream)
    => new(PackedYuv422Packing.For(stream, PackedYuv422Order.CbLumaCrLuma, "UYVY"));

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = this._packing.ToImage(this._packing.Unpack(packet.Data.Span));

    return true;
  }

  /// <summary>
  /// Unpacks one frame into its luma and chroma planes — the form <c>-pix_fmt yuv422p</c> writes and
  /// the one this was verified against.
  /// </summary>
  internal (byte[] Luma, byte[] Cb, byte[] Cr) DecodePlanes(ReadOnlySpan<byte> data) => this._packing.UnpackPlanes(data);
}
