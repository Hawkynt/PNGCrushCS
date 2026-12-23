using System;
using System.IO;
using FileFormat.Codecs.Aslc;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes the Alparysoft Lossless Codec (<c>ASLC</c>) in the vendor encoder's default "real-time"
/// configuration: RGB24 source, median prediction, G/B−G/R−G decorrelation and static Huffman coding.
/// </summary>
/// <remarks>
/// Weights and code trees are those the vendor encoder produces for the same picture. Unlike the
/// vendor encoder, the code bits of each plane are padded to a whole 32-bit word, so the last
/// samples of a plane are not lost (see <c>Codecs/Aslc/SPEC.md</c>). The codec accepts only widths
/// that are a multiple of 8 and even heights; other geometry is refused.
/// </remarks>
public sealed class AslcVideoEncoder : IVideoCodecEncoder<AslcVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("ASLC");

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;

  private AslcVideoEncoder(MediaStreamInfo stream) {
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
      BitsPerPixel = 24,
      CodecPrivateData = AslcFormat.RealTimeRgb24.WriteBitmapInfo(this._width, this._height, 24),
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "Alparysoft Lossless";

  public static CodecTag Codec => _Tag;

  public static AslcVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("ASLC can only encode a video stream.");
    AslcFormat.RequireGeometry(stream.Width, Math.Abs(stream.Height), stream.Index);
    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var picture = LosslessEncoderInput.Prepare(frame, PixelFormat.Bgr24, this._width, this._height, CodecName);
    var width = this._width;
    var height = this._height;
    var count = width * height;
    var green = new byte[count];
    var blue = new byte[count];
    var red = new byte[count];
    var pixels = picture.PixelData;
    for (var y = 0; y < height; ++y) {
      // Planes hold bottom-up rows.
      var source = (height - 1 - y) * width * 3;
      var target = y * width;
      for (var x = 0; x < width; ++x) {
        var g = pixels[source + x * 3 + 1];
        green[target + x] = g;
        blue[target + x] = (byte)(pixels[source + x * 3] - g);
        red[target + x] = (byte)(pixels[source + x * 3 + 2] - g);
      }
    }

    using var output = new MemoryStream();
    var residuals = new byte[count];
    foreach (var plane in new[] { green, blue, red }) {
      AslcPlanes.Residuals(plane, residuals, width, height);
      AslcHuffman.Encode(residuals, output);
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

  public MediaStreamInfo DescribeStream() => this._stream;
}
