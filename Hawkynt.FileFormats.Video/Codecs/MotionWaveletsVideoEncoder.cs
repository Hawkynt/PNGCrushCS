using System;
using FileFormat.Bmp;
using FileFormat.Codecs.MotionWavelets;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes Aware Motion Wavelets (MWV1) as the intra pictures the vendor's VfW driver reads.</summary>
/// <remarks>
/// Writes what the vendor's own encoder writes for a progressive colour source: a version 6
/// configuration, an AA header with mid-grey offsets and the packet length, low bands coded
/// differentially (mode 5) and detail bands as biased absolute values (modes 9 and 10) or left out
/// (mode 0), with the vendor's rule for the number of transform levels. Pictures are converted to
/// BT.601 limited-range 4:2:0 first.
/// <para/>
/// The vendor encoder aims at a bit rate; this one quantises every band with the same effective
/// <see cref="Step"/> instead. Its sizes are the vendor encoder's: widths that are multiples of 16
/// from 80 to 2048 and heights that are multiples of 4 from 60 to 2048. Interlaced, grayscale and
/// text-overlay streams are not written.
/// </remarks>
[VerifiedBy(ConformanceOracle.VendorCodec)] // Packets decoded by the vendor's icmw_32.dll under Wine; see MotionWavelets/SPEC.md.
public sealed class MotionWaveletsVideoEncoder : IVideoCodecEncoder<MotionWaveletsVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MWV1");

  /// <summary>Smallest and largest quantisation step accepted.</summary>
  public const double MinimumStep = 0.0625;

  /// <inheritdoc cref="MinimumStep"/>
  public const double MaximumStep = 64;

  private readonly MediaStreamInfo _stream;
  private readonly MotionWaveletsLayout _layout;
  private double _step = 2;

  public static string CodecName => "Aware Motion Wavelets (MWV1)";

  public static CodecTag Codec => _Tag;

  /// <summary>
  /// The quantisation step in eight-bit sample units, from <see cref="MinimumStep"/> to <see cref="MaximumStep"/>.
  /// Smaller is better quality and larger packets; the default 2 gives about 40 dB on natural pictures.
  /// </summary>
  public double Step {
    get => this._step;
    set {
      if (!(value is >= MinimumStep and <= MaximumStep))
        throw new ArgumentOutOfRangeException(nameof(value), value, $"The MWV1 step must lie between {MinimumStep} and {MaximumStep}.");
      this._step = value;
    }
  }

  public static MotionWaveletsVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Aware Motion Wavelets can only encode a video stream.");
    var width = stream.Width;
    var height = Math.Abs(stream.Height);
    if (width % 16 != 0 || height % 4 != 0 || width < 80 || height < 60 || width > 2048 || height > 2048)
      throw new NotSupportedException(
        $"MWV1 is written only at widths that are multiples of 16 from 80 to 2048 and heights that are multiples of 4 "
        + $"from 60 to 2048, the sizes the vendor's encoder accepts; {width}x{height} was asked for.");
    return new(stream, width, height);
  }

  /// <summary>The vendor encoder's number of transform levels: halve while the long side stays above 39 and the short side large enough.</summary>
  internal static int LevelsFor(int width, int height) {
    var big = Math.Max(width, height);
    var small = Math.Min(width, height);
    var threshold = width < height ? 10 : 7;
    var levels = 0;
    while (levels < 4 && (big & ~1) > 39 && small >> 1 >= threshold) {
      big = (big + 1) / 2;
      small = (small + 1) / 2;
      ++levels;
    }
    return levels;
  }

  private MotionWaveletsVideoEncoder(MediaStreamInfo stream, int width, int height) {
    var configuration = MotionWaveletsLayout.Configuration(width, height, LevelsFor(width, height));
    this._layout = MotionWaveletsLayout.Parse(configuration);

    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize + MotionWaveletsLayout.ConfigurationSize,
      Width: width,
      Height: height,
      Planes: 1,
      BitsPerPixel: 24,
      Compression: unchecked((int)_Tag.Value),
      ImageSize: width * height * 3,
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize + MotionWaveletsLayout.ConfigurationSize];
    header.WriteTo(format);
    configuration.CopyTo(format, BitmapInfoHeader.StructSize);
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = width,
      Height = height,
      BitsPerPixel = 24,
      CodecPrivateData = format,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._layout.Width;
    var height = this._layout.Height;
    if (frame.Width != width || frame.Height != height)
      throw new ArgumentException($"A {frame.Width}x{frame.Height} picture was given to an MWV1 stream of {width}x{height}.", nameof(frame));

    var yuv = frame.Format == PixelFormat.Yuv420P8 ? frame
      : FastRawImageConverter.Convert(frame, PixelFormat.Yuv420P8, RawImageColorInfo.Bt601Limited);
    var lumaCount = width * height;
    var chromaCount = lumaCount / 4;
    var pixels = yuv.PixelData.AsSpan();
    var data = MotionWaveletsIntraWriter.Encode(this._layout, pixels[..lumaCount], pixels.Slice(lumaCount, chromaCount),
      pixels.Slice(lumaCount + chromaCount, chromaCount), this._step);

    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }
}
