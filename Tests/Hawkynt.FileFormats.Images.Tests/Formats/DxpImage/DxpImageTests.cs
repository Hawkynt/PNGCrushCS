using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.DxpImage.Tests;

[TestFixture]
public sealed class DxpImageTests {

  [TestCase(16, false)]
  [TestCase(16, true)]
  [TestCase(24, false)]
  [TestCase(24, true)]
  [Category("Unit")]
  public void AllDepthsAndCompressionModesRoundTrip(int depth, bool compressed) {
    var native = depth == 16 ? new byte[] { 0x00, 0xF8, 0xE0, 0x07, 0x1F, 0x00 } : new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255 };
    var file = new DxpImageFile { Width = 3, Height = 1, BitsPerPixel = depth, Compressed = compressed, PixelData = native, HeaderFlags = 0x42 };
    var bytes = DxpImageFile.ToBytes(file);
    var decoded = DxpImageFile.FromSpan(bytes);
    Assert.That(decoded.PixelData, Is.EqualTo(native));
    Assert.That(decoded.HeaderFlags, Is.EqualTo(0x42));
    Assert.That(decoded.Compressed, Is.EqualTo(compressed));
    Assert.That(DxpImageFile.ToRawImage(decoded).PixelData, Is.EqualTo(new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255 }));
    Assert.That(DxpImageFile.ReadImageInfo(bytes)!.Value.BitsPerPixel, Is.EqualTo(depth));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.DxpImage));
    Assert.Throws<InvalidDataException>(() => DxpImageFile.FromSpan(bytes[..^1]));
  }

  [Test]
  [Category("Unit")]
  public void ReadsIndependentRawLayout() {
    byte[] data = [0x44, 0x58, 0x50, 0x31, 1, 0, 0, 1, 0, 1, 16, 0, 0, 0, 0, 2, 0xE7, 0x39];
    var decoded = DxpImageFile.ToRawImage(DxpImageFile.FromSpan(data));
    Assert.That(decoded.PixelData, Is.EqualTo(new byte[] { 58, 61, 58 }));
    data[11] = 9;
    Assert.Throws<InvalidDataException>(() => DxpImageFile.FromSpan(data));
  }

  [Test]
  [Category("Unit")]
  public void RefusesZlibOutputBeyondDeclaredRaster() {
    var bytes = DxpImageFile.ToBytes(new DxpImageFile { Width = 2, Height = 1, BitsPerPixel = 24, Compressed = true, PixelData = new byte[6] });
    bytes[7] = 1;
    Assert.Throws<InvalidDataException>(() => DxpImageFile.FromSpan(bytes));
  }

  [Test]
  [Category("Unit")]
  public void RefusesRenamedForeignImages() {
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".dxp");
      try {
        Assert.That(FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format, new FileInfo(path)), Is.True);
        Assert.Throws<InvalidDataException>(() => DxpImageFile.FromSpan(File.ReadAllBytes(path)));
      } finally {
        File.Delete(path);
      }
    }
  }
}
