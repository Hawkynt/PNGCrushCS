using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes LR1A, the RGB24 half of the Luna Lossless Video Codec, every frame a key frame.
/// </summary>
/// <remarks>
/// Rung 2: written from <c>luna-codec-spec.md</c> (derived from the vendor's <c>lunar.dll</c> 1.02).
/// Lossless eight-bit colour of any layout is accepted and converted to RGB24; anything that would
/// change a sample value is refused.
/// <para/>
/// <b>Checked against the vendor DLL run under Wine</b>, which is not an oracle CI can run, hence no
/// <see cref="VerifiedByAttribute"/> claim: for pictures whose width is a multiple of eight the packets
/// are byte-identical to the vendor's (the SHA-256 of each vendor packet is pinned in the tests); for
/// other widths they differ only in the row padding, which the vendor fills from uninitialised memory
/// and this encoder with zeros, and the vendor decoder reads them back pixel for pixel.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class LunaRgbVideoEncoder : IVideoCodecEncoder<LunaRgbVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LR1A");

  private readonly LunaFrameCoder _coder;
  private readonly MediaStreamInfo _stream;

  private LunaRgbVideoEncoder(MediaStreamInfo stream, LunaFrameCoder coder) {
    this._coder = coder;
    this._stream = LunaStreamHeader.Describe(stream, _Tag, 24);
  }

  public static string CodecName => "Luna Lossless Video Codec (RGB24)";

  public static CodecTag Codec => _Tag;

  public static LunaRgbVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException($"{CodecName} can only encode a video stream.");

    return new(stream, LunaFrameCoder.For(stream.Width, stream.Height, yuv: false, CodecName));
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var picture = LosslessEncoderInput.Prepare(frame, PixelFormat.Rgb24, this._stream.Width, this._stream.Height, CodecName);
    packet = new(
      this._stream.Index,
      this._coder.Encode(picture),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}
