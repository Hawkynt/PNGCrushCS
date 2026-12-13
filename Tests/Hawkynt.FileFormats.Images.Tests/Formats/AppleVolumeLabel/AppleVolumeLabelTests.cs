using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.AppleVolumeLabel.Tests;

[TestFixture]
public sealed class AppleVolumeLabelTests {

  [Test]
  [Category("Unit")]
  public void ReadsKnownLayoutAndPreservesNativeBytes() {
    var bytes = new byte[5 + 2 * 12];
    bytes[0] = 1;
    bytes[2] = 2;
    bytes[4] = 12;
    bytes[5] = 0xF6;
    bytes[6] = 0xD6;
    bytes[7] = 0x01;
    var expected = new byte[24];
    Array.Fill(expected, (byte)255);
    expected[0] = 238;
    expected[1] = 0;
    var file = AppleVolumeLabelFile.FromSpan(bytes);
    var raw = AppleVolumeLabelFile.ToRawImage(file);
    Assert.That(raw.PixelData, Is.EqualTo(expected));
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.Gray8));
    Assert.That(AppleVolumeLabelFile.ToBytes(file), Is.EqualTo(bytes));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.AppleVolumeLabel));
    var info = AppleVolumeLabelFile.ReadImageInfo(bytes);
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((raw.Width, raw.Height)));
    Assert.Throws<InvalidDataException>(() => AppleVolumeLabelFile.FromSpan(bytes[..^1]));
    Assert.That(AppleVolumeLabelFile.ReadImageInfo(bytes[..^1]), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_ArbitraryMonochromeRaster() {
    var pixels = new byte[16 * 12];
    for (var y = 0; y < 12; ++y)
      for (var x = 0; x < 16; ++x)
        pixels[y * 16 + x] = (byte)((x + y * 3) % 5 == 0 ? 255 : 0);
    var raw = new RawImage { Width = 16, Height = 12, Format = PixelFormat.Gray8, PixelData = pixels };
    var bytes = AppleVolumeLabelFile.ToBytes(AppleVolumeLabelFile.FromRawImage(raw));
    var decoded = AppleVolumeLabelFile.ToRawImage(AppleVolumeLabelFile.FromSpan(bytes));
    Assert.That(decoded.ToRgb24(), Is.EqualTo(raw.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void RefusesForeignBytesAndInvalidHeader() {
    var bytes = AppleVolumeLabelFile.ToBytes(AppleVolumeLabelFile.FromRawImage(new RawImage {
      Width = 16, Height = 12, Format = PixelFormat.Gray8, PixelData = new byte[16 * 12],
    }));
    bytes[0] = 0;
    Assert.Throws<InvalidDataException>(() => AppleVolumeLabelFile.FromSpan(bytes));
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".disk_label");
      try {
        Assert.That(FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format, new FileInfo(path)), Is.True);
        Assert.Throws<InvalidDataException>(() => AppleVolumeLabelFile.FromSpan(File.ReadAllBytes(path)));
      } finally {
        File.Delete(path);
      }
    }
  }
}
