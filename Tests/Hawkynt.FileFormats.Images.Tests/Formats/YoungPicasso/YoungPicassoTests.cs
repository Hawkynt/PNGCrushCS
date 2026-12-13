using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.YoungPicasso.Tests;

[TestFixture]
public sealed class YoungPicassoTests {

  [Test]
  [Category("Unit")]
  public void IndependentFixtureDecodesBottomUpAndTwoRuns() {
    var bytes = new byte[30];
    bytes[0] = bytes[3] = (byte)'P';
    bytes[6] = (byte)'R';
    bytes[12] = 3;
    bytes[18] = 2;
    bytes[21] = 0x42;
    bytes[24] = 0x12;
    bytes[25] = 2;
    bytes[26] = 2;
    bytes[27] = 0x30;
    bytes[28] = 2;
    var file = YoungPicassoFile.FromSpan(bytes);
    Assert.That(file.PixelData, Is.EqualTo(new byte[] { 2, 3, 3, 1, 1, 2 }));
    Assert.That(YoungPicassoFile.ToBytes(file)[21], Is.EqualTo(0x42));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.YoungPicasso));
    Assert.That(YoungPicassoFile.ReadImageInfo(bytes)!.Value.BitsPerPixel, Is.EqualTo(4));
    Assert.Throws<InvalidDataException>(() => YoungPicassoFile.FromSpan(bytes[..^1]));
    bytes[28] = 3;
    Assert.Throws<InvalidDataException>(() => YoungPicassoFile.FromSpan(bytes));
  }

  [Test]
  [Category("Unit")]
  public void WriterSplitsRunsAt255AndUsesZeroForMissingSecondRun() {
    var pixels = new byte[256 * 3];
    Array.Fill(pixels, (byte)15);
    var file = new YoungPicassoFile { Width = 256, Height = 3, PixelData = pixels };
    var bytes = YoungPicassoFile.ToBytes(file);
    Assert.That(bytes[24..], Is.EqualTo(new byte[] { 255, 255, 255, 255, 255, 3 }));
    Assert.That(bytes[21], Is.EqualTo(4), "fresh header carries the depth byte every archived file has");
    Assert.That(YoungPicassoFile.FromSpan(bytes).PixelData, Is.EqualTo(pixels));
    var one = YoungPicassoFile.ToBytes(new YoungPicassoFile { Width = 1, Height = 1, PixelData = [5] });
    Assert.That(one[24..], Is.EqualTo(new byte[] { 0x50, 1, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void RefusesRenamedForeignImages() {
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".yp");
      try {
        Assert.That(FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format, new FileInfo(path)), Is.True);
        Assert.Throws<InvalidDataException>(() => YoungPicassoFile.FromSpan(File.ReadAllBytes(path)));
      } finally {
        File.Delete(path);
      }
    }
  }
}
