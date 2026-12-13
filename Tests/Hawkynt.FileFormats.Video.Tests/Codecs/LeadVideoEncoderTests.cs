using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class LeadVideoEncoderTests {

  [TestCase(1, 1)]
  [TestCase(17, 13)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void ConstantPlanesSurviveIndependentIntraPictures(int width, int height) {
    var encoder = LeadVideoEncoder.Create(_Stream(width, height));
    var image = _Image(width, height, false);
    Assert.That(encoder.TryEncode(image, 42, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(42));
    var decoder = LeadVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var result), Is.True);
    Assert.That(result.PixelData, Is.EqualTo(image.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void QuantizedGradientRemainsCloseToTheSource() {
    var encoder = LeadVideoEncoder.Create(_Stream(17, 13));
    var image = _Image(17, 13, true);
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    var decoder = LeadVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var result), Is.True);
    Assert.That(result.PixelData.Zip(image.PixelData, (a, b) => Math.Abs(a - b)).Max(), Is.LessThanOrEqualTo(4));
  }

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void EncoderOracle_FFmpegReadsProgressive444Avi() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 24;
    var encoder = LeadVideoEncoder.Create(_Stream(width, height));
    var source = _Image(width, height, true);
    Assert.That(encoder.TryEncode(source, 0, out var packet), Is.True);
    var decoder = LeadVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var result), Is.True);
    var path = Path.Combine(Path.GetTempPath(), $"lead-{Guid.NewGuid():N}.avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 1, "yuv444p", width * height * 3);
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels.Zip(result.PixelData, (a, b) => Math.Abs(a - b)).Max(), Is.LessThanOrEqualTo(1));
      Assert.That(pixels.Zip(source.PixelData, (a, b) => Math.Abs(a - b)).Max(), Is.LessThanOrEqualTo(4));
    } finally {
      File.Delete(path);
    }
  }

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height,
    TimeBase = new(1, 25), FrameRate = new(25, 1),
  };

  private static RawImage _Image(int width, int height, bool gradient) {
    var pixels = new byte[width * height * 3];
    for (var plane = 0; plane < 3; ++plane)
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      pixels[(plane * height + y) * width + x] = (byte)(64 + plane * 48 + (gradient ? x + y : 0));
    return new() { Width = width, Height = height, Format = PixelFormat.Yuv444P8, PixelData = pixels };
  }
}
