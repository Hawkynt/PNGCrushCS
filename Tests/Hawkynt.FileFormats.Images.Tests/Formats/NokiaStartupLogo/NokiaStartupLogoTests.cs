using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.NokiaStartupLogo.Tests;

[TestFixture]
public sealed class NokiaStartupLogoTests {

  private static byte[] _Fixture(bool ancillary = false) {
    var start = ancillary ? 20 : 12;
    var data = new byte[start + 504];
    "FORM"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), (ushort)(data.Length - 6));
    if (ancillary) {
      "TEST"u8.CopyTo(data.AsSpan(6));
      data[11] = 1;
      data[12] = 0xA5;
      data[13] = 0xCC;
    }
    "NSLD"u8.CopyTo(data.AsSpan(start - 6));
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(start - 2), 504);
    data[start] = 0x81;
    data[start + 84 + 2] = 0x02;
    data[^1] = 0x80;
    return data;
  }

  [Test]
  [Category("Unit")]
  public void Decode_VerticalBandsAndBitOrder() {
    var file = NokiaStartupLogoFile.FromSpan(_Fixture());
    var image = NokiaStartupLogoFile.ToRawImage(file);
    var expected = new byte[84 * 48];
    expected[0] = expected[7 * 84] = expected[9 * 84 + 2] = expected[^1] = 1;
    Assert.Multiple(() => {
      Assert.That((image.Width, image.Height), Is.EqualTo((84, 48)));
      Assert.That(image.PixelData, Is.EqualTo(expected));
      Assert.That(image.Palette, Is.EqualTo(new byte[] { 255, 255, 255, 0, 0, 0 }));
      Assert.That(NokiaStartupLogoFile.ReadImageInfo(_Fixture()), Is.EqualTo(new ImageInfo(84, 48, 1, "Monochrome", "None")));
      Assert.That(FormatRegistry.DetectFromBytes(_Fixture()), Is.EqualTo(ImageFormat.NokiaStartupLogo));
    });
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void Rewrite_PreservesContainerAndAncillaryChunks(bool ancillary) {
    var data = _Fixture(ancillary);
    var decoded = NokiaStartupLogoFile.FromSpan(data);
    Assert.That(NokiaStartupLogoFile.ToBytes(decoded), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void Encode_FromRasterPreservesEveryMonochromePixel() {
    var expected = NokiaStartupLogoFile.ToRawImage(NokiaStartupLogoFile.FromSpan(_Fixture()));
    var encoded = NokiaStartupLogoFile.ToBytes(NokiaStartupLogoFile.FromRawImage(expected));
    Assert.That(encoded, Is.EqualTo(_Fixture()));
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(5)]
  [TestCase(6)]
  [TestCase(11)]
  [TestCase(12)]
  [TestCase(515)]
  [Category("Unit")]
  public void Decode_RejectsTruncation(int length) {
    var data = _Fixture()[..length];
    Assert.Throws<InvalidDataException>(() => NokiaStartupLogoFile.FromSpan(data));
    Assert.That(NokiaStartupLogoFile.ReadImageInfo(data), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void Decode_RejectsIncorrectChunkLengthsAndForeignForm() {
    var data = _Fixture();
    data[11] = 0;
    Assert.Throws<InvalidDataException>(() => NokiaStartupLogoFile.FromSpan(data));
    data = _Fixture();
    "ILBM"u8.CopyTo(data.AsSpan(6));
    Assert.Throws<InvalidDataException>(() => NokiaStartupLogoFile.FromSpan(data));
  }

  [Test]
  [Category("Unit")]
  public void Encode_RejectsInvalidIndicesAndGeometry() {
    Assert.Throws<ArgumentException>(() => NokiaStartupLogoFile.ToBytes(new() { PixelData = new byte[1] }));
    var invalid = new byte[84 * 48];
    invalid[^1] = 2;
    Assert.Throws<ArgumentException>(() => NokiaStartupLogoFile.ToBytes(new() { PixelData = invalid }));
  }

  [Test]
  [Category("Unit")]
  public void Encode_ResamplesToFixedScreen() {
    var image = new RawImage { Width = 1, Height = 1, Format = PixelFormat.Rgb24, PixelData = [0, 0, 0] };
    var encoded = NokiaStartupLogoFile.ToBytes(NokiaStartupLogoFile.FromRawImage(image));
    Assert.That(encoded[12..], Is.All.EqualTo(255));
  }

  [Test]
  [Category("Unit")]
  public void Decode_RejectsRenamedForeignImages() {
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var image = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
      // Use the writer through the normal registry path and give its bytes the NSL extension.
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".nsl");
      try {
        Assert.That(FormatRegistry.Write(image, format, new FileInfo(path)), Is.True);
        Assert.Throws<InvalidDataException>(() => NokiaStartupLogoFile.FromSpan(File.ReadAllBytes(path)));
      } finally {
        File.Delete(path);
      }
    }
  }
}
