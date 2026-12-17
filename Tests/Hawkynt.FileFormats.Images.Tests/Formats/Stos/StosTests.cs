using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Stos.Tests;

[TestFixture]
public sealed class StosTests {

  [Test]
  public void GivenTwoSprites_WhenRead_ThenFramesMaskAndNativeBytesSurvive() {
    // Two 16x1 low-res sprites, with different hotspots. The mask is the first word.
    var bank = new byte[18 + 22 + 16 + 36 + 20];
    "Lionpoubnk"u8.CopyTo(bank);
    bank[13] = 1;
    bank[14] = 0x81;
    bank[17] = (byte)(bank.Length - 18);
    var data = bank.AsSpan(18);
    BinaryPrimitives.WriteUInt32BigEndian(data, 0x19861987);
    data[7] = 18;
    data[17] = 2;
    data[25] = 52;
    data[26] = data[27] = 1;
    data[28] = 3;
    data[33] = 62;
    data[34] = data[35] = 1;
    data[36] = 7;
    "PALT"u8.CopyTo(data[38..]);
    data[44] = 7; // palette index one: red
    data[74] = 0x80; // first pixel transparent
    data[76] = 0x40; // second pixel red
    data[86] = 0x80; // first pixel of second sprite red
    var file = StosBankFile.FromSpan(bank);
    var first = StosBankFile.ToRawImage(file, 0).ToRgba32();
    var second = StosBankFile.ToRawImage(file, 1).ToRgba32();
    Assert.Multiple(() => {
      Assert.That(StosBankFile.ImageCount(file), Is.EqualTo(2));
      Assert.That(first[3], Is.Zero);
      Assert.That(first[4..8], Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
      Assert.That(second[..4], Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
      Assert.That(StosBankFile.ToBytes(file), Is.EqualTo(bank));
      Assert.That(StosBankFile.ReadImageInfo(bank)!.Value.FrameCount, Is.EqualTo(2));
      Assert.That(FormatRegistry.DetectFromBytes(bank), Is.EqualTo(ImageFormat.StosBank));
    });
  }

  [TestCase(StosPictureMode.Low, 32, 4)]
  [TestCase(StosPictureMode.Medium, 32, 2)]
  [TestCase(StosPictureMode.High, 32, 1)]
  [TestCase(StosPictureMode.Pp1, 32, 4)]
  [TestCase(StosPictureMode.Pp2, 32, 2)]
  [TestCase(StosPictureMode.Pp3, 32, 1)]
  [TestCase(StosPictureMode.Daj, 32, 2)]
  public void GivenRepresentableRaster_WhenCompressed_ThenPixelsAndInfoAgree(StosPictureMode mode, int width, int depth) {
    var image = _Image(width, 10);
    var picture = StosPicture.FromRawImage(image, mode);
    var restored = StosPicture.FromSpan(picture.ToBytes(), mode);
    Assert.Multiple(() => {
      Assert.That(restored.Image.ToRgb24(), Is.EqualTo(image.ToRgb24()));
      Assert.That(StosPicture.ReadImageInfo(picture.ToBytes(), mode)!.Value, Is.EqualTo(new ImageInfo(width, 10, depth, "Indexed", "STOS RLE")));
    });
    Assert.Throws<InvalidDataException>(() => StosPicture.FromSpan(picture.ToBytes()[..^1], mode));
  }

  [Test]
  public void GivenRunAndPointBits_WhenRead_ThenBothLevelsRepeat() {
    // Native low: one 16-pixel word, one line, four planes = eight bytes.
    // 0xaa switches the picture byte at bits 7,5,3,1; point bit zero reuses the initial run byte.
    var bytes = new byte[77];
    bytes[0] = 6; bytes[1] = 7; bytes[2] = 25; bytes[3] = 99;
    bytes[11] = bytes[13] = bytes[17] = 1;
    bytes[23] = 75; bytes[27] = 76;
    bytes[40] = 7; // palette 1 red
    bytes[70] = 0; bytes[71] = 0x80; bytes[72] = 0; bytes[73] = 0; bytes[74] = 0;
    bytes[75] = 0xaa;
    var picture = StosPicture.FromSpan(bytes, StosPictureMode.Low);
    var pixel = picture.Image.ToRgb24();
    Assert.That(pixel[..3], Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(pixel[24..27], Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(pixel[3..6], Is.EqualTo(new byte[3]));
  }

  [TestCase(new byte[] { 0x89, 0x50, 0x4e, 0x47 })]
  [TestCase(new byte[] { 0xff, 0xd8, 0xff, 0xe0 })]
  [TestCase(new byte[] { 0x42, 0x4d, 0, 0 })]
  public void GivenForeignMagic_WhenRead_ThenEveryVariantRefuses(byte[] bytes) {
    Assert.Throws<InvalidDataException>(() => StosBankFile.FromSpan(bytes));
    foreach (var mode in Enum.GetValues<StosPictureMode>())
      Assert.Throws<InvalidDataException>(() => StosPicture.FromSpan(bytes, mode));
  }

  private static RawImage _Image(int width, int height) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      if (((x / 3 + y) & 1) != 0)
        rgb.AsSpan((y * width + x) * 3, 3).Fill(255);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }
}
