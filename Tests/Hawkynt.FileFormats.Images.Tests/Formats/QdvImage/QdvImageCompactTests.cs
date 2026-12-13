using System;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.QdvImage.Tests;

[TestFixture]
public sealed class QdvImageCompactTests {

  [Test]
  public void CompactPaletteFixtureRoundTrips() {
    byte[] data = [0, 3, 0, 1, 1, 255, 0, 0, 0, 255, 0, 0, 1, 0];
    var file = QdvImageReader.FromSpan(data);
    Assert.That(file.Palette.Length, Is.EqualTo(6));
    Assert.That(QdvImageFile.ToRawImage(file).ToRgb24(), Is.EqualTo(new byte[] { 255,0,0,0,255,0,255,0,0 }));
    Assert.That(QdvImageWriter.ToBytes(file), Is.EqualTo(data));
    Assert.That(QdvImageFile.ReadImageInfo(data)!.Value.BitsPerPixel, Is.EqualTo(8));
    Assert.Throws<InvalidDataException>(() => QdvImageReader.FromSpan(data[..^1]));
    data[^1] = 2;
    Assert.Throws<InvalidDataException>(() => QdvImageReader.FromSpan(data));
  }

  [Test]
  public void CompactWriterAndLegacyWriterAgree() {
    var raw = new RawImage { Width = 3, Height = 1, Format = PixelFormat.Indexed8,
      PixelData = [0,1,0], Palette = [255,0,0,0,255,0], PaletteCount = 2 };
    var compact = QdvImageFile.FromRawImage(raw, true);
    var legacy = QdvImageFile.FromRawImage(raw, false);
    Assert.That(compact.Palette.Length, Is.EqualTo(6));
    Assert.That(legacy.Palette.Length, Is.EqualTo(768));
    foreach (var file in new[] { compact, legacy })
      Assert.That(QdvImageFile.ToRawImage(QdvImageReader.FromSpan(QdvImageWriter.ToBytes(file))).ToRgb24(), Is.EqualTo(raw.ToRgb24()));
  }

  [TestCase(2)]
  [TestCase(16)]
  [TestCase(200)]
  [TestCase(256)]
  public void DefaultWriterStoresExactlyTheDeclaredPalette(int colors) {
    var raw = QdvImageCompactOracleTests.Ramp(colors);
    var data = QdvImageWriter.ToBytes(QdvImageFile.FromRawImage(raw));
    Assert.That(data[4], Is.EqualTo(colors - 1));
    Assert.That(data.Length, Is.EqualTo(QdvImageFile.HeaderSize + colors * 3 + raw.Width * raw.Height));
    Assert.That(QdvImageFile.ToRawImage(QdvImageReader.FromSpan(data)).ToRgb24(), Is.EqualTo(raw.ToRgb24()));
  }

  [Test]
  public void LegacyFullPaletteFileRoundTripsUnchanged() {
    var raw = QdvImageCompactOracleTests.Ramp(16);
    var legacy = QdvImageWriter.ToBytes(QdvImageFile.FromRawImage(raw, false));
    Assert.That(legacy.Length, Is.EqualTo(QdvImageFile.PixelOffset + raw.Width * raw.Height));
    Assert.That(QdvImageWriter.ToBytes(QdvImageReader.FromSpan(legacy)), Is.EqualTo(legacy));
  }

  [Test]
  public void HugeDimensionsDoNotOverflow() {
    Assert.Throws<InvalidDataException>(() => QdvImageReader.FromSpan(new byte[] {255,255,255,255,0,0,0,0,0}));
  }
}
