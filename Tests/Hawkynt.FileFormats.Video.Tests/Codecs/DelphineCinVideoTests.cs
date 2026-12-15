using System;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
[Category("Unit")]
public sealed class DelphineCinVideoTests {

  private static MediaStreamInfo _Stream(int width = 2, int height = 2) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("DSIV"),
    CodecId = "dsicinvideo", Width = width, Height = height, BitsPerPixel = 8,
  };

  [TestCase(9)]
  [TestCase(34)]
  [TestCase(35)]
  [TestCase(36)]
  [TestCase(37)]
  [TestCase(38)]
  [TestCase(39)]
  public void AllDocumentedModesDecode(int mode) {
    var decoder = DelphineCinVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, new byte[] { 0, 0, 0, 9, 0x83, 250 }), out _);
    byte[] coded = mode switch {
      9 or 34 => [0x83, 7],
      35 or 36 => [0x83, 7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x01],
      37 => [7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
      _ => [1, 7, 1, 0],
    };
    byte[] prefix = [0, 0, 0, (byte)mode];
    Assert.That(decoder.TryDecode(new(0, (byte[])[..prefix, ..coded]), out var image), Is.True);
    var expected = (byte)(mode is 34 or 36 or 39 ? 1 : 7);
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { expected, expected, expected, expected }));
  }

  [Test]
  public void PaletteUpdatesAndBottomUpRowsAreIndependentOfReturnedFrames() {
    var decoder = DelphineCinVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, new byte[] { 0, 2, 0, 9, 3, 2, 1, 6, 5, 4, 3, 0, 0, 1, 1 }), out var first);
    Assert.That(first.PixelData, Is.EqualTo(new byte[] { 1, 1, 0, 0 }));
    Assert.That(first.Palette![..6], Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
    decoder.TryDecode(new(0, new byte[] { 1, 1, 0, 34, 1, 9, 8, 7, 0x83, 0 }), out var second);
    Assert.That(second.Palette![..6], Is.EqualTo(new byte[] { 1, 2, 3, 7, 8, 9 }));
    Assert.That(first.Palette![..6], Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
    decoder.TryDecode(new(0, Array.Empty<byte>()), out var repeat);
    Assert.That(repeat.PixelData, Is.EqualTo(second.PixelData));
    Assert.That(repeat.Palette, Is.EqualTo(second.Palette));
  }

  [Test]
  public void NibbleEscapesCrossByteBoundaries() {
    var decoder = DelphineCinVideoDecoder.Create(_Stream(2, 1));
    byte[] packet = [0, 0, 0, 37, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFA, 0xBF, 0xCD];
    decoder.TryDecode(new(0, packet), out var image);
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 0xAB, 0xCD }));
  }

  [Test]
  public void MalformedPacketsRefuseWithoutChangingPalette() {
    var decoder = DelphineCinVideoDecoder.Create(_Stream());
    decoder.TryDecode(new(0, new byte[] { 0, 1, 0, 9, 3, 2, 1, 0x83, 0 }), out _);
    foreach (byte[] packet in new byte[][] {
      [0], [0, 1, 0, 9, 5], [0, 0, 0, 9, 3, 1], [0, 0, 0, 38, 0, 0, 0],
      [0, 0, 0, 37, 0], [1, 1, 0, 9, 0, 9, 9, 9, 0x83],
    })
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet), out _));
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, new byte[] { 0, 0, 0, 0 }), out _));
    decoder.TryDecode(new(0, Array.Empty<byte>()), out var picture);
    Assert.That(picture.Palette![..3], Is.EqualTo(new byte[] { 1, 2, 3 }));
  }

  [TestCase(1, 1)]
  [TestCase(3, 5)]
  [TestCase(1920, 1080)]
  public void EncodedFramesAreIndependentAndLossless(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = DelphineCinVideoEncoder.Create(stream);
    var pixels = new byte[width * height];
    new Random(1235).NextBytes(pixels);
    var palette = new byte[768];
    new Random(42).NextBytes(palette);
    var image = new RawImage {
      Width = width, Height = height, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = palette, PaletteCount = 256,
    };
    for (var i = 0; i < 2; ++i) {
      palette[0] ^= 255;
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      var decoder = DelphineCinVideoDecoder.Create(encoder.DescribeStream());
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(pixels));
      Assert.That(decoded.Palette, Is.EqualTo(palette));
    }
  }

  [Test]
  public void CodecIdentityDoesNotClaimIdCinematic() {
    Assert.That(DelphineCinVideoDecoder.Accepts(_Stream()), Is.True);
    Assert.That(DelphineCinVideoDecoder.Accepts(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("IDCV"),
    }), Is.False);
  }
}
