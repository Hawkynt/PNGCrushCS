using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ZxTimexUlaPlus.Tests;

[TestFixture]
[Category("Unit")]
public sealed class ZxTimexUlaPlusTests {
  [Test]
  public void NativeAddressingAndPaletteGroups() {
    var data = new byte[12352];
    data[256] = 0x80; // y=1, not y=8
    data[6144 + 256] = 0xCA; // group 3, ink 2, paper 1
    data[12288 + 50] = 0x1C;
    data[12288 + 57] = 0xE3;
    var file = ZxTimexUlaPlusFile.FromSpan(data);
    var raw = ZxTimexUlaPlusFile.ToRawImage(file);
    Assert.That(raw.PixelData[256..258], Is.EqualTo(new byte[] { 50,57 }));
    Assert.That(raw.ToRgb24()[768..774], Is.EqualTo(new byte[] { 255,0,0,0,255,255 }));
    Assert.That(ZxTimexUlaPlusFile.ToBytes(file), Is.EqualTo(data));
    // Headerless: content detection must not claim every 12352-byte file.
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.Not.EqualTo(ImageFormat.ZxTimexUlaPlus));
    Assert.Throws<InvalidDataException>(() => ZxTimexUlaPlusFile.FromSpan(data[..^1]));
  }

  [Test]
  public void AllPaletteGroupsAndNativePairsRoundTrip() {
    var bitmap = new byte[6144];
    var attrs = new byte[6144];
    var codes = new byte[64];
    for (var i = 0; i < codes.Length; ++i) codes[i] = (byte)(i * 4);
    for (var i = 0; i < attrs.Length; ++i) { attrs[i] = (byte)i; bitmap[i] = (byte)(i * 17); }
    var raw = ZxTimexUlaPlusFile.ToRawImage(new() { BitmapData = bitmap, AttributeData = attrs, PaletteData = codes });
    var back = ZxTimexUlaPlusFile.ToRawImage(ZxTimexUlaPlusFile.FromRawImage(raw));
    Assert.That(back.PixelData, Is.EqualTo(raw.PixelData));
    Assert.That(back.Palette, Is.EqualTo(raw.Palette));
  }

  [Test]
  public void ArbitraryBlackAndWhiteStripsSurviveGenericWriter() {
    var pixels = new byte[256 * 192];
    for (var i = 0; i < pixels.Length; ++i) pixels[i] = (byte)((i % 3 == 0) ? 255 : 0);
    var raw = new RawImage { Width = 256, Height = 192, Format = PixelFormat.Gray8, PixelData = pixels };
    var actual = ZxTimexUlaPlusFile.ToRawImage(ZxTimexUlaPlusFile.FromRawImage(raw));
    Assert.That(actual.ToRgb24(), Is.EqualTo(raw.ToRgb24()));
  }

  [TestCase(".tcu")]
  [TestCase(".scr")]
  public void ExtensionReachesTheReader(string extension) {
    var bitmap = new byte[6144];
    var attrs = new byte[6144];
    var codes = new byte[64];
    for (var i = 0; i < codes.Length; ++i) codes[i] = (byte)(i * 4 + 1);
    for (var i = 0; i < attrs.Length; ++i) { attrs[i] = (byte)(i * 7); bitmap[i] = (byte)(i * 17); }
    var file = new ZxTimexUlaPlusFile { BitmapData = bitmap, AttributeData = attrs, PaletteData = codes };
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + extension);
    try {
      File.WriteAllBytes(path, ZxTimexUlaPlusFile.ToBytes(file));
      var read = FormatRegistry.Read(new FileInfo(path));
      Assert.That(read, Is.Not.Null);
      Assert.That(read!.ToRgb24(), Is.EqualTo(ZxTimexUlaPlusFile.ToRawImage(file).ToRgb24()));
    } finally { File.Delete(path); }
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  public void RefusesForeignBytes(ImageFormat format) {
    var data = FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format)!;
    Assert.Throws<InvalidDataException>(() => ZxTimexUlaPlusFile.FromSpan(data));
  }
}
