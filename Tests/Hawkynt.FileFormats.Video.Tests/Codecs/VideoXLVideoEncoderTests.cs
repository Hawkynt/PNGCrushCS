using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class VideoXLVideoEncoderTests {

  [TestCase(4, 1)]
  [TestCase(12, 5)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void GivenNativePlanes_EveryPacketIsIndependentAndWithinBound(int width, int height) {
    var stream = VideoXLVideoDecoderTests.Stream(width, height);
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var data = new byte[width * height * 3 / 2];
    var random = new Random(1461);
    for (var i = 0; i < 2; ++i) {
      random.NextBytes(data);
      var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv411P8, PixelData = data };
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.Data.Length, Is.EqualTo(width * height));
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(i));
      var decoder = VideoXLVideoDecoder.Create(encoder.DescribeStream());
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData.Length, Is.EqualTo(data.Length));
      Assert.That(data.Zip(decoded.PixelData, static (a, b) => Math.Abs(a - b)).Max(), Is.LessThanOrEqualTo(35));
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenExactSeeds_WritesCanonicalWord() {
    var encoder = VideoXLVideoEncoder.Create(VideoXLVideoDecoderTests.Stream(4, 1));
    var image = new RawImage { Width = 4, Height = 1, Format = PixelFormat.Yuv411P8, PixelData = [8, 10, 12, 14, 24, 32] };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 97, 16, 33, 4 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenUnalignedWidth_EncoderRefuses()
    => Assert.Throws<NotSupportedException>(() => VideoXLVideoEncoder.Create(VideoXLVideoDecoderTests.Stream(5, 1)));

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void GivenEncodedAvi_FFmpegDecodesIdenticalNativePlanes() {
    FFmpegOracle.RequireAvailable();
    const int width = 64, height = 13, count = 3;
    var encoder = VideoXLVideoEncoder.Create(VideoXLVideoDecoderTests.Stream(width, height));
    var decoder = VideoXLVideoDecoder.Create(encoder.DescribeStream());
    var packets = new CodedPacket[count];
    var expected = new byte[count * width * height * 3 / 2];
    var random = new Random(1461);
    for (var i = 0; i < count; ++i) {
      var data = new byte[width * height * 3 / 2];
      random.NextBytes(data);
      var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv411P8, PixelData = data };
      Assert.That(encoder.TryEncode(image, i, out packets[i]), Is.True);
      Assert.That(decoder.TryDecode(packets[i], out var decoded), Is.True);
      decoded.PixelData.CopyTo(expected, i * data.Length);
    }

    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var result = FFmpegOracle.TryDecodePicturesAs(path, width, height, count, "yuv411p", width * height * 3 / 2);
      Assert.That(result.Decoded, Is.True, result.Output);
      Assert.That(result.Pictures, Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }
}
