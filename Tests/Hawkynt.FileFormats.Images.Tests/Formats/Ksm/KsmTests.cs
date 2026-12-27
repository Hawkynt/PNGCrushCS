using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests.DstModelStitch;

namespace FileFormat.Ksm.Tests;

/// <summary>Pfaff KSM held to pyembroidery's reading of the EmbroidePy samples.</summary>
[TestFixture]
public sealed class KsmTests {

  private const string _Folder = "Ksm";
  private static readonly string[] _Samples = ["random1-wilcom.KSM", "spiralbox-wilcom.KSM", "random1-me.ksm"];

  private static KsmFile _Read(string name) => KsmReader.FromBytes(DstModelFixtures.Bytes(_Folder, name));

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void TheStitchListIsTheOnePyEmbroideryRead(string name) {
    var file = _Read(name);
    Assert.That(DstModelFixtures.Lines(file.Stitches, needles: file.Needles), Is.EqualTo(DstModelFixtures.StitchLines(_Folder, name)));
  }

  [TestCaseSource(nameof(_Samples))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheSamplesAsTheReaderDoes(string name) {
    var file = _Read(name);
    Assert.That(DstModelFixtures.PyEmbroideryRead(DstModelFixtures.PathOf(_Folder, name)), Is.EqualTo(DstModelFixtures.Lines(file.Stitches, needles: file.Needles)));
  }

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void ASampleIsDetectedByItsHeader(string name)
    => Assert.That(DstModelFixtures.Detect(DstModelFixtures.Bytes(_Folder, name), name), Is.EqualTo(ImageFormat.Ksm));

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void ASampleDecodesToAPicture(string name)
    => Assert.That(DstModelFixtures.Marked(KsmFile.ToRawImage(_Read(name))).Count(static m => m), Is.GreaterThan(0));

  [TestCaseSource(typeof(DstModelFixtures), nameof(DstModelFixtures.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Throws<InvalidDataException>(() => KsmReader.FromBytes(foreign));
    Assert.That(DstModelFixtures.Detect(foreign, "x.ksm"), Is.Not.EqualTo(ImageFormat.Ksm));
  }

  [Test]
  [Category("Unit")]
  public void AFileCutInsideItsHeaderIsRefused()
    => Assert.Throws<InvalidDataException>(() => KsmReader.FromBytes(DstModelFixtures.Bytes(_Folder, "random1-me.ksm")[..0x100]));
}
