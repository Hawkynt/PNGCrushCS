using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.FunnyPaint.Tests;

[TestFixture]
[Category("Unit")]
public sealed class FunnyPaintTests {
  private static RawImage _Fixture() {
    var pixels = new byte[16 * 3 * 3];
    for (var i = 0; i < pixels.Length; ++i) pixels[i] = (byte)((i / 3 % 5 == 0) ? 255 : 0);
    return new() { Width = 16, Height = 3, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  [TestCase(1)]
  [TestCase(2)]
  [TestCase(4)]
  [TestCase(8)]
  [TestCase(16)]
  public void AllModesRoundTrip(int depth) {
    var raw = _Fixture();
    var file = FunnyPaintFile.FromRawImage(raw, (byte)depth);
    var data = FunnyPaintFile.ToBytes(file);
    var read = FunnyPaintFile.FromSpan(data);
    Assert.That(FunnyPaintFile.ToBytes(read), Is.EqualTo(data));
    Assert.That(FunnyPaintFile.ToRawImage(read).ToRgb24(), Is.EqualTo(raw.ToRgb24()));
    Assert.That(FunnyPaintFile.ReadImageInfo(data)!.Value.BitsPerPixel, Is.EqualTo(depth));
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.FunnyPaint));
    // RGB565 permits trailing bytes, but never a shorter raster.
    Assert.Throws<InvalidDataException>(() => FunnyPaintFile.FromSpan(data[..^1]));
  }

  [Test]
  public void IndependentRgb565FixtureAndTail() {
    var data = new byte[13 + 32 + 3];
    data[1] = 10; data[2] = 0xCF; data[3] = 0xE2; data[5] = 16; data[7] = 1; data[9] = 16;
    data[12] = 0x42; data[13] = 0xF8; data[15] = 7; data[16] = 0xE0; data[^1] = 0x91;
    var file = FunnyPaintFile.FromSpan(data);
    Assert.That(FunnyPaintFile.ToRawImage(file).PixelData[..6], Is.EqualTo(new byte[] { 255,0,0,0,255,0 }));
    Assert.That(FunnyPaintFile.ToBytes(file), Is.EqualTo(data));
  }

  [Test]
  public void VdiPaletteChannelsDoNotDrift() {
    var raw = new RawImage { Width = 16, Height = 1, Format = PixelFormat.Indexed8,
      PixelData = new byte[16], Palette = [31,79,177], PaletteCount = 1 };
    var result = FunnyPaintFile.ToRawImage(FunnyPaintFile.FromRawImage(raw, 2));
    Assert.That(result.ToRgb24(), Is.EqualTo(raw.ToRgb24()));
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  public void RefusesForeignBytes(ImageFormat format) {
    var data = FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format)!;
    Assert.Throws<InvalidDataException>(() => FunnyPaintFile.FromSpan(data));
  }
}
