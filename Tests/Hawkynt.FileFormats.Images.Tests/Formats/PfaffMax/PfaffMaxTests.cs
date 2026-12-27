using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests.Embroidery;

namespace FileFormat.PfaffMax.Tests;

/// <summary>
/// Pfaff MAX held to pyembroidery's reading of a synthetic file (no public sample may be
/// committed) and, behind EMBROIDERY_CORPUS, of the CC BY-NC-SA shamrockin.max.
/// </summary>
[TestFixture]
public sealed class PfaffMaxTests {

  private const string _Folder = "PfaffMax";
  private const double _Scale = 1.235;

  private static PfaffMaxFile _Read(string name) => PfaffMaxReader.FromBytes(EmbroideryFixtures.Bytes(_Folder, name));

  [Test]
  [Category("Unit")]
  public void TheStitchListIsTheOnePyEmbroideryRead()
    => Assert.That(EmbroideryFixtures.Lines(_Read("synthetic.max").Stitches, _Scale), Is.EqualTo(EmbroideryFixtures.StitchLines(_Folder, "synthetic.max")));

  [Test]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheFileAsTheReaderDoes()
    => Assert.That(EmbroideryFixtures.PyEmbroideryRead(EmbroideryFixtures.PathOf(_Folder, "synthetic.max")),
      Is.EqualTo(EmbroideryFixtures.Lines(_Read("synthetic.max").Stitches, _Scale)));

  [Test]
  [Category("Unit")]
  public void TheFileIsDetectedByItsMagic()
    => Assert.That(EmbroideryFixtures.Detect(EmbroideryFixtures.Bytes(_Folder, "synthetic.max"), "synthetic.max"), Is.EqualTo(ImageFormat.PfaffMax));

  [Test]
  [Category("Unit")]
  public void AFileWithFewerRecordsThanItCountsIsRefused()
    => Assert.Throws<InvalidDataException>(() => PfaffMaxReader.FromBytes(EmbroideryFixtures.Bytes(_Folder, "synthetic.max")[..0xE5]));

  [TestCaseSource(typeof(EmbroideryFixtures), nameof(EmbroideryFixtures.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Throws<InvalidDataException>(() => PfaffMaxReader.FromBytes(foreign));
    Assert.That(EmbroideryFixtures.Detect(foreign, "x.max"), Is.Not.EqualTo(ImageFormat.PfaffMax));
  }

  [Test]
  [Explicit("reads EMBROIDERY_CORPUS/shamrockin.max, which may not be committed")]
  [Category("Conformance")]
  public void Corpus_ShamrockIsReadAsPyEmbroideryReadsIt() {
    var corpus = Environment.GetEnvironmentVariable("EMBROIDERY_CORPUS");
    var path = string.IsNullOrEmpty(corpus) ? null : Path.Combine(corpus, "shamrockin.max");
    if (path == null || !File.Exists(path))
      Assert.Ignore("set EMBROIDERY_CORPUS to a directory holding shamrockin.max");

    var file = PfaffMaxReader.FromBytes(File.ReadAllBytes(path!));
    Assert.That(EmbroideryFixtures.PyEmbroideryRead(path!).Where(static l => !l.StartsWith("THREAD ", StringComparison.Ordinal)),
      Is.EqualTo(EmbroideryFixtures.Lines(file.Stitches, _Scale)));
  }
}
