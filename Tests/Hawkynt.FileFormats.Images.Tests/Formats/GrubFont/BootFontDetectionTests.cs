using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace FileFormat.GrubFont.Tests;

/// <summary>How fonts of GNU Unifont, GRUB and DOS are told from other files of their names.</summary>
[TestFixture]
public sealed class BootFontDetectionTests {

  [TestCase(ImageFormat.UnifontHex, "excerpt.hex")]
  [TestCase(ImageFormat.GrubFont, "terminus-12.pf2")]
  [TestCase(ImageFormat.DosCodePageFont, "8x16-font.cpi")]
  [TestCase(ImageFormat.DosCodePageFont, "8x16-fontnt.cpi")]
  [TestCase(ImageFormat.DosCodePageFont, "8x16-drfont.cpi")]
  [TestCase(ImageFormat.DosCodePageFont, "8x16.cp")]
  [Category("Unit")]
  public void RealFont_IsDetectedAndRead(ImageFormat format, string name) {
    var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, "BootFontFixtures", name));
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName)), Is.EqualTo(format));
    Assert.That(FormatRegistry.Read(file), Is.Not.Null);
  }

  [TestCase(".hex", ":10010000214601360121470136007EFE09D2190140\n:00000001FF\n")]
  [TestCase(".hex", "0000: 46 49 4C 45\n")]
  [Category("Unit")]
  public void OtherHexFile_IsNoFont(string extension, string text) => _With(extension, System.Text.Encoding.ASCII.GetBytes(text), file => {
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.Unknown));
    Assert.That(FormatRegistry.Read(file), Is.Null);
  });

  [Test]
  [Category("Unit")]
  public void FontBehindALongComment_IsDetectedByItsName()
    => _With(".hex", System.Text.Encoding.ASCII.GetBytes($"# {new string('a', 200)}\n0041:0000000018242442427E424242420000\n"),
      file => Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.UnifontHex)));

  [Test]
  [Category("Unit")]
  public void OtherPicturesUnderTheseNames_AreNoFonts([Values(".hex", ".pf2", ".cpi", ".cpx", ".cp")] string extension, [Values("FFD8FFE0", "89504E470D0A1A0A", "424D")] string start) {
    var data = new byte[256];
    Convert.FromHexString(start).CopyTo(data, 0);
    _With(extension, data, file => {
      Assert.That(new[] { ImageFormat.UnifontHex, ImageFormat.GrubFont, ImageFormat.DosCodePageFont }, Has.None.EqualTo(FormatRegistry.DetectFromFile(file)));
      Assert.Catch<InvalidDataException>(() => UnifontHex.UnifontHexReader.FromBytes(data));
      Assert.Catch<InvalidDataException>(() => GrubFontReader.FromBytes(data));
      Assert.Catch<InvalidDataException>(() => DosCodePageFont.DosCodePageFontReader.FromBytes(data));
    });
  }

  private static void _With(string extension, byte[] data, Action<FileInfo> check) {
    var file = new FileInfo(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + extension));
    try {
      File.WriteAllBytes(file.FullName, data);
      check(file);
    } finally {
      file.Delete();
    }
  }
}
