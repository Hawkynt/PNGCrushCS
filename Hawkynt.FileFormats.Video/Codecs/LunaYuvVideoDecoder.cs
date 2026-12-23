using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes LY1A, the YUY2 half of the Luna Lossless Video Codec (Russian Blue Software, 2004-2009):
/// luma and two half-width chroma planes, each coded as a left-then-top difference through a static
/// range coder.
/// </summary>
/// <remarks>
/// Rung 2: written from <c>luna-codec-spec.md</c>, which was derived from the vendor's
/// <c>lunay.dll</c> 1.02 by static analysis and checked by running that DLL under Wine. Every frame
/// is a key frame. Output is the native <see cref="PixelFormat.Yuv422P8"/> samples, with no colour
/// matrix applied, so the decode stays sample-exact.
/// <para/>
/// <b>Verified</b> against packets the vendor encoder wrote for synthetic pictures, including ones
/// whose row padding carries the vendor's uninitialised memory: every sample reconstructed exactly.
/// <b>Refused:</b> an odd width, which YUY2 cannot carry.
/// </remarks>
public sealed class LunaYuvVideoDecoder : IVideoCodecDecoder<LunaYuvVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LY1A");

  private readonly LunaFrameCoder _coder;

  private LunaYuvVideoDecoder(LunaFrameCoder coder) => this._coder = coder;

  public static string CodecName => "Luna Lossless Video Codec (YUY2)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static LunaYuvVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(LunaFrameCoder.For(stream.Width, Math.Abs(stream.Height), yuv: true, CodecName));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = this._coder.Decode(packet.Data.Span);
    return true;
  }
}
