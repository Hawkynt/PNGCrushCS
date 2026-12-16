using System;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class SanmVideoEncoderTests {

  [TestCase(8, 8)]
  [TestCase(13, 9)]
  [Category("Unit")]
  public void IndependentRgb565FramesRoundTrip(int width, int height) {
    var encoder = SanmVideoEncoder.Create(SanmVideoDecoderTests.Stream(width, height));
    var stream = encoder.DescribeStream();
    Assert.That(SanmVideoDecoder.Accepts(stream), Is.True);
    var random = new Random(1312);
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[width * height * 2];
      random.NextBytes(pixels);
      var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb565, PixelData = pixels };
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(i));
      Assert.That(packet.Data.Span[18], Is.Zero);
      var decoder = SanmVideoDecoder.Create(stream);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(pixels));
    }
  }

  [TestCase(2, 2)]
  [TestCase(129, 5)]
  [TestCase(640, 480)]
  [Category("Unit")]
  public void IndexedFramesAndChangingPalettesRoundTripAtKeyframes(int width, int height) {
    var extra = new byte[1026];
    extra[0] = 2;
    var encoder = SanmVideoEncoder.Create(SanmVideoDecoderTests.Stream(width, height, extra));
    var stream = encoder.DescribeStream();
    var random = new Random(1312);
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[width * height];
      var palette = new byte[768];
      random.NextBytes(pixels);
      random.NextBytes(palette);
      pixels[0] = 0;
      var image = new RawImage {
        Width = width, Height = height, Format = PixelFormat.Indexed8,
        PixelData = pixels, Palette = palette, PaletteCount = 256,
      };
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      var decoder = SanmVideoDecoder.Create(stream);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(pixels));
      Assert.That(decoded.Palette, Is.EqualTo(palette));
    }
  }

  [Test]
  [Category("Unit")]
  public void RejectsQuantizationAndIllegalDimensions() {
    Assert.Throws<NotSupportedException>(() => SanmVideoEncoder.Create(SanmVideoDecoderTests.Stream(801, 8)));
    var encoder = SanmVideoEncoder.Create(SanmVideoDecoderTests.Stream());
    var image = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] };
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(image, 0, out _));
  }
}
