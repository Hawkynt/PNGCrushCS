using System;
using System.IO;
using System.Linq;
using FileFormat.MachineEmbroidery;
using FileFormat.MachineEmbroidery.Tests;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Sew.Tests;

/// <summary>Janome SEW held to pyembroidery's reading of real files.</summary>
/// <remarks>Fixtures\Sew\PROVENANCE.txt says where every fixture came from.</remarks>
[TestFixture]
public sealed class SewTests {

  private static readonly string[] _FixtureNames = ["Star", "random1-wilcom", "random2-premier", "scene-me", "spiralb0"];

  private static string _FixtureDirectory => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Sew");

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(_FixtureDirectory, name));

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void TheStitchListIsTheOnePyEmbroideryRead(string name) {
    var file = SewReader.FromBytes(_Fixture(name + ".sew"));
    Assert.That(EmbroideryTestSupport.Lines(file.Stitches),
      Is.EqualTo(EmbroideryTestSupport.ExpectedStitches(Path.Combine(_FixtureDirectory, name + ".stitches.txt"))));
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void TheThreadsAreTheOnesPyEmbroideryRead(string name) {
    var file = SewReader.FromBytes(_Fixture(name + ".sew"));
    var expected = File.ReadAllLines(Path.Combine(_FixtureDirectory, name + ".stitches.txt"))
      .Where(static l => l.StartsWith("THREAD ", StringComparison.Ordinal)).ToList();
    Assert.That(file.Threads.Select(static t => $"THREAD #{t.Color:x6},{t.Description},{t.Catalog}"), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void TheDrawnDesignIsTheOneThePyEmbroideryConvertedPesDraws(string name) {
    var file = SewReader.FromBytes(_Fixture(name + ".sew"));
    EmbroideryTestSupport.AssertDrawsAsThePes(SewFile.ToRawImage(file), _Fixture(name + ".pes"), file.Threads.Any(static t => t.Color == 0xFFFFFF));
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheFixturesAsTheReaderDoes(string name) {
    var path = Path.Combine(_FixtureDirectory, name + ".sew");
    var file = SewReader.FromBytes(File.ReadAllBytes(path));
    Assert.That(EmbroideryTestSupport.Lines(file.Stitches).Concat(EmbroideryTestSupport.ThreadLines(file.Threads)),
      Is.EqualTo(EmbroideryTestSupport.PyEmbroideryRead(path)));
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithAFullDecode(string name) {
    var bytes = _Fixture(name + ".sew");
    var info = SewFile.ReadImageInfo(bytes);
    var image = SewFile.ToRawImage(SewReader.FromBytes(bytes));
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((image.Width, image.Height)));
  }

  [TestCase("random1-wilcom")]
  [TestCase("random2-premier")]
  [TestCase("scene-me")]
  [TestCase("spiralb0")]
  [TestCase("Star")]
  [Category("Unit")]
  public void AFileIsDetectedByItsStructure(string name)
    => Assert.That(FormatRegistry.DetectFromBytes(_Fixture(name + ".sew")), Is.EqualTo(ImageFormat.Sew));

  [Test]
  [Category("Unit")]
  public void TheFormatIsReadOnly()
    => Assert.That(FormatRegistry.SupportedWriteFormats.Select(static e => e.Format), Does.Not.Contain(ImageFormat.Sew));

  [Test]
  [Category("Unit")]
  public void AColourChangeEscapeIgnoresItsDistanceAndAJumpEscapeMoves() {
    var bytes = new byte[SewFile.StitchOffset];
    bytes[0] = 1;
    bytes[2] = 10;
    byte[] records = [5, 3, 0x80, 0x01, 9, 9, 0x80, 0x04, 0xF6, 0x02, 0x80, 0x10, 4, 0xFC, 0x80, 0x10];
    var file = SewReader.FromBytes(bytes.Concat(records).ToArray());
    Assert.That(file.Stitches, Is.EqualTo(new EmbroideryStitch[] {
      new(5, -3, EmbroideryCommand.Stitch),
      new(5, -3, EmbroideryCommand.ColorChange),
      new(-5, -5, EmbroideryCommand.Jump),
      new(-1, -1, EmbroideryCommand.Stitch),
      new(-1, -1, EmbroideryCommand.End),
    }));
    Assert.That(file.Threads[0].Description, Is.EqualTo("Red"));
  }

  [TestCaseSource(typeof(EmbroideryTestSupport), nameof(EmbroideryTestSupport.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => SewReader.FromBytes(foreign));
      Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(ImageFormat.Sew));
      Assert.That(SewFile.ReadImageInfo(foreign), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void AFileCutBeforeTheStitchesIsRefused() {
    var error = Assert.Throws<InvalidDataException>(() => SewReader.FromBytes(_Fixture("scene-me.sew").AsSpan(0, 4000).ToArray()));
    Assert.That(error!.Message, Does.Contain("too small"));
  }

  [Test]
  [Category("Unit")]
  public void AColourTableRunningIntoTheStitchesIsRefused() {
    var bytes = _Fixture("scene-me.sew");
    bytes[0] = 0xFF;
    bytes[1] = 0xFF;
    Assert.Throws<InvalidDataException>(() => SewReader.FromBytes(bytes));
  }

  [Test]
  [Explicit("Needs EMBROIDERY_CORPUS pointing at a directory of embroidery files.")]
  [Category("Integration")]
  public void TheSampleCorpus() {
    var directory = Environment.GetEnvironmentVariable("EMBROIDERY_CORPUS");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("EMBROIDERY_CORPUS is not set to an existing directory.");

    var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
      .Where(static f => Path.GetExtension(f).Equals(".sew", StringComparison.OrdinalIgnoreCase)).ToList();
    if (files.Count == 0)
      Assert.Ignore("no SEW files in the corpus");

    foreach (var path in files) {
      var file = SewReader.FromBytes(File.ReadAllBytes(path));
      Assert.That(EmbroideryTestSupport.Lines(file.Stitches).Concat(EmbroideryTestSupport.ThreadLines(file.Threads)),
        Is.EqualTo(EmbroideryTestSupport.PyEmbroideryRead(path)), path);
    }
  }
}
