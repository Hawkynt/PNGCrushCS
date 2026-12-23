using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Toponoky (<c>LCKK</c>) on its lossless paths, every frame a key frame: fast (the vendor's
/// default) or, when the target stream already carries a slow lossless configuration, slow.
/// </summary>
/// <remarks>
/// Rung 2: written from <c>toponoky-format.md</c> (derived from the vendor's <c>toponoky.dll</c>
/// "1.0 beta"). Lossless eight-bit colour of any layout is accepted and converted to RGB24; anything
/// that would change a sample value is refused. The stream format is the vendor's 202 bytes with the
/// lossless configuration written.
/// <para/>
/// The path follows the target stream: an <c>LCKK</c> stream whose stream format holds the slow
/// lossless configuration is written slow (per-block predictor search and range-coded predictor
/// table); anything else, a lossy configuration included, is written fast. Lossy coding is never
/// written: it would add loss to a lossless pipeline.
/// Pictures of one or two pixels are refused: the vendor's block length for them is zero and the
/// vendor codec divides by it.
/// <para/>
/// <b>Checked against the vendor DLL run under Wine</b>, which is not an oracle CI can run, hence no
/// <see cref="VerifiedByAttribute"/> claim: for the same pictures the packets and the stream format are
/// byte-identical to the vendor's, odd widths and multi-frame clips included (the SHA-256 of vendor
/// packets is pinned in the tests).
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class ToponokyVideoEncoder : IVideoCodecEncoder<ToponokyVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LCKK");

  private readonly ToponokyFrameCoder _coder;
  private readonly MediaStreamInfo _stream;

  private ToponokyVideoEncoder(MediaStreamInfo stream, ToponokyFrameCoder coder, ToponokyConfiguration configuration) {
    this._coder = coder;
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 24,
      CodecPrivateData = configuration.StreamFormat(stream.Width, stream.Height, _Tag),
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "Toponoky";

  public static CodecTag Codec => _Tag;

  public static ToponokyVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException($"{CodecName} can only encode a video stream.");
    if (stream.Height < 0)
      throw new NotSupportedException($"{CodecName} writes bottom-up pictures with a positive height; {stream.Height} was given.");

    var configuration = _RequestedConfiguration(stream);
    return new(stream, ToponokyFrameCoder.For(stream.Width, stream.Height, configuration, CodecName), configuration);
  }

  /// <summary>Slow lossless when the target is an LCKK stream configured so; fast lossless otherwise.</summary>
  private static ToponokyConfiguration _RequestedConfiguration(MediaStreamInfo stream) {
    if (stream.Codec != _Tag)
      return ToponokyConfiguration.FastLossless;

    try {
      var requested = ToponokyConfiguration.Parse(stream.CodecPrivateData.Span, CodecName);
      return requested is { Lossy: false, Fast: false } ? requested : ToponokyConfiguration.FastLossless;
    } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
      return ToponokyConfiguration.FastLossless;
    }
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
