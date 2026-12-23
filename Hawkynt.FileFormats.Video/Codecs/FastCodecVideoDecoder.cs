using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes FastCodec 1.0 (VideoSoft.org, 2006, FourCC <c>FCKK</c>): intra-only blocks, each channel
/// sent as a Huffman-coded minimum and range followed by its offsets packed as one base-(range+1)
/// number.
/// </summary>
/// <remarks>
/// Rung 2: written from <c>fastcodec-codec-spec.md</c>, which was derived from the vendor's
/// <c>fastcodec.dll</c> 1.0 beta by static analysis and checked by running that DLL under Wine.
/// Every frame is a key frame. The Huffman codes are built from the frequency tables in the 162
/// format bytes after the BITMAPINFOHEADER, which every 1.0 stream carries; a stream without them
/// (the 0.x betas) is refused, as is a table whose codes would exceed sixteen bits.
/// <para/>
/// Output: mode 0 (lossless RGB) as <see cref="PixelFormat.Rgb24"/>; mode 1 coded from RGB (the
/// vendor's lossy "visually lossless" setting) converted to <see cref="PixelFormat.Rgb24"/> with the
/// vendor's integer BT.601 formulas; mode 1 coded from YUV as its native
/// <see cref="PixelFormat.Yuv422P8"/> samples, with no colour matrix applied, so it stays sample-exact.
/// The vendor's preview option, a display setting that paints each block in one colour, is not
/// offered. A negative height is taken by its magnitude without flipping, as the vendor does.
/// <para/>
/// <b>Verified</b> against packets the vendor encoder wrote for synthetic pictures: lossless modes
/// reconstruct the source exactly, the lossy mode reproduces the vendor decoder's RGB24 output byte
/// for byte, and a stream with non-default frequency tables decodes as the vendor decodes it.
/// </remarks>
public sealed class FastCodecVideoDecoder : IVideoCodecDecoder<FastCodecVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("FCKK");

  private readonly FastCodecFrameCoder _coder;

  private FastCodecVideoDecoder(FastCodecFrameCoder coder) => this._coder = coder;

  public static string CodecName => "FastCodec";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static FastCodecVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var header = FastCodecStreamHeader.Parse(stream.CodecPrivateData.Span, CodecName);
    return new(FastCodecFrameCoder.For(
      stream.Width,
      Math.Abs(stream.Height),
      header.Mode,
      header.RgbSource,
      header.Tables,
      CodecName));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = this._coder.Decode(packet.Data.Span);
    return true;
  }
}
