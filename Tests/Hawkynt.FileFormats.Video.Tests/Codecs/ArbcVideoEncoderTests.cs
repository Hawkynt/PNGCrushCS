using System;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
[Category("Unit")]
public sealed class ArbcVideoEncoderTests {
  [TestCase(1, 1)]
  [TestCase(17, 11)]
  [TestCase(1024, 4)]
  public void EveryPictureIsAnIndependentExactKeyFrame(int width, int height) {
    var encoder = ArbcVideoEncoder.Create(_Stream(width, height));
    var random = new Random(1274);
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[width * height * 3];
      random.NextBytes(pixels);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
      }, i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(i));
      var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
      Assert.That(decoder.TryDecode(packet, out var image), Is.True);
      Assert.That(image.PixelData, Is.EqualTo(pixels));
    }
  }

  [Test]
  public void WriterRefusesGeometryBeyondPixelAddressRange()
    => Assert.Throws<NotSupportedException>(() => ArbcVideoEncoder.Create(_Stream(1025, 1)));

  [Test]
  public void WriterRefusesMoreThan65535Colours() {
    const int size = 256;
    var encoder = ArbcVideoEncoder.Create(_Stream(size, size));
    var pixels = new byte[size * size * 3];
    for (var i = 0; i < size * size; ++i) {
      pixels[i * 3] = (byte)i;
      pixels[i * 3 + 1] = (byte)(i >> 8);
    }
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(new RawImage {
      Width = size, Height = size, Format = PixelFormat.Rgb24, PixelData = pixels,
    }, 0, out _));
  }

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ARBC"),
    Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
  };
}
