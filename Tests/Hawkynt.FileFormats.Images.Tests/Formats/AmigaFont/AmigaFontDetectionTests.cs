using System;
using System.IO;
using Hawkynt.FileFormats.Images;

namespace FileFormat.AmigaFont.Tests;

/// <summary>How fonts of the Amiga are found by the registry.</summary>
[TestFixture]
public sealed class AmigaFontDetectionTests {

  [TestCase("Jubilee.font", 2)]
  [TestCase("Jubilee/13", 1)]
  [TestCase("Jubilee-colour", 1)]
  [Category("Unit")]
  public void RealFont_IsDetectedAndRead(string name, int pictures) {
    var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, "AmigaFontFixtures", name));
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.AmigaFont));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName)), Is.EqualTo(ImageFormat.AmigaFont));
    Assert.That(FormatRegistry.Read(file), Is.Not.Null);
    Assert.That(FormatRegistry.GetEntry(ImageFormat.AmigaFont)!.GetImageCount!(file), Is.EqualTo(pictures));
  }

  [Test]
  [Category("Unit")]
  public void OtherPictureUnderTheName_IsNoFont([Values("FFD8FFE0", "89504E470D0A1A0A", "424D")] string start) {
    var file = new FileInfo(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".font"));
    try {
      var data = new byte[256];
      Convert.FromHexString(start).CopyTo(data, 0);
      File.WriteAllBytes(file.FullName, data);
      Assert.That(FormatRegistry.DetectFromFile(file), Is.Not.EqualTo(ImageFormat.AmigaFont));
      Assert.Catch<InvalidDataException>(() => AmigaFontReader.FromFile(file));
    } finally {
      file.Delete();
    }
  }
}
