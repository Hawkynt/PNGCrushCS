using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.MacResource.Tests;

[TestFixture]
public sealed class MacResourceFormatTests {

  private static IEnumerable<string> _Names() => MacResourceTests.FixtureNames();

  [TestCaseSource(nameof(_Names))]
  [Category("Unit")]
  public void AResourceFork_IsKnownByItsBytes(string name) {
    // What has a data fork in MacBinary may be a document of any kind.
    var expected = name == "mac-binary-data.rsrc" ? (bool?)null : true;
    var data = MacResourceTests.Bytes(name);
    Assert.That(MacResourceFile.MatchesSignature(data), Is.EqualTo(expected));
    if (expected == true)
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.MacResource));
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  [Category("Unit")]
  public void APictureNamedRsrc_IsNoResourceFork(ImageFormat format) {
    var picture = new RawImage { Width = 40, Height = 30, Format = PixelFormat.Rgb24, PixelData = new byte[40 * 30 * 3] };
    var file = new FileInfo(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".rsrc"));
    try {
      File.WriteAllBytes(file.FullName, FormatRegistry.GetEntry(format)!.ConvertFromRawImage!(picture));
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format));
      Assert.That(() => MacResourceReader.FromFile(file), Throws.InstanceOf<InvalidDataException>());
    } finally {
      file.Delete();
    }
  }

  /// <summary>Rez reads those: they are source text, which describes resources and holds none.</summary>
  [Test]
  [Category("Unit")]
  public void SourceTextOfRez_IsNotClaimed()
    => Assert.That(FormatRegistry.GetEntry(ImageFormat.MacResource)!.AllExtensions, Is.EqualTo(new[] { ".rsrc" }));
}
