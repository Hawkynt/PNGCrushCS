using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class BethesdaVidVideoTests {

  private static MediaStreamInfo _Stream(int width = 3, int height = 2) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VID\0"),
    CodecId = "bethsoftvid", Width = width, Height = height, BitsPerPixel = 8,
  };

  [Test]
  [Category("Unit")]
  public void PaletteAndIntraRunsProduceIndexedPixels() {
    var decoder = BethesdaVidVideoDecoder.Create(_Stream());
    var palette = new byte[769];
    palette[0] = 2;
    palette[4] = 63;
    palette[5] = 16;
    palette[6] = 1;
    Assert.That(decoder.TryDecode(new(0, palette), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, new byte[] { 3, 0x84, 1, 2, 2, 3 }), out var image), Is.True);
    Assert.Multiple(() => {
      Assert.That(image.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(image.PixelData, Is.EqualTo(new byte[] { 1, 1, 1, 1, 2, 3 }));
      Assert.That(image.Palette!.AsSpan(3, 3).ToArray(), Is.EqualTo(new byte[] { 255, 65, 4 }));
      Assert.That(image.PaletteCount, Is.EqualTo(256));
    });
  }

  [Test]
  [Category("Unit")]
  public void DeltaAndRowOffsetPreserveUntouchedPixels() {
    var decoder = BethesdaVidVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, new byte[] { 3, 0x86, 7 }), out var first), Is.True);
    Assert.That(decoder.TryDecode(new(0, new byte[] { 1, 0x82, 2, 8, 9, 0 }), out var second), Is.True);
    Assert.That(decoder.TryDecode(new(0, new byte[] { 4, 1, 0, 0x81, 1, 6, 0 }), out var third), Is.True);
    Assert.That(first.PixelData, Is.EqualTo(new byte[] { 7, 7, 7, 7, 7, 7 }));
    Assert.That(second.PixelData, Is.EqualTo(new byte[] { 7, 7, 8, 9, 7, 7 }));
    Assert.That(third.PixelData, Is.EqualTo(new byte[] { 7, 7, 8, 9, 6, 7 }));
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(third.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void MalformedFramesDoNotModifyPriorPicture() {
    var decoder = BethesdaVidVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, new byte[] { 3, 0x86, 7 }), out _), Is.True);
    foreach (var bytes in new byte[][] {
      [1, 1, 9, 0x86], [1, 2, 9], [4, 2, 0, 0], [3, 0x86], [2, 0], [3, 0],
    })
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, bytes), out _));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 1, 0 }), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(Enumerable.Repeat((byte)7, 6)));
  }

  [Test]
  [Category("Unit")]
  public void RegistryRecognizesTheCodec() {
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<BethesdaVidVideoDecoder>());
  }

  [TestCase(1, 1)]
  [TestCase(129, 3)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void EncodedFramesAreIndependentSeekPoints(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = BethesdaVidVideoEncoder.Create(stream);
    var pixels = new byte[width * height];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)((i / 131) & 1);
    var image = new RawImage {
      Width = width, Height = height, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = [0, 0, 0, 255, 65, 4], PaletteCount = 2,
    };
    Assert.That(encoder.TryEncode(image, 42, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(42));
    Assert.That(packet.Duration, Is.EqualTo(1));
    Assert.That(encoder.DescribeStream().TimeBase, Is.EqualTo(new Rational(185, 11111)));
    var decoder = BethesdaVidVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
    Assert.That(decoded.Palette!.AsSpan(0, 6).ToArray(), Is.EqualTo(image.Palette));
  }

  [Test]
  [Category("Unit")]
  public void OnlyAnIntraPacketWithItsOwnPaletteIsAnIndependentSeekPoint() {
    var encoder = BethesdaVidVideoEncoder.Create(_Stream(1, 1));
    var image = new RawImage {
      Width = 1, Height = 1, Format = PixelFormat.Indexed8,
      PixelData = [0], Palette = [255, 65, 4], PaletteCount = 1,
    };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(BethesdaVidVideoDecoder.IsIndependentFrame(packet), Is.True);
    Assert.That(BethesdaVidVideoDecoder.IsIndependentFrame(packet with { Data = packet.Data[769..] }), Is.False);
    Assert.That(BethesdaVidVideoDecoder.IsIndependentFrame(new(0, new byte[] { 1, 0 }, IsKeyFrame: true)), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void ExactOpaqueRgbIsIndexedWithoutChangingColors() {
    var encoder = BethesdaVidVideoEncoder.Create(_Stream(3, 1));
    var image = new RawImage {
      Width = 3, Height = 1, Format = PixelFormat.Rgb24,
      PixelData = [255, 65, 4, 0, 130, 255, 255, 65, 4],
    };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    var decoder = BethesdaVidVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.ToRgb24(), Is.EqualTo(image.PixelData));
    Assert.That(decoded.PixelData, Is.EqualTo(new byte[] { 0, 1, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void UnrepresentableRgbAndTransparentPixelsAreRefused() {
    var encoder = BethesdaVidVideoEncoder.Create(_Stream(1, 1));
    foreach (var image in new RawImage[] {
      new() { Width = 1, Height = 1, Format = PixelFormat.Rgb24, PixelData = [1, 0, 0] },
      new() { Width = 1, Height = 1, Format = PixelFormat.Rgba32, PixelData = [255, 0, 0, 128] },
    })
      Assert.Throws<NotSupportedException>(() => encoder.TryEncode(image, 0, out _));
  }

  [Test]
  [Category("Unit")]
  public void MoreThan256ExactColorsAreRefused() {
    var encoder = BethesdaVidVideoEncoder.Create(_Stream(257, 1));
    var rgb = new byte[257 * 3];
    for (var i = 0; i < 257; ++i) {
      var red = i & 63;
      var green = i >> 6;
      rgb[i * 3] = (byte)((red << 2) | (red >> 4));
      rgb[i * 3 + 1] = (byte)((green << 2) | (green >> 4));
    }
    var image = new RawImage { Width = 257, Height = 1, Format = PixelFormat.Rgb24, PixelData = rgb };
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(image, 0, out _));
  }

  [Test]
  [Category("Unit")]
  public void EncoderRefusesUnrepresentablePalette() {
    var encoder = BethesdaVidVideoEncoder.Create(_Stream(1, 1));
    var image = new RawImage {
      Width = 1, Height = 1, Format = PixelFormat.Indexed8,
      PixelData = [0], Palette = [1, 0, 0], PaletteCount = 1,
    };
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(image, 0, out _));
  }
}
