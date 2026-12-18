using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Digital Anarchy Microcosm (QuickTime <c>Mczm</c>), every frame a key frame, choosing colour
/// transform, prediction and storage the way the vendor encoder does.
/// </summary>
/// <remarks>
/// Rung 2: written from <c>microcosm-codec-spec.md</c> (static analysis of the vendor's 1.3 QuickTime
/// components). A stream asking for 64 or 48 bits per pixel codes four or three 16-bit planes from
/// <see cref="PixelFormat.Rgba64"/> or <see cref="PixelFormat.Rgb48"/>; any other stream codes four
/// 8-bit planes from any picture that converts losslessly to <see cref="PixelFormat.Rgba32"/>, and
/// anything that would change a sample value is refused. The frames are laid out as in the public
/// sample, the only layout real data confirms; the vendor's demo watermark is never drawn. The stream
/// description is the sample's visual sample entry with its <c>Mczm</c> extension atom.
/// <para/>
/// <b>Checked against the public sample</b>, not against a runnable vendor encoder (none could be run),
/// hence no <see cref="VerifiedByAttribute"/> claim: fed the sample's own decoded pictures, this encoder
/// writes the sample's packets byte for byte for frames 0-152; in frames 153-163 it picks a different
/// but equally decodable predictor table for the first plane. Sixteen-bit and three-channel output and
/// the raw, run-length and plain range-coded methods are checked against the reference model only.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class MicrocosmVideoEncoder : IVideoCodecEncoder<MicrocosmVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly MicrocosmFrameEncoder _encoder;
  private readonly int _channels;
  private readonly int _bits;

  private MicrocosmVideoEncoder(MediaStreamInfo requested, int channels, int bits) {
    this._channels = channels;
    this._bits = bits;
    this._encoder = new(requested.Width, requested.Height, channels, bits, CodecName);
    this._stream = MicrocosmSampleDescription.Describe(requested, channels, bits);
  }

  public static string CodecName => "Digital Anarchy Microcosm (Mczm)";

  public static CodecTag Codec => MicrocosmSampleDescription.Tag;

  /// <summary>Takes only the case-exact <c>Mczm</c> tag.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Codec.Equals(MicrocosmSampleDescription.Tag);
  }

  public static MicrocosmVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException($"{CodecName} can only encode a video stream.");
    if (stream.Width > ushort.MaxValue || stream.Height > ushort.MaxValue)
      throw new NotSupportedException($"A QuickTime sample description cannot state a {stream.Width}x{stream.Height} picture.");

    var (channels, bits) = stream.BitsPerPixel switch {
      64 => (4, 16),
      48 => (3, 16),
      _ => (4, 8),
    };
    return new(stream, channels, bits);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    packet = new(
      this._stream.Index,
      this._encoder.Encode(this._Samples(frame)),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  private ushort[] _Samples(RawImage frame) {
    if (this._bits == 8) {
      var rgba = LosslessEncoderInput.Prepare(frame, PixelFormat.Rgba32, this._stream.Width, this._stream.Height, CodecName);
      var samples = new ushort[this._stream.Width * this._stream.Height * 4];
      for (var i = 0; i < samples.Length; ++i)
        samples[i] = rgba.PixelData[i];
      return samples;
    }

    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException(
        $"{CodecName} geometry is fixed at {this._stream.Width}x{this._stream.Height} for the life of the stream; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    var source = (this._channels, frame.Format) switch {
      (4, PixelFormat.Rgba64) or (3, PixelFormat.Rgb48) => frame,
      (4, PixelFormat.Rgb48) => FastRawImageConverter.Convert(frame, PixelFormat.Rgba64),
      _ => throw new NotSupportedException(
        $"This {CodecName} stream codes {this._channels} sixteen-bit channels; a {frame.Format} picture is refused rather than converted."),
    };
    var words = new ushort[this._stream.Width * this._stream.Height * this._channels];
    for (var i = 0; i < words.Length; ++i)
      words[i] = BinaryPrimitives.ReadUInt16BigEndian(source.PixelData.AsSpan(i * 2));
    return words;
  }
}
