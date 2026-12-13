using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ZxPaintyOneRaw.Tests;

[TestFixture]
public sealed class ZxPaintyOneRawTests {
  [Test]
  [Category("Unit")]
  public void ReadsRowTerminatorsAndPreservesCodes() {
    var bytes = new byte[792];
    for (var y = 0; y < 24; ++y) {
      bytes[y * 33] = (byte)y;
      bytes[y * 33 + 31] = 0x80;
      bytes[y * 33 + 32] = 0x76;
    }
    var file = ZxPaintyOneRawFile.FromSpan(bytes);
    Assert.That(file.Screen.Length, Is.EqualTo(768));
    Assert.That(file.Screen[32], Is.EqualTo(1));
    Assert.That(file.Screen[31], Is.EqualTo(0x80));
    Assert.That(ZxPaintyOneRawFile.ToBytes(file), Is.EqualTo(bytes));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.ZxPaintyOneRaw));
    Assert.That(ZxPaintyOneRawFile.ReadImageInfo(bytes)!.Value.BitsPerPixel, Is.EqualTo(1));
    bytes[65] = 0;
    Assert.Throws<InvalidDataException>(() => ZxPaintyOneRawFile.FromSpan(bytes));
    Assert.Throws<InvalidDataException>(() => ZxPaintyOneRawFile.FromSpan(bytes[..^1]));
    Assert.Throws<InvalidDataException>(() => ZxPaintyOneRawFile.FromSpan(new byte[768]));
  }

  [Test]
  [Category("Unit")]
  public void GlyphRepresentableRasterRoundTrips() {
    var codes = new byte[768];
    for (var i = 0; i < codes.Length; ++i)
      codes[i] = (byte)((i % 64) | ((i & 1) << 7));
    var expected = ZxPaintyOneRawFile.ToRawImage(new() { Screen = codes });
    var actual = ZxPaintyOneRawFile.ToRawImage(ZxPaintyOneRawFile.FromSpan(
      ZxPaintyOneRawFile.ToBytes(ZxPaintyOneRawFile.FromRawImage(expected))));
    Assert.That(actual.ToRgb24(), Is.EqualTo(expected.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void RefusesRenamedForeignImages() {
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".raw");
      try {
        Assert.That(FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format, new FileInfo(path)), Is.True);
        Assert.Throws<InvalidDataException>(() => ZxPaintyOneRawFile.FromSpan(File.ReadAllBytes(path)));
      } finally { File.Delete(path); }
    }
  }
}
