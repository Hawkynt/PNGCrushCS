using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Dirac;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes SMPTE VC-2 high-quality-profile intra video, every frame a self-contained sequence.
/// </summary>
/// <remarks>
/// Written from SMPTE ST 2042-1:2022 (see Dirac/DiracSequenceEncoder.cs for what each part follows) and
/// checked by decoding what it writes with FFmpeg's Dirac decoder and with this package's, which must
/// agree sample for sample; field-coded output, which FFmpeg does not read, is checked against the
/// reference decoder of the standard's conformance suite instead.
/// <para/>
/// <b>Pictures go in as they are coded.</b> Planar Y'CbCr at 4:2:0, 4:2:2 or 4:4:4 and eight, ten or
/// twelve bits is coded without conversion; any other picture is converted to eight-bit 4:2:0 (4:4:4
/// when a dimension is odd, which 4:2:0 cannot hold). The first picture fixes the stream's format and
/// later ones are converted to it.
/// <para/>
/// <b>Lossless by default.</b> Quantisation index 0 with the LeGall (5,3) filter over three levels
/// reproduces every sample exactly; <see cref="DiracEncoderOptions"/> chooses any of the seven filters,
/// a coarser quantiser or a size budget per picture sample.
/// <para/>
/// <b>Version 3 on request.</b> Transforms with further levels across only or another filter along the rows, and
/// pictures cut into fragments, make the stream VC-2 version 3. FFmpeg decodes none of that; the reference
/// decoder of the standard's conformance suite does and is what they are checked against.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class DiracVideoEncoder : IVideoCodecEncoder<DiracVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("drac");

  private readonly MediaStreamInfo _requested;
  private readonly DiracEncoderOptions _options;
  private DiracSequenceEncoder? _encoder;
  private PixelFormat _format;
  private int _width;
  private int _height;
  private MediaStreamInfo? _stream;

  private DiracVideoEncoder(MediaStreamInfo stream, DiracEncoderOptions options) {
    this._requested = stream;
    this._options = options;
  }

  public static string CodecName => "BBC Dirac / SMPTE VC-2";

  public static CodecTag Codec => _Tag;

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
           && (stream.Codec.EqualsIgnoringCase(_Tag) || string.Equals(stream.CodecId, "V_DIRAC", StringComparison.OrdinalIgnoreCase));
  }

  public static DiracVideoEncoder Create(MediaStreamInfo stream) => Create(stream, new());

  public static DiracVideoEncoder Create(MediaStreamInfo stream, DiracEncoderOptions options) {
    ArgumentNullException.ThrowIfNull(stream);
    ArgumentNullException.ThrowIfNull(options);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException($"VC-2 codes video, and stream {stream.Index} is {stream.Kind}.");
    if (options.Wavelet is < 0 or > 6)
      throw new ArgumentOutOfRangeException(nameof(options), options.Wavelet, "ST 2042-1 Table 15 defines wavelet indices 0 to 6.");
    if (options.Depth is < 0 or > DiracStreamDecoder.MaximumWaveletDepth)
      throw new ArgumentOutOfRangeException(nameof(options), options.Depth, $"Transform depths 0 to {DiracStreamDecoder.MaximumWaveletDepth} are written.");
    if (options.HorizontalWavelet is < 0 or > 6)
      throw new ArgumentOutOfRangeException(nameof(options), options.HorizontalWavelet, "ST 2042-1 Table 15 defines wavelet indices 0 to 6.");
    if (options.HorizontalDepth < 0 || options.HorizontalDepth > DiracStreamDecoder.MaximumWaveletDepth - options.Depth)
      throw new ArgumentOutOfRangeException(
        nameof(options), options.HorizontalDepth, $"At most {DiracStreamDecoder.MaximumWaveletDepth} transform levels are written, those across only included.");
    if (options.SlicesPerFragment is < 0 or > ushort.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(options), options.SlicesPerFragment, $"A VC-2 fragment holds up to {ushort.MaxValue} slices.");
    if (options.Quantiser is < 0 or > DiracQuantiser.MaximumIndex)
      throw new ArgumentOutOfRangeException(nameof(options), options.Quantiser, "A VC-2 high-quality slice states quantisation indices 0 to 255.");
    if (options.SliceWidth < 1 || options.SliceHeight < 1)
      throw new ArgumentOutOfRangeException(nameof(options), "A VC-2 slice is at least one sample each way.");

    return new(stream, options);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (this._encoder == null)
      this._Start(frame);
    else if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException($"This VC-2 stream is {this._width}x{this._height}; a picture of {frame.Width}x{frame.Height} arrived.");

    var data = this._encoder!.Encode(this._Planes(frame));
    packet = new(
      this._requested.Index,
      data,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }

  public IEnumerable<CodedPacket> Flush() => [];

  public MediaStreamInfo DescribeStream()
    => this._stream ??= new() {
      Index = this._requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "V_DIRAC",
      TimeBase = this._requested.TimeBase,
      FrameRate = this._requested.FrameRate,
      Width = this._width > 0 ? this._width : this._requested.Width,
      Height = this._height > 0 ? this._height : this._requested.Height,
      BitsPerPixel = 24,
      Name = this._requested.Name,
      Language = this._requested.Language,
    };

  private void _Start(RawImage frame) {
    if (frame.Width <= 0 || frame.Height <= 0 || frame.Width > DiracSequenceHeader.MaximumDimension || frame.Height > DiracSequenceHeader.MaximumDimension)
      throw new NotSupportedException($"A {frame.Width}x{frame.Height} picture is outside the 1 to {DiracSequenceHeader.MaximumDimension} samples each way written here.");

    var format = frame.Format switch {
      PixelFormat.Yuv420P8 or PixelFormat.Yuv422P8 or PixelFormat.Yuv444P8
        or PixelFormat.Yuv420P10 or PixelFormat.Yuv422P10 or PixelFormat.Yuv444P10
        or PixelFormat.Yuv420P12 or PixelFormat.Yuv422P12 or PixelFormat.Yuv444P12 => frame.Format,
      _ => frame.Width % 2 == 0 && frame.Height % 2 == 0 ? PixelFormat.Yuv420P8 : PixelFormat.Yuv444P8,
    };

    var (chromaFormat, depth) = _Describe(format);
    var shiftX = chromaFormat == 0 ? 0 : 1;
    var shiftY = chromaFormat == 2 ? 1 : 0;
    if (frame.Width % (1 << shiftX) != 0 || frame.Height % (1 << shiftY) != 0)
      throw new NotSupportedException($"A {frame.Width}x{frame.Height} picture is not a whole number of {format} colour difference samples.");
    if (this._options.FieldCoding && frame.Height % (2 << shiftY) != 0)
      throw new NotSupportedException($"A {frame.Width}x{frame.Height} {format} frame does not divide into two fields of whole colour difference rows.");

    var rate = this._requested.FrameRate;
    (int, int) frameRate = rate.Numerator > 0 && rate.Denominator > 0 && rate.Numerator <= int.MaxValue && rate.Denominator <= int.MaxValue
      ? ((int)rate.Numerator, (int)rate.Denominator)
      : (25, 1);

    this._format = format;
    this._width = frame.Width;
    this._height = frame.Height;
    var color = frame.ColorInfo;
    var colorSpec = color?.Matrix switch {
      RawMatrixCoefficients.Bt709 => 3,
      RawMatrixCoefficients.Bt601 => color.Primaries == RawColorPrimaries.Bt470Bg ? 2 : 1,
      _ => -1,
    };
    this._encoder = new(this._options, frame.Width, frame.Height, chromaFormat, depth, color?.Range == RawColorRange.Full, colorSpec, frameRate);
  }

  private static (int ChromaFormat, int Depth) _Describe(PixelFormat format) => format switch {
    PixelFormat.Yuv444P8 => (0, 8),
    PixelFormat.Yuv422P8 => (1, 8),
    PixelFormat.Yuv420P8 => (2, 8),
    PixelFormat.Yuv444P10 => (0, 10),
    PixelFormat.Yuv422P10 => (1, 10),
    PixelFormat.Yuv420P10 => (2, 10),
    PixelFormat.Yuv444P12 => (0, 12),
    PixelFormat.Yuv422P12 => (1, 12),
    _ => (2, 12),
  };

  private int[][] _Planes(RawImage frame) {
    var (chromaFormat, depth) = _Describe(this._format);
    var chromaWidth = chromaFormat == 0 ? frame.Width : frame.Width / 2;
    var chromaHeight = chromaFormat == 2 ? frame.Height / 2 : frame.Height;

    RawImage source;
    if (frame.Format == this._format)
      source = frame;
    else if (depth == 8)
      source = new() {
        Width = frame.Width, Height = frame.Height, Format = this._format,
        PixelData = RawYuvPlanes.Subsampled(frame, this._format, chromaWidth, chromaHeight),
      };
    else
      source = FastRawImageConverter.Convert(frame, this._format);

    if (!source.HasEnoughPixelData)
      throw new InvalidDataException("The picture does not hold enough pixel data for its stated format and size.");

    var planes = new int[3][];
    for (var c = 0; c < 3; ++c) {
      var count = c == 0 ? frame.Width * frame.Height : chromaWidth * chromaHeight;
      var bytes = source.GetPlaneData(c);
      var samples = new int[count];
      var maximum = (1 << depth) - 1;
      for (var i = 0; i < count; ++i)
        samples[i] = depth == 8 ? bytes[i] : Math.Min(bytes[2 * i] | (bytes[2 * i + 1] << 8), maximum);
      planes[c] = samples;
    }

    return planes;
  }
}
