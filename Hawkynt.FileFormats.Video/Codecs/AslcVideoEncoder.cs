using System;
using System.IO;
using FileFormat.Codecs.Aslc;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes the Alparysoft Lossless Codec (<c>ASLC</c>). By default it writes the vendor encoder's default
/// "real-time" configuration: RGB24 source, median prediction, G/B−G/R−G decorrelation and static Huffman
/// coding. <see cref="AslcEncoderOptions"/> selects any other source layout, coder and option the codec defines.
/// </summary>
/// <remarks>
/// Weights and code trees are those the vendor encoder produces for the same picture. Unlike the
/// vendor encoder, the code bits of each plane are padded to a whole 32-bit word, so the last
/// samples of a plane are not lost (see <c>Codecs/Aslc/SPEC.md</c>). RGB sources take any picture that
/// converts to 8-bit RGB without loss (an RGB32 source codes no alpha, as the vendor's does); the
/// greyscale source takes <see cref="PixelFormat.Gray8"/>, 4:2:2 sources <see cref="PixelFormat.Yuv422P8"/> and 4:2:0
/// sources <see cref="PixelFormat.Yuv420P8"/>, so no colour conversion happens. The codec accepts only widths
/// that are a multiple of 8 and even heights; other geometry is refused. Two configurations the vendor decoder
/// cannot reproduce are refused: no prediction (it shifts every plane by a row) and greyscale with interlace
/// correction (it faults). The vendor decoder, run as a black box, decoded this encoder's packets in every source
/// layout and coder back to the input.
/// </remarks>
[VerifiedBy(ConformanceOracle.VendorCodec)] // Packets decoded by the vendor's aslcodec_vfw.dll under Wine; see Aslc/SPEC.md.
public sealed class AslcVideoEncoder : IVideoCodecEncoder<AslcVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("ASLC");

  private readonly MediaStreamInfo _stream;
  private readonly AslcFormat _format;
  private readonly int _width;
  private readonly int _height;

  private AslcVideoEncoder(MediaStreamInfo stream, AslcFormat format) {
    this._format = format;
    this._width = stream.Width;
    this._height = Math.Abs(stream.Height);
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = this._width,
      Height = this._height,
      BitsPerPixel = _BitsPerPixel(format.Source),
      CodecPrivateData = format.WriteBitmapInfo(this._width, this._height, _BitsPerPixel(format.Source)),
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "Alparysoft Lossless";

  public static CodecTag Codec => _Tag;

  public static AslcVideoEncoder Create(MediaStreamInfo stream) => Create(stream, new AslcEncoderOptions());

  /// <summary>Creates an encoder writing the configuration <paramref name="options"/> names.</summary>
  public static AslcVideoEncoder Create(MediaStreamInfo stream, AslcEncoderOptions options) {
    ArgumentNullException.ThrowIfNull(stream);
    ArgumentNullException.ThrowIfNull(options);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("ASLC can only encode a video stream.");
    AslcFormat.RequireGeometry(stream.Width, Math.Abs(stream.Height), stream.Index);
    if (!options.Prediction)
      throw new NotSupportedException(
        "ASLC without prediction cannot be lossless: the vendor decoder shifts every plane up one row and zeroes its last row, so it is not written.");
    if (options.Interlace && options.Source == AslcSource.Grey)
      throw new NotSupportedException("ASLC greyscale with interlace correction makes the vendor decoder fault; it is not written.");
    return new(stream, AslcFormat.From(options));
  }

  // The bit depth the vendor encoder's output format states for each source.
  private static int _BitsPerPixel(AslcSource source) => source switch {
    AslcSource.Rgb24 => 24,
    AslcSource.Rgb32 => 32,
    AslcSource.Grey => 8,
    AslcSource.Yv12 or AslcSource.I420 => 12,
    _ => 16,
  };

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var planes = this._format.Source switch {
      AslcSource.Grey => this._GreyPlanes(frame),
      AslcSource.Yuy2 or AslcSource.Uyvy or AslcSource.Yvyu => this._YuvPlanes(frame, PixelFormat.Yuv422P8, this._height),
      AslcSource.Yv12 or AslcSource.I420 => this._YuvPlanes(frame, PixelFormat.Yuv420P8, this._height / 2),
      _ => this._RgbPlanes(frame),
    };

    using var output = new MemoryStream();
    var dimensions = this._format.Planes(this._width, this._height);
    var residuals = new byte[this._width * this._height];
    for (var p = 0; p < planes.Length; ++p) {
      var (w, h) = dimensions[p];
      var plane = residuals.AsSpan(0, w * h);
      AslcPlanes.Residuals(planes[p], plane, w, h);
      if (!this._format.EntropyCoded)
        output.Write(plane);
      else if (this._format.Coder == AslcFormat.CODER_HUFFMAN)
        AslcHuffman.Encode(plane, output);
      else
        AslcLzw.Encode(plane, output, this._format.CoderParameter);
    }

    packet = new(
      this._stream.Index,
      output.ToArray(),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }

  // RGB planes hold bottom-up rows: RGB24 codes G, B, R and RGB32 B, G, R, with B and R as differences from G when decorrelating.
  private byte[][] _RgbPlanes(RawImage frame) {
    var picture = LosslessEncoderInput.Prepare(frame, PixelFormat.Bgr24, this._width, this._height, CodecName);
    var width = this._width;
    var height = this._height;
    var count = width * height;
    var green = new byte[count];
    var blue = new byte[count];
    var red = new byte[count];
    var pixels = picture.PixelData;
    var decorrelate = this._format.Decorrelate;
    for (var y = 0; y < height; ++y) {
      var source = (height - 1 - y) * width * 3;
      var target = this._format.PlaneRow(y, height, 0) * width;
      for (var x = 0; x < width; ++x) {
        var g = pixels[source + x * 3 + 1];
        green[target + x] = g;
        blue[target + x] = decorrelate ? (byte)(pixels[source + x * 3] - g) : pixels[source + x * 3];
        red[target + x] = decorrelate ? (byte)(pixels[source + x * 3 + 2] - g) : pixels[source + x * 3 + 2];
      }
    }
    return this._format.Source == AslcSource.Rgb32 ? [blue, green, red] : [green, blue, red];
  }

  private byte[][] _GreyPlanes(RawImage frame) {
    var picture = _Require(frame, PixelFormat.Gray8, this._width, this._height);
    var width = this._width;
    var height = this._height;
    var plane = new byte[width * height];
    for (var y = 0; y < height; ++y)
      picture.PixelData.AsSpan((height - 1 - y) * width, width).CopyTo(plane.AsSpan(this._format.PlaneRow(y, height, 0) * width));
    return [plane, [], []];
  }

  private byte[][] _YuvPlanes(RawImage frame, PixelFormat format, int chromaHeight) {
    var picture = _Require(frame, format, this._width, this._height);
    var width = this._width;
    var lumaSize = width * this._height;
    var chromaSize = width / 2 * chromaHeight;
    var data = picture.PixelData.AsSpan();
    var first = this._format.VFirst ? lumaSize + chromaSize : lumaSize;
    var second = this._format.VFirst ? lumaSize : lumaSize + chromaSize;
    return [
      this._Interlace(data[..lumaSize], width, this._height, 0),
      this._Interlace(data.Slice(first, chromaSize), width / 2, chromaHeight, 1),
      this._Interlace(data.Slice(second, chromaSize), width / 2, chromaHeight, 2),
    ];
  }

  private byte[] _Interlace(ReadOnlySpan<byte> rows, int width, int height, int index) {
    var plane = new byte[width * height];
    for (var y = 0; y < height; ++y)
      rows.Slice(y * width, width).CopyTo(plane.AsSpan(this._format.PlaneRow(y, height, index) * width));
    return plane;
  }

  // Greyscale and YUV sources are coded exactly as given; converting another format into them would change samples.
  private static RawImage _Require(RawImage frame, PixelFormat format, int width, int height) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != width || frame.Height != height)
      throw new InvalidDataException($"{CodecName} geometry is fixed at {width}x{height} for the life of the stream; received {frame.Width}x{frame.Height}.");
    if (frame.Format != format)
      throw new NotSupportedException($"This {CodecName} stream codes {format} pictures; a {frame.Format} picture would need a lossy conversion, so it is refused.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared format and dimensions.");
    return frame;
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}
