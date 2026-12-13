using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.XeroxDoodleBrush.Tests;

[TestFixture]
public sealed class XeroxDoodleBrushTests {

  [Test]
  [Category("Unit")]
  public void ReadsKnownLayoutAndPreservesNativeBytes() {
    var bytes = new byte[24];
    bytes[0] = 1;
    bytes[3] = 17;
    bytes[5] = 2;
    bytes[6] = 0x42;
    bytes[16] = 0x80;
    bytes[18] = 0x80;
    bytes[20] = 0x40;
    var expected = new byte[34];
    expected[0] = expected[16] = expected[18] = 1;
    var file = XeroxDoodleBrushFile.FromSpan(bytes);
    var raw = XeroxDoodleBrushFile.ToRawImage(file);
    Assert.That(raw.PixelData, Is.EqualTo(expected));
    Assert.That(raw.Palette, Is.EqualTo(new byte[] { 0, 0, 0, 255, 255, 255 }));
    Assert.That(XeroxDoodleBrushFile.ToBytes(file), Is.EqualTo(bytes));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.XeroxDoodleBrush));
    var info = XeroxDoodleBrushFile.ReadImageInfo(bytes);
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((raw.Width, raw.Height)));
    Assert.Throws<InvalidDataException>(() => XeroxDoodleBrushFile.FromSpan(bytes[..^1]));
    Assert.That(XeroxDoodleBrushFile.ReadImageInfo(bytes[..^1]), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_ArbitraryMonochromeRaster() {
    var pixels = new byte[17 * 3];
    for (var y = 0; y < 3; ++y)
      for (var x = 0; x < 17; ++x)
        pixels[y * 17 + x] = (byte)((x + y * 3) % 5 == 0 ? 255 : 0);
    var raw = new RawImage { Width = 17, Height = 3, Format = PixelFormat.Gray8, PixelData = pixels };
    var bytes = XeroxDoodleBrushFile.ToBytes(XeroxDoodleBrushFile.FromRawImage(raw));
    var decoded = XeroxDoodleBrushFile.ToRawImage(XeroxDoodleBrushFile.FromSpan(bytes));
    Assert.That(decoded.ToRgb24(), Is.EqualTo(raw.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void RefusesForeignBytesAndInvalidHeader() {
    var bytes = XeroxDoodleBrushFile.ToBytes(XeroxDoodleBrushFile.FromRawImage(new RawImage {
      Width = 17, Height = 3, Format = PixelFormat.Gray8, PixelData = new byte[17 * 3],
    }));
    bytes[0] = 0;
    Assert.Throws<InvalidDataException>(() => XeroxDoodleBrushFile.FromSpan(bytes));
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".brush");
      try {
        Assert.That(FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format, new FileInfo(path)), Is.True);
        Assert.Throws<InvalidDataException>(() => XeroxDoodleBrushFile.FromSpan(File.ReadAllBytes(path)));
      } finally {
        File.Delete(path);
      }
    }
  }
}
