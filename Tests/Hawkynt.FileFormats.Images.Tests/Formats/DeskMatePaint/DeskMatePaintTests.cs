using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.DeskMatePaint.Tests;

[TestFixture]
public sealed class DeskMatePaintTests {

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void BothModesRoundTrip(bool compressed) {
    var pixels = new byte[312 * 176];
    Array.Fill(pixels, (byte)6, 312, 312);
    var bytes = DeskMatePaintFile.ToBytes(new DeskMatePaintFile { PixelData = pixels, Compressed = compressed });
    var file = DeskMatePaintFile.FromSpan(bytes);
    Assert.That(file.PixelData, Is.EqualTo(pixels));
    Assert.That(file.Compressed, Is.EqualTo(compressed));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.DeskMatePaint));
    Assert.That(DeskMatePaintFile.ReadImageInfo(bytes)!.Value.BitsPerPixel, Is.EqualTo(4));
    Assert.Throws<InvalidDataException>(() => DeskMatePaintFile.FromSpan(bytes[..^1]));
  }

  [Test]
  [Category("Unit")]
  public void ReadsIndependentRawFixtureAndPreservesHeader() {
    var bytes = new byte[22 + 312 * 176 / 2];
    bytes[0] = 0x13;
    bytes[1] = (byte)'P';
    bytes[2] = (byte)'N';
    bytes[3] = (byte)'T';
    bytes[10] = 0x42;
    bytes[22] = 0x1F;
    bytes[^1] = 0xA3;
    var decoded = DeskMatePaintFile.FromSpan(bytes);
    Assert.That(decoded.PixelData[..2], Is.EqualTo(new byte[] { 1, 15 }));
    Assert.That(decoded.PixelData[^2..], Is.EqualTo(new byte[] { 10, 3 }));
    Assert.That(DeskMatePaintFile.ToBytes(decoded), Is.EqualTo(bytes));
  }

  [Test]
  [Category("Unit")]
  public void RefusesIncompleteRuns() {
    var bytes = new byte[24];
    bytes[0] = 0x13;
    bytes[1] = (byte)'P';
    bytes[2] = (byte)'N';
    bytes[3] = (byte)'T';
    bytes[23] = 255;
    Assert.Throws<InvalidDataException>(() => DeskMatePaintFile.FromSpan(bytes));
  }

  [Test]
  [Category("Unit")]
  public void RefusesRenamedForeignImages() {
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pnt");
      try {
        Assert.That(FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format, new FileInfo(path)), Is.True);
        Assert.Throws<InvalidDataException>(() => DeskMatePaintFile.FromSpan(File.ReadAllBytes(path)));
      } finally {
        File.Delete(path);
      }
    }
  }
}
