using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.LotusManuscript.Tests;

[TestFixture]
public sealed class LotusManuscriptTests {

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void BothEncodingsPreservePixelsAndResolution(bool compressed) {
    var pixels = new byte[24 * 12];
    Array.Fill(pixels, (byte)1, 128, 128);
    var file = new LotusManuscriptFile { Width = 24, Height = 12, Density1 = 72, Density2 = 300,
      Compressed = compressed, PixelData = pixels };
    var bytes = LotusManuscriptFile.ToBytes(file);
    var decoded = LotusManuscriptFile.FromSpan(bytes);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
    Assert.That((decoded.Density1, decoded.Density2), Is.EqualTo(((ushort)72, (ushort)300)));
    Assert.That(decoded.Compressed, Is.EqualTo(compressed));
    Assert.That(LotusManuscriptFile.ReadImageInfo(bytes)!.Value.BitsPerPixel, Is.EqualTo(1));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.LotusManuscript));
    if (compressed)
      Assert.That(bytes[9..], Is.EqualTo(new byte[] { 0, 128, 32 }));
    Assert.Throws<InvalidDataException>(() => LotusManuscriptFile.FromSpan(bytes[..^1]));
  }

  [Test]
  [Category("Unit")]
  public void ReadsIndependentBitFixture() {
    byte[] data = [(byte)'B', 72, 0, 72, 0, 2, 0, 1, 0, 0x80, 0x01];
    var raw = LotusManuscriptFile.ToRawImage(LotusManuscriptFile.FromSpan(data));
    var expected = new byte[16];
    expected[0] = expected[15] = 1;
    Assert.That(raw.PixelData, Is.EqualTo(expected));
    Assert.That(raw.Metadata!.DpiX, Is.EqualTo(72));
  }

  [Test]
  [Category("Unit")]
  public void RefusesOverfilledRun() {
    byte[] data = [(byte)'R', 72, 0, 72, 0, 1, 0, 1, 0, 9];
    Assert.Throws<InvalidDataException>(() => LotusManuscriptFile.FromSpan(data));
  }

  [Test]
  [Category("Unit")]
  public void RefusesRenamedForeignImages() {
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".bit");
      try {
        Assert.That(FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format, new FileInfo(path)), Is.True);
        Assert.Throws<InvalidDataException>(() => LotusManuscriptFile.FromSpan(File.ReadAllBytes(path)));
      } finally {
        File.Delete(path);
      }
    }
  }
}
