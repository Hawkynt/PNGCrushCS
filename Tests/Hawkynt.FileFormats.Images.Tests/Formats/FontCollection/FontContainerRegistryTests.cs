using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.FontCollection.Tests;

/// <summary>Font collections, WOFF and WOFF2 as the registry knows them.</summary>
[TestFixture]
public sealed class FontContainerRegistryTests {

  [TestCase("shared.ttc", ImageFormat.FontCollection)]
  [TestCase("TestTTCv2.ttc", ImageFormat.FontCollection)]
  [TestCase("outlines.woff", ImageFormat.Woff)]
  [TestCase("outlines.woff2", ImageFormat.Woff2)]
  [TestCase("shared.woff2", ImageFormat.Woff2)]
  [Category("Unit")]
  public void AFileIsKnownByItsContentWhateverItsName(string name, ImageFormat format) {
    Assert.That(FormatRegistry.DetectFromBytes(FontFixtures.Bytes(name)), Is.EqualTo(format));

    var renamed = new FileInfo(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dat"));
    try {
      File.Copy(FontFixtures.Path(name), renamed.FullName);
      Assert.That(FormatRegistry.DetectFromFile(renamed), Is.EqualTo(format));
    } finally {
      renamed.Delete();
    }
  }

  [Test]
  [Category("Unit")]
  public void APictureUnderTheNameOfAFontIsNotReadAsOne(
    [Values(ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp)] ImageFormat picture,
    [Values(ImageFormat.FontCollection, ImageFormat.Woff, ImageFormat.Woff2)] ImageFormat font
  ) {
    var entry = FormatRegistry.GetEntry(font)!;
    foreach (var extension in entry.AllExtensions) {
      var file = new FileInfo(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + extension));
      try {
        Assert.That(FormatRegistry.Write(FontFixtures.Picture(16, 16), picture, file));
        file.Refresh();
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(picture), extension);
        Assert.That(entry.LoadRawImageFromBytes(File.ReadAllBytes(file.FullName)), Is.Null, extension);
      } finally {
        file.Delete();
      }
    }
  }

  [TestCase(ImageFormat.FontCollection, true)]
  [TestCase(ImageFormat.Woff, false)]
  [TestCase(ImageFormat.Woff2, true)]
  [Category("Unit")]
  public void EachIsWrittenAndThoseWithSeveralFontsHaveSeveralImages(ImageFormat format, bool several) {
    var entry = FormatRegistry.GetEntry(format)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));
    Assert.That(entry.VerifiedBy, Is.EqualTo(new[] { ConformanceOracle.FontTools }));
    Assert.That(entry.Capabilities.HasFlag(FormatCapability.MultiImage), Is.EqualTo(several));
  }
}
