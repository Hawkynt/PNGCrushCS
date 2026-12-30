using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Type1Font.Tests;

/// <summary>Type 1 fonts as the registry knows them.</summary>
[TestFixture]
public sealed class Type1FontRegistryTests {

  private static void _With(string extension, Action<FileInfo> action) {
    var file = new FileInfo(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + extension));
    try {
      action(file);
    } finally {
      file.Delete();
    }
  }

  [TestCase("plain.pfb")]
  [TestCase("plain.pfa")]
  [TestCase("plain.t1")]
  [TestCase("TestT1-Regular.pfa")]
  [TestCase("TestT1-Regular.pfb")]
  [Category("Unit")]
  public void AFontIsKnownByItsContentWhateverItsName(string name) {
    Assert.That(FormatRegistry.DetectFromBytes(Type1FontTests.Bytes(name)), Is.EqualTo(ImageFormat.Type1Font));
    foreach (var extension in new[] { ".dat", ".pfa", ".pfb", ".t1" })
      _With(extension, file => {
        File.Copy(Type1FontTests.PathOf(name), file.FullName);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.Type1Font), extension);
        Assert.That(FormatRegistry.Read(file)!.Height, Is.EqualTo(48), extension);
      });
  }

  [Test]
  [Category("Unit")]
  public void APostScriptPageIsNotTakenForAFont()
    => Assert.That(FormatRegistry.DetectFromBytes("%!PS-Adobe-3.0\n%%EOF\n0 0 moveto 10 10 lineto stroke showpage\n"u8), Is.Not.EqualTo(ImageFormat.Type1Font));

  [Test]
  [Category("Unit")]
  public void APictureUnderTheNameOfAFontIsNotReadAsOne([Values(ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp)] ImageFormat picture, [Values(".pfb", ".pfa")] string extension)
    => _With(extension, file => {
      var image = new RawImage { Width = 16, Height = 16, Format = PixelFormat.Rgb24, PixelData = new byte[16 * 16 * 3] };
      Assert.That(FormatRegistry.Write(image, picture, file));
      file.Refresh();
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(picture));
      Assert.That(FormatRegistry.GetEntry(ImageFormat.Type1Font)!.LoadRawImageFromBytes(File.ReadAllBytes(file.FullName)), Is.Null);
    });

  [Test]
  [Category("Unit")]
  public void ItIsReadAndWrittenAndCheckedByFontTools() {
    var entry = FormatRegistry.GetEntry(ImageFormat.Type1Font)!;
    Assert.That(entry.AllExtensions, Is.EquivalentTo(new[] { ".pfb", ".pfa" }));
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));
    Assert.That(entry.VerifiedBy, Is.EqualTo(new[] { ConformanceOracle.FontTools }));
  }
}
