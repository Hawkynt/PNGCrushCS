using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes LR1A, the RGB24 half of the Luna Lossless Video Codec (Russian Blue Software, 2004-2009):
/// red, green and blue planes, each coded as a left-then-top difference through a static range coder.
/// </summary>
/// <remarks>
/// Rung 2: written from <c>luna-codec-spec.md</c>, which was derived from the vendor's
/// <c>lunar.dll</c> 1.02 by static analysis and checked by running that DLL under Wine. Every frame
/// is a key frame. Output is <see cref="PixelFormat.Rgb24"/>, top row first; the coded rows are the
/// bottom-up DIB rows the VfW codec was handed.
/// <para/>
/// <b>Verified</b> against packets the vendor encoder wrote for synthetic pictures, including ones
/// whose row padding carries the vendor's uninitialised memory: every pixel reconstructed exactly.
/// </remarks>
public sealed class LunaRgbVideoDecoder : IVideoCodecDecoder<LunaRgbVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LR1A");

  private readonly LunaFrameCoder _coder;

  private LunaRgbVideoDecoder(LunaFrameCoder coder) => this._coder = coder;

  public static string CodecName => "Luna Lossless Video Codec (RGB24)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static LunaRgbVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(LunaFrameCoder.For(stream.Width, Math.Abs(stream.Height), yuv: false, CodecName));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = this._coder.Decode(packet.Data.Span);
    return true;
  }
}
