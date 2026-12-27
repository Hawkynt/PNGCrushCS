using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests.Embroidery;

namespace FileFormat.Shv.Tests;

/// <summary>Husqvarna Viking SHV held to pyembroidery's reading of the EmbroidePy samples.</summary>
[TestFixture]
public sealed class ShvTests {

  private const string _Folder = "Shv";
  private static readonly string[] _Samples = ["spiralbox-me.shv", "spiralbox-wilcom.SHV", "random1-wilcom.SHV"];

  private static ShvFile _Read(string name) => ShvReader.FromBytes(EmbroideryFixtures.Bytes(_Folder, name));

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void TheStitchListIsTheOnePyEmbroideryRead(string name)
    => Assert.That(EmbroideryFixtures.Lines(_Read(name).Stitches), Is.EqualTo(EmbroideryFixtures.StitchLines(_Folder, name)));

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void TheThreadsAreTheOnesPyEmbroideryNamed(string name)
    => Assert.That(EmbroideryFixtures.ThreadLines(_Read(name).Threads), Is.EqualTo(EmbroideryFixtures.ThreadLines(_Folder, name)));

  [TestCaseSource(nameof(_Samples))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheSamplesAsTheReaderDoes(string name) {
    var file = _Read(name);
    var expected = EmbroideryFixtures.Lines(file.Stitches).Concat(EmbroideryFixtures.ThreadLines(file.Threads).Select(static t => "THREAD " + t));
    Assert.That(EmbroideryFixtures.PyEmbroideryRead(EmbroideryFixtures.PathOf(_Folder, name)), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void ASampleIsDetectedByItsBanner(string name)
    => Assert.That(FormatRegistry.DetectFromBytes(EmbroideryFixtures.Bytes(_Folder, name)), Is.EqualTo(ImageFormat.Shv));

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void ASampleDecodesToAPicture(string name) {
    var image = ShvFile.ToRawImage(_Read(name));
    Assert.That(EmbroideryFixtures.Marked(image).Count(static m => m), Is.GreaterThan(0));
  }

  [TestCaseSource(typeof(EmbroideryFixtures), nameof(EmbroideryFixtures.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Throws<InvalidDataException>(() => ShvReader.FromBytes(foreign));
    Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(ImageFormat.Shv));
  }

  [Test]
  [Category("Unit")]
  public void AFileCutInsideItsThreadTableIsRefused()
    => Assert.Throws<InvalidDataException>(() => ShvReader.FromBytes(EmbroideryFixtures.Bytes(_Folder, "random1-wilcom.SHV")[..100]));
}
