using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.PixArt.Tests;

[TestFixture]
[Category("Unit")]
public sealed class PixArtTests {
  private static RawImage _Fixture() {
    var pixels = new byte[16 * 3 * 3];
    for (var i = 0; i < pixels.Length; ++i) pixels[i] = (byte)((i / 3 % 5 == 0) ? 255 : 0);
    return new() { Width = 16, Height = 3, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  [TestCase(1, 1)]
  [TestCase(1, 2)]
  [TestCase(2, 1)]
  [TestCase(2, 2)]
  [TestCase(4, 1)]
  [TestCase(4, 2)]
  [TestCase(8, 1)]
  [TestCase(8, 2)]
  [TestCase(16, 1)]
  [TestCase(16, 2)]
  [TestCase(24, 1)]
  [TestCase(24, 2)]
  [TestCase(32, 1)]
  [TestCase(32, 2)]
  public void AllSupportedDepthsAndVersions(int depth, int version) {
    var raw = _Fixture();
    var file = PixArtFile.FromRawImage(raw, (byte)depth, (byte)version);
    var data = PixArtFile.ToBytes(file);
    var read = PixArtFile.FromSpan(data);
    Assert.That(PixArtFile.ToBytes(read), Is.EqualTo(data));
    Assert.That(PixArtFile.ToRawImage(read).ToRgb24(), Is.EqualTo(raw.ToRgb24()));
    Assert.That(PixArtFile.ReadImageInfo(data)!.Value.BitsPerPixel, Is.EqualTo(depth));
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.PixArt));
    Assert.Throws<InvalidDataException>(() => PixArtFile.FromSpan(data[..^1]));
  }

  [Test]
  public void IndependentVersion2XrgbFixture() {
    var data = new byte[16 + 16 * 4];
    "PIXT"u8.CopyTo(data);
    data[5] = 2; data[6] = 1; data[7] = 32; data[9] = 16; data[11] = 1;
    data[15] = 0x42;
    data[16] = 0x9A; data[17] = 0xFF; data[18] = 0x12; data[19] = 0x34;
    var file = PixArtFile.FromSpan(data);
    Assert.That(PixArtFile.ToRawImage(file).PixelData[..3], Is.EqualTo(new byte[] { 255,18,52 }));
    Assert.That(PixArtFile.ToBytes(file), Is.EqualTo(data));
  }

  [Test]
  public void MediumResolutionDoublesRows() {
    var file = new PixArtFile { Width = 640, Height = 200, Version = 1, Depth = 2, Layout = 1,
      PaletteData = new byte[12], RasterData = new byte[640 * 200 / 4] };
    file.RasterData[0] = 128;
    var raw = PixArtFile.ToRawImage(file);
    Assert.That(raw.Height, Is.EqualTo(400));
    Assert.That(raw.PixelData[0], Is.EqualTo(1));
    Assert.That(raw.PixelData[640], Is.EqualTo(1));
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  public void RefusesForeignBytes(ImageFormat format) {
    var data = FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format)!;
    Assert.Throws<InvalidDataException>(() => PixArtFile.FromSpan(data));
  }
}
