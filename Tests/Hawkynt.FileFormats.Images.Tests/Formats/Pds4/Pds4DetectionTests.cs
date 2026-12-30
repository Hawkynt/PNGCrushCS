using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Pds4.Tests;

[TestFixture]
public sealed class Pds4DetectionTests {

  private const string _NAMESPACE = "xmlns=\"http://pds.nasa.gov/pds4/pds/v1\"";

  private static FileInfo _Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "Pds4Fixtures", name));

  private static IEnumerable<string> EveryLabel() => File.ReadLines(_Fixture("expected.tsv").FullName).Select(static l => l.Split('\t')[0]).Distinct().Append("M044416018SE_browse.xml");

  [TestCaseSource(nameof(EveryLabel))]
  [Category("Unit")]
  public void TheRegistry_KnowsAProductByItsLabel(string name) {
    var file = _Fixture(name);
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.Pds4));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName)), Is.EqualTo(ImageFormat.Pds4));
    Assert.That(FormatRegistry.Read(file)!.PixelData, Is.EqualTo(Pds4File.ToRawImage(Pds4Reader.FromFile(file)).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesOfTheSameExtension_AreNoProducts([Values(".xml", ".lblx")] string extension) {
    var file = new FileInfo(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + extension));
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    try {
      File.WriteAllText(file.FullName, "<?xml version=\"1.0\"?>\n<project name=\"build\">" + new string(' ', 100) + "</project>\n");
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.Unknown));
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
        var bytes = FormatRegistry.Write(picture, format)!;
        File.WriteAllBytes(file.FullName, bytes);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format));
        Assert.That(() => Pds4Reader.FromSpan(bytes), Throws.InstanceOf<InvalidDataException>());
      }
    } finally {
      file.Delete();
    }
  }

  [TestCase("<Product_Observational " + _NAMESPACE + ">", true)]
  [TestCase("<Product_Thumbnail " + _NAMESPACE, true)]
  [TestCase("\uFEFF<?xml version=\"1.0\"?>\r\n<!-- <Product_Bundle> --><?x y?>\n<pds:Product_Browse\n xmlns:pds='http://pds.nasa.gov/pds4/pds/v1'>", true)]
  [TestCase("<Product_Bundle " + _NAMESPACE + ">", false)]
  [TestCase("<Product_Observational xmlns=\"http://example.org\"><a " + _NAMESPACE + "/>", false)]
  [TestCase("<Product_Observational>", false)]
  [TestCase("<Product_Observational", false)]
  [TestCase("<!-- never closed <Product_Observational " + _NAMESPACE + ">", false)]
  [TestCase("PDS_VERSION_ID = PDS3", false)]
  [TestCase("", false)]
  [Category("Unit")]
  public void OnlyTheOutermostElementDecides(string text, bool isProduct)
    => Assert.That(Pds4File.MatchesSignature(Encoding.UTF8.GetBytes(text)), Is.EqualTo(isProduct ? true : (bool?)null));
}
