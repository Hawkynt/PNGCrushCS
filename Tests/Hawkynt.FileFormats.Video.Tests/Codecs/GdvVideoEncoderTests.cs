using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class GdvVideoEncoderTests {
  internal static MediaStreamInfo Requested(int width, int height, byte[]? palette = null) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("GDV "),
    Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    CodecPrivateData = palette ?? Array.Empty<byte>(),
  };

  [TestCase(1, 1)]
  [TestCase(7, 3)]
  [TestCase(320, 200)]
  [TestCase(1920, 1080)]
  public void RepresentableColorsRoundTripFromFreshDecoder(int width, int height) {
    var palette = new byte[768];
    palette[3] = 63;
    var encoder = VideoFormatRegistry.CreateEncoder(Requested(width, height, palette));
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; i += 3)
      pixels[i] = 252;
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder, Is.InstanceOf<GdvVideoEncoder>());
    // Native packets cannot hold a multi-megapixel flat picture with the simple 18-pixel runs.
    if (width == 1920) {
      Assert.Throws<NotSupportedException>(() => encoder.TryEncode(image, 0, out _));
      return;
    }
    Assert.That(encoder.TryEncode(image, 42, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(42));
    Assert.That(packet.Data.Length - 4, Is.LessThanOrEqualTo(65535));
    Assert.That(encoder.DescribeStream().CodecPrivateData.ToArray(), Is.EqualTo(palette));
    var decoder = GdvVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var result), Is.True);
    Assert.That(result.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  public void DefaultPaletteQuantizesNoisyFrameWithinBoundsAndFitsNativePacket() {
    const int width = 320, height = 200;
    var pixels = new byte[width * height * 3];
    new Random(1272).NextBytes(pixels);
    var encoder = GdvVideoEncoder.Create(Requested(width, height));
    Assert.That(encoder.TryEncode(new() {
      Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
    }, 0, out var packet), Is.True);
    Assert.That(packet.Data.Length - 4, Is.LessThanOrEqualTo(65535));
    var decoder = GdvVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    for (var i = 0; i < pixels.Length; ++i)
      if (Math.Abs(pixels[i] - frame.PixelData[i]) > (i % 3 == 2 ? 42 : 18))
        Assert.Fail($"Quantization exceeded its bound at sample {i}.");
  }

  [Test]
  public void CustomPaletteRefusesColorsItCannotRepresent() {
    var encoder = GdvVideoEncoder.Create(Requested(1, 1, new byte[768]));
    var frame = new RawImage { Width = 1, Height = 1, Format = PixelFormat.Rgb24, PixelData = [4, 0, 0] };
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(frame, 0, out _));
  }
}
