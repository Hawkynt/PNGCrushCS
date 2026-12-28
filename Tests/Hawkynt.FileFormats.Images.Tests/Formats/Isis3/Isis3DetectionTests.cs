using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Isis3.Tests;

[TestFixture]
public sealed class Isis3DetectionTests {

  private static FileInfo _Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "Isis3Fixtures", name));

  private static IEnumerable<string> EveryCube() => File.ReadLines(_Fixture("expected.tsv").FullName).Select(static l => l.Split('\t')[0]);

  [TestCaseSource(nameof(EveryCube))]
  [Category("Unit")]
  public void TheRegistry_KnowsACubeByItsLabel(string name) {
    var file = _Fixture(name);
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.Isis3));
    Assert.That(FormatRegistry.Read(file)!.PixelData, Is.EqualTo(Isis3File.ToRawImage(Isis3Reader.FromFile(file)).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void ALabelOfPds_KeepsItsFormat() {
    var picture = new RawImage { Width = 4, Height = 4, Format = PixelFormat.Gray8, PixelData = new byte[16] };
    var file = new FileInfo(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".lbl"));
    try {
      Assert.That(FormatRegistry.Write(picture, ImageFormat.Pds, file));
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.Pds));
      Assert.That(FormatRegistry.Write(picture, ImageFormat.Isis3, file));
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.Isis3));
      Assert.That(FormatRegistry.Read(file)!.PixelData, Is.EqualTo(picture.PixelData));
    } finally {
      file.Delete();
      File.Delete(Path.ChangeExtension(file.FullName, ".cub"));
    }
  }

  [TestCase("object=isiscube\r\n", true)]
  [TestCase("# comment\n/* another */ Object = \"IsisCube\"\n", true)]
  [TestCase("Object = IsisCubes\n", false)]
  [TestCase("Object = Table\n", false)]
  [TestCase("PDS_VERSION_ID = PDS3\nOBJECT = IsisCube", false)]
  [TestCase("", false)]
  [Category("Unit")]
  public void OnlyTheFirstObjectDecides(string text, bool isCube)
    => Assert.That(Isis3File.MatchesSignature(System.Text.Encoding.ASCII.GetBytes(text)), Is.EqualTo(isCube ? true : (bool?)null));
}
