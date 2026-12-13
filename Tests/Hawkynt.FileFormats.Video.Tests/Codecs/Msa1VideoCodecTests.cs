using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Msa1VideoCodecTests {

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MSA1"),
    Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
  };

  [TestCase(16, 16)]
  [TestCase(32, 48)]
  [TestCase(1920, 1088)]
  [Category("Unit")]
  public void NativePlanesRoundTripAcrossKeyRepeatAndChangedFrames(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    var pixels = new byte[width * height * 3 / 2];
    new Random(1524).NextBytes(pixels);
    var source = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
    for (var i = 0; i < 3; ++i) {
      if (i == 2)
        pixels[0] ^= 255;
      Assert.That(encoder.TryEncode(source, i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.EqualTo(i == 0));
      if (i == 1)
        Assert.That(packet.Data.Length, Is.EqualTo(27));
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(decoded.PixelData, Is.EqualTo(pixels));
    }
  }

  [Test]
  [Category("Unit")]
  public void FillBlocksAndFreshKeyframeAreExact() {
    var stream = _Stream(16, 16);
    var encoder = Msa1VideoEncoder.Create(stream);
    var pixels = new byte[384];
    pixels.AsSpan(0, 256).Fill(17);
    pixels.AsSpan(256, 64).Fill(240);
    pixels.AsSpan(320).Fill(128);
    Assert.That(encoder.TryEncode(new RawImage {
      Width = 16, Height = 16, Format = PixelFormat.Yuv420P8, PixelData = pixels,
    }, 0, out var packet), Is.True);
    var decoder = Msa1VideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void DctDcPredictionAndHaarReconstructNativeSamples() {
    // Constructed using the specified cumulative intervals with an unbounded integer:
    // Y: four DCT blocks, first DC delta +1, others zero, all AC EOB.
    // Cb: Haar low quadrant 10, all detail coefficients zero.
    // Cr: fill +128. Quality 50 means DC quantizer 16 and Haar scale 10.
    var header = new byte[27];
    header[15] = header[17] = 16;
    header[22] = 50;
    var entropy = Convert.FromHexString("6ccbc99b0000311e8cc1409f01ffdcdcdadd064f14140dd38282827400009071d3b080");
    var decoder = Msa1VideoDecoder.Create(_Stream(16, 16));
    Assert.That(decoder.TryDecode(new(0, (byte[])[.. header, .. entropy]), out var frame), Is.True);
    var expected = new byte[384];
    expected.AsSpan(0, 256).Fill(130);
    expected.AsSpan(256, 64).Fill(100);
    expected.AsSpan(320).Fill(128);
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void RefusesOddDimensionsAndTruncatedHeader() {
    Assert.That(() => Msa1VideoDecoder.Create(_Stream(17, 16)), Throws.TypeOf<NotSupportedException>());
    var decoder = Msa1VideoDecoder.Create(_Stream(16, 16));
    Assert.That(() => decoder.TryDecode(new(0, new byte[26]), out _), Throws.TypeOf<InvalidDataException>());
  }
}
