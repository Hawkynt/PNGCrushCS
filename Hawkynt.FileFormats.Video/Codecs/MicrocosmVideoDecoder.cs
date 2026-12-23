using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Digital Anarchy Microcosm (QuickTime <c>Mczm</c>), a lossless intra-only codec of 2007:
/// one, three or four planes of 8- or 16-bit samples, each optionally predicted and stored raw,
/// run-length coded, range coded, or both.
/// </summary>
/// <remarks>
/// Rung 2: written from <c>microcosm-codec-spec.md</c>, which was derived by static analysis of the
/// vendor's QuickTime components <c>MicrocosmDecode.qtx</c>/<c>MicrocosmEncode.qtx</c> 1.3. The
/// components could not be run, so no vendor oracle exists. Every frame is a key frame and carries
/// its own channel count and sample width: four 8-bit channels decode to
/// <see cref="PixelFormat.Rgba32"/>, three to <see cref="PixelFormat.Rgb24"/>, one to
/// <see cref="PixelFormat.Gray8"/>, and 16-bit frames to <see cref="PixelFormat.Rgba64"/>,
/// <see cref="PixelFormat.Rgb48"/> or <see cref="PixelFormat.Gray16"/>. All plane versions are read,
/// including the adaptive predictor of version 0x00010001 that no known encoder writes.
/// <para/>
/// <b>Verified</b> against the one public sample (<c>Mczm.mov</c>, 164 frames of 320x136 RGBA): every
/// frame decodes, its planes consume the packet exactly, and re-encoding the decoded pictures gives
/// the sample's packets back byte for byte for frames 0-152. The demo watermark the unlicensed vendor
/// encoder drew is part of those pictures. Methods, sample widths and channel counts the sample does
/// not use are checked against the reference model only.
/// </remarks>
public sealed class MicrocosmVideoDecoder : IVideoCodecDecoder<MicrocosmVideoDecoder> {

  private readonly MicrocosmFrameDecoder _decoder;

  private MicrocosmVideoDecoder(MicrocosmFrameDecoder decoder) => this._decoder = decoder;

  public static string CodecName => "Digital Anarchy Microcosm (Mczm)";

  /// <summary>Takes only the case-exact <c>Mczm</c> tag; the Psygnosis Microcosm game format is a different codec.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.Equals(MicrocosmSampleDescription.Tag);
  }

  public static MicrocosmVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(MicrocosmFrameDecoder.For(stream.Width, Math.Abs(stream.Height), CodecName));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = this._decoder.Decode(packet.Data.Span);
    return true;
  }
}
