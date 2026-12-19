using System;
using FileFormat.Nie;

namespace FileFormat.Nie.Tests;

[TestFixture]
public sealed class DataTypeTests {

  [Test]
  [Category("Unit")]
  public void NiePixelConfig_HasFourValues()
    => Assert.That(Enum.GetValues<NiePixelConfig>(), Has.Length.EqualTo(4));

  [TestCase(NiePixelConfig.Bgra8, "FF626E34")]
  [TestCase(NiePixelConfig.BgraPremul8, "FF627034")]
  [TestCase(NiePixelConfig.Bgra16, "FF626E38")]
  [TestCase(NiePixelConfig.BgraPremul16, "FF627038")]
  [Category("Unit")]
  public void NiePixelConfig_IsWrittenAsTheSpecificationsBytes(NiePixelConfig config, string bytes) {
    var twelve = new byte[12];
    NieConfiguration.Write(twelve, config, 3, 2);
    Assert.That(Convert.ToHexString(twelve, 0, 4), Is.EqualTo(bytes));
    Assert.That(NieConfiguration.Parse(twelve)!.Value.Config, Is.EqualTo(config));
  }

  [Test]
  [Category("Unit")]
  public void HeaderSize_Is16()
    => Assert.That(NieFile.HeaderSize, Is.EqualTo(16));

  [Test]
  [Category("Unit")]
  public void MagicBytes_Correct() {
    Assert.Multiple(() => {
      Assert.That(NieFile.MagicBytes[0], Is.EqualTo(0x6E));
      Assert.That(NieFile.MagicBytes[1], Is.EqualTo(0xC3));
      Assert.That(NieFile.MagicBytes[2], Is.EqualTo(0xAF));
      Assert.That(NieFile.MagicBytes[3], Is.EqualTo(0x45));
    });
  }

  [Test]
  [Category("Unit")]
  public void NieFile_Defaults() {
    var file = new NieFile();
    Assert.Multiple(() => {
      Assert.That(file.Width, Is.EqualTo(0));
      Assert.That(file.Height, Is.EqualTo(0));
      Assert.That(file.PixelConfig, Is.EqualTo((NiePixelConfig)0));
      Assert.That(file.PixelData, Is.Empty);
      Assert.That(file.IsPremultiplied, Is.False);
      Assert.That(file.Is16Bit, Is.False);
      Assert.That(file.BytesPerPixel, Is.EqualTo(4));
    });
  }

  [Test]
  [Category("Unit")]
  public void NieFile_BytesPerPixel_8bit()
    => Assert.That(new NieFile { PixelConfig = NiePixelConfig.Bgra8 }.BytesPerPixel, Is.EqualTo(4));

  [Test]
  [Category("Unit")]
  public void NieFile_BytesPerPixel_16bit()
    => Assert.That(new NieFile { PixelConfig = NiePixelConfig.Bgra16 }.BytesPerPixel, Is.EqualTo(8));

  [Test]
  [Category("Unit")]
  public void NieFile_FromRawImage_Null_Throws()
    => Assert.Throws<ArgumentNullException>(() => NieFile.FromRawImage(null!));
}
