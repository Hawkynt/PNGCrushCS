using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes LY1A, the YUY2 half of the Luna Lossless Video Codec, every frame a key frame.
/// </summary>
/// <remarks>
/// Rung 2: written from <c>luna-codec-spec.md</c> (derived from the vendor's <c>lunay.dll</c> 1.02).
/// Takes <see cref="PixelFormat.Yuv422P8"/> pictures only: any other layout would need a colour
/// conversion, which a lossless codec refuses rather than quietly applies. An odd width is refused.
/// <para/>
/// <b>Checked against the vendor DLL run under Wine</b>, which is not an oracle CI can run, hence no
/// <see cref="VerifiedByAttribute"/> claim: byte-identical packets wherever the vendor left its row
/// padding at zero, and otherwise packets the vendor decoder reads back sample for sample.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class LunaYuvVideoEncoder : IVideoCodecEncoder<LunaYuvVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LY1A");

  private readonly LunaFrameCoder _coder;
  private readonly MediaStreamInfo _stream;

  private LunaYuvVideoEncoder(MediaStreamInfo stream, LunaFrameCoder coder) {
    this._coder = coder;
    this._stream = LunaStreamHeader.Describe(stream, _Tag, 16);
  }

  public static string CodecName => "Luna Lossless Video Codec (YUY2)";

  public static CodecTag Codec => _Tag;

  public static LunaYuvVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException($"{CodecName} can only encode a video stream.");

    return new(stream, LunaFrameCoder.For(stream.Width, stream.Height, yuv: true, CodecName));
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException(
        $"{CodecName} geometry is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");
    if (frame.Format != PixelFormat.Yuv422P8)
      throw new NotSupportedException(
        $"{CodecName} codes YUV 4:2:2 samples and needs {PixelFormat.Yuv422P8} input; {frame.Format} would need a colour "
        + "conversion, so it is refused rather than changed before a lossless coding.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    packet = new(
      this._stream.Index,
      this._coder.Encode(frame),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}
