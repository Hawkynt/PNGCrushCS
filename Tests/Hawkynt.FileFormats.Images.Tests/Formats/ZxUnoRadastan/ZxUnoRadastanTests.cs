using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ZxUnoRadastan.Tests;

[TestFixture]
public sealed class ZxUnoRadastanTests {
  [Test]
  [Category("Unit")]
  public void ReadsNibbleOrderPaletteAndDoublesPixels() {
    var bytes = new byte[6160];
    bytes[0] = 0x12;
    bytes[6145] = 0x1C;
    bytes[6146] = 0xE3;
    var file = ZxUnoRadastanFile.FromSpan(bytes);
    var raw = ZxUnoRadastanFile.ToRawImage(file);
    Assert.That((raw.Width, raw.Height), Is.EqualTo((256, 192)));
    Assert.That(raw.PixelData[..4], Is.EqualTo(new byte[] { 1, 1, 2, 2 }));
    Assert.That(raw.PixelData[256..260], Is.EqualTo(new byte[] { 1, 1, 2, 2 }));
    Assert.That(raw.ToRgb24()[..12], Is.EqualTo(new byte[] { 255, 0, 0, 255, 0, 0, 0, 255, 255, 0, 255, 255 }));
    Assert.That(ZxUnoRadastanFile.ToBytes(file), Is.EqualTo(bytes));
    // Headerless: content detection must not claim every 6160-byte file.
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.Not.EqualTo(ImageFormat.ZxUnoRadastan));
    Assert.That(ZxUnoRadastanFile.ReadImageInfo(bytes)!.Value.BitsPerPixel, Is.EqualTo(4));
    Assert.Throws<InvalidDataException>(() => ZxUnoRadastanFile.FromSpan(bytes[..^1]));
    "#?RADIANCE"u8.CopyTo(bytes);
    Assert.Throws<InvalidDataException>(() => ZxUnoRadastanFile.FromSpan(bytes));
  }

  [Test]
  [Category("Unit")]
  public void HardwareColorsRoundTrip() {
    var pixels = new byte[128 * 96];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i % 16);
    var codes = new byte[16];
    for (var i = 0; i < codes.Length; ++i)
      codes[i] = (byte)(i * 17);
    var raw = ZxUnoRadastanFile.ToRawImage(new() { PixelData = pixels, PaletteCodes = codes });
    var decoded = ZxUnoRadastanFile.ToRawImage(ZxUnoRadastanFile.FromSpan(
      ZxUnoRadastanFile.ToBytes(ZxUnoRadastanFile.FromRawImage(raw))));
    Assert.That(decoded.ToRgb24(), Is.EqualTo(raw.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void RadExtensionReachesRadastanAfterRadiance() {
    var bytes = new byte[6160];
    bytes[0] = 0x12;
    bytes[6145] = 0x1C;
    bytes[6146] = 0xE3;
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".rad");
    try {
      File.WriteAllBytes(path, bytes);
      var read = FormatRegistry.Read(new FileInfo(path));
      Assert.That(read, Is.Not.Null);
      Assert.That(read!.ToRgb24(), Is.EqualTo(ZxUnoRadastanFile.ToRawImage(ZxUnoRadastanFile.FromSpan(bytes)).ToRgb24()));
    } finally { File.Delete(path); }
  }

  [Test]
  [Category("Unit")]
  public void RefusesRenamedForeignImages() {
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".rad");
      try {
        Assert.That(FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format, new FileInfo(path)), Is.True);
        Assert.Throws<InvalidDataException>(() => ZxUnoRadastanFile.FromSpan(File.ReadAllBytes(path)));
      } finally { File.Delete(path); }
    }
  }
}
