using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>The planes a Microcosm stream codes: channel count and sample width.</summary>
public enum MicrocosmLayout {
  /// <summary>Four 8-bit planes (R, G, B, A); source pixel format 32-bit ARGB.</summary>
  Rgba8,

  /// <summary>Three 8-bit planes (R, G, B); source pixel format 24-bit RGB.</summary>
  Rgb8,

  /// <summary>One 8-bit plane; source pixel format 8-bit grey (depth 40).</summary>
  Grey8,

  /// <summary>Four 16-bit planes; source pixel format <c>b64a</c>.</summary>
  Rgba16,

  /// <summary>Three 16-bit planes; source pixel format <c>b48r</c>.</summary>
  Rgb16,

  /// <summary>One 16-bit plane; source pixel format <c>b16g</c>.</summary>
  Grey16,
}

/// <summary>
/// Encodes Digital Anarchy Microcosm (QuickTime <c>Mczm</c>), every frame a key frame, choosing colour
/// transform, prediction and storage the way the vendor encoder does.
/// </summary>
/// <remarks>
/// Rung 2: written from <c>microcosm-codec-spec.md</c> (static analysis of the vendor's 1.3 QuickTime
/// components). Every layout the vendor encoder writes can be chosen with <see cref="MicrocosmLayout"/>.
/// Without a choice, a request that is itself a Microcosm sample description keeps the source pixel
/// format its extension atom names; otherwise a stream asking for 64 or 48 bits per pixel codes four
/// or three 16-bit planes, 40 bits (QuickTime's 8-bit grey depth) one 8-bit plane, and any other
/// stream four 8-bit planes. Eight-bit colour layouts take any picture that converts losslessly to
/// <see cref="PixelFormat.Rgba32"/> or <see cref="PixelFormat.Rgb24"/>; the grey layouts take
/// <see cref="PixelFormat.Gray8"/> or <see cref="PixelFormat.Gray16"/> and the 16-bit colour layouts
/// <see cref="PixelFormat.Rgba64"/> or <see cref="PixelFormat.Rgb48"/>. Anything that would change a sample value is refused. The frames are laid out as in the public
/// sample, the only layout real data confirms; the vendor's demo watermark is never drawn. The stream
/// description is the sample's visual sample entry with its <c>Mczm</c> extension atom.
/// <para/>
/// <b>Checked against the public sample</b>, not against a runnable vendor encoder (none could be run),
/// hence no <see cref="VerifiedByAttribute"/> claim: fed the sample's own decoded pictures, this encoder
/// writes the sample's packets byte for byte for frames 0-152; in frames 153-163 it picks a different
/// but equally decodable predictor table for the first plane. Sixteen-bit, three-channel and grey output
/// and the raw, run-length and plain range-coded methods are checked against the reference model only.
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

    var (channels, bits) = MicrocosmSampleDescription.TryReadSourceFormat(stream, out var layout)
      ? layout
      : stream.BitsPerPixel switch {
        64 => (4, 16),
        48 => (3, 16),
        40 => (1, 8),
        _ => (4, 8),
      };
    return new(stream, channels, bits);
  }

  /// <summary>Creates an encoder that codes the planes <paramref name="layout"/> names.</summary>
  public static MicrocosmVideoEncoder Create(MediaStreamInfo stream, MicrocosmLayout layout) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException($"{CodecName} can only encode a video stream.");
    if (stream.Width > ushort.MaxValue || stream.Height > ushort.MaxValue)
      throw new NotSupportedException($"A QuickTime sample description cannot state a {stream.Width}x{stream.Height} picture.");
    var (channels, bits) = layout switch {
      MicrocosmLayout.Rgba8 => (4, 8),
      MicrocosmLayout.Rgb8 => (3, 8),
      MicrocosmLayout.Grey8 => (1, 8),
      MicrocosmLayout.Rgba16 => (4, 16),
      MicrocosmLayout.Rgb16 => (3, 16),
      MicrocosmLayout.Grey16 => (1, 16),
      _ => throw new ArgumentOutOfRangeException(nameof(layout), layout, "Unknown Microcosm layout."),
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
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (this._bits == 8 && this._channels != 1) {
      var target = this._channels == 4 ? PixelFormat.Rgba32 : PixelFormat.Rgb24;
      var colour = LosslessEncoderInput.Prepare(frame, target, width, height, CodecName);
      var samples = new ushort[width * height * this._channels];
      for (var i = 0; i < samples.Length; ++i)
        samples[i] = colour.PixelData[i];
      return samples;
    }

    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != width || frame.Height != height)
      throw new InvalidDataException(
        $"{CodecName} geometry is fixed at {width}x{height} for the life of the stream; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    var source = (this._channels, this._bits, frame.Format) switch {
      (1, 8, PixelFormat.Gray8) or (1, 16, PixelFormat.Gray16) or (4, 16, PixelFormat.Rgba64) or (3, 16, PixelFormat.Rgb48) => frame,
      (4, 16, PixelFormat.Rgb48) => FastRawImageConverter.Convert(frame, PixelFormat.Rgba64),
      _ => throw new NotSupportedException(
        $"This {CodecName} stream codes {this._channels} {(this._bits == 8 ? "eight" : "sixteen")}-bit channel(s); a {frame.Format} picture is refused rather than converted."),
    };
    var count = width * height * this._channels;
    var words = new ushort[count];
    if (this._bits == 8) {
      for (var i = 0; i < count; ++i)
        words[i] = source.PixelData[i];
      return words;
    }
    for (var i = 0; i < count; ++i)
      words[i] = BinaryPrimitives.ReadUInt16BigEndian(source.PixelData.AsSpan(i * 2));
    return words;
  }
}
