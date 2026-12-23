using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Toponoky (<c>LCKK</c>, VideoSoft.org, 2006): intra-only 24-bit RGB, coded lossless (fast:
/// MED prediction; slow: a choice of 22 predictors per 4x4 block) or lossy (quantised YCbCr DPCM,
/// optionally with halved chroma), all through one histogram-split residual coder.
/// </summary>
/// <remarks>
/// Rung 2: written from <c>toponoky-format.md</c>, which was derived from the vendor's
/// <c>toponoky.dll</c> "1.0 beta" by static analysis and checked by running that DLL under Wine. The
/// coding path is read from the configuration record the stream format carries after its
/// BITMAPINFOHEADER; a stream without it is refused. Output is <see cref="PixelFormat.Rgb24"/>, top row
/// first.
/// <para/>
/// <b>Verified</b> against frames the vendor decoder produced from packets of its own encoder, in every
/// mode: fast and slow lossless, lossy quality 0, 1, 2 and the out-of-range 3, with and without chroma
/// resampling, odd widths included. Two places differ from the vendor on purpose or reproduce a vendor
/// defect, both described in the specification: slow lossless pictures too small for a single 4x4
/// block are decoded as their stream says (the vendor decoder skips the table its encoder wrote and
/// shows garbage), and lossy pictures without resampling come out sheared exactly as the vendor shows
/// them whenever the row padding is not empty, because that path codes the padding as pixels.
/// </remarks>
public sealed class ToponokyVideoDecoder : IVideoCodecDecoder<ToponokyVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LCKK");

  private readonly ToponokyFrameCoder _coder;

  private ToponokyVideoDecoder(ToponokyFrameCoder coder) => this._coder = coder;

  public static string CodecName => "Toponoky";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec == _Tag;
  }

  public static ToponokyVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var configuration = ToponokyConfiguration.Parse(stream.CodecPrivateData.Span, $"{CodecName} (LCKK)");
    return new(ToponokyFrameCoder.For(stream.Width, stream.Height, configuration, CodecName));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = this._coder.Decode(packet.Data.Span);
    return true;
  }
}
