using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.MachineEmbroidery;
using FileFormat.MachineEmbroidery.Tests;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Xxx.Tests;

/// <summary>Singer / Compucon XXX held to pyembroidery: real files, a file it wrote, and files this writer wrote.</summary>
/// <remarks>Fixtures\Xxx\PROVENANCE.txt says where every fixture came from.</remarks>
[TestFixture]
public sealed class XxxTests {

  private static readonly string[] _FixtureNames = ["Star", "generated", "random1-me", "random1-premier", "scene-me-c", "scene-wilcom-c", "spiralbox"];

  private static string _FixtureDirectory => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Xxx");

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(_FixtureDirectory, name));

  private static XxxFile _ReadBack(RawImage picture) => XxxReader.FromBytes(XxxWriter.ToBytes(XxxFile.FromRawImage(picture)));

  private static readonly byte[] _EndEscape = [0x7F, 0x7F, 0x02, 0x14];

  private static List<string> _OurRead(XxxFile file)
    => EmbroideryTestSupport.Lines(file.Stitches).Concat(EmbroideryTestSupport.ThreadLines(file.Threads)).ToList();

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void TheStitchListIsTheOnePyEmbroideryRead(string name) {
    var file = XxxReader.FromBytes(_Fixture(name + ".xxx"));
    var path = Path.Combine(_FixtureDirectory, name + ".stitches.txt");
    Assert.Multiple(() => {
      Assert.That(EmbroideryTestSupport.Lines(file.Stitches), Is.EqualTo(EmbroideryTestSupport.ExpectedStitches(path)));
      Assert.That(EmbroideryTestSupport.ThreadLines(file.Threads), Is.EqualTo(EmbroideryTestSupport.ExpectedThreads(path)));
    });
  }

  /// <summary>
  /// Every fixture but random1-premier, whose colour blocks mostly sew nothing: pyembroidery's PES
  /// writer puts a needle-down into every such block, so its PES marks points the XXX does not sew.
  /// </summary>
  [TestCase("Star")]
  [TestCase("generated")]
  [TestCase("random1-me")]
  [TestCase("scene-me-c")]
  [TestCase("scene-wilcom-c")]
  [TestCase("spiralbox")]
  [Category("Unit")]
  public void TheDrawnDesignIsTheOneThePyEmbroideryConvertedPesDraws(string name) {
    var file = XxxReader.FromBytes(_Fixture(name + ".xxx"));
    EmbroideryTestSupport.AssertDrawsAsThePes(XxxFile.ToRawImage(file), _Fixture(name + ".pes"), file.Threads.Any(static t => t.Color == 0xFFFFFF));
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheFixturesAsTheReaderDoes(string name) {
    var path = Path.Combine(_FixtureDirectory, name + ".xxx");
    Assert.That(_OurRead(XxxReader.FromBytes(File.ReadAllBytes(path))), Is.EqualTo(EmbroideryTestSupport.PyEmbroideryRead(path)));
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithAFullDecode(string name) {
    var bytes = _Fixture(name + ".xxx");
    var info = XxxFile.ReadImageInfo(bytes);
    var image = XxxFile.ToRawImage(XxxReader.FromBytes(bytes));
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((image.Width, image.Height)));
  }

  // ============================================================================================
  // The writer
  // ============================================================================================

  private static IEnumerable<TestCaseData> _WriterPictures() {
    yield return new TestCaseData(EmbroideryTestSupport.Blocks(1, 1, 1)).SetArgDisplayNames("1x1");
    yield return new TestCaseData(EmbroideryTestSupport.Blocks(7, 3, 4)).SetArgDisplayNames("7x3, four colours");
    yield return new TestCaseData(EmbroideryTestSupport.Blocks(300, 9, 21)).SetArgDisplayNames("300x9, a full palette, runs longer than a record");
    yield return new TestCaseData(EmbroideryTestSupport.Gradient(64, 48)).SetArgDisplayNames("64x48 gradient");
    yield return new TestCaseData(EmbroideryTestSupport.TransparentEdges()).SetArgDisplayNames("transparent edges");
  }

  [TestCaseSource(nameof(_WriterPictures))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsWhatTheWriterWroteAsTheReaderDoes(RawImage picture) {
    var bytes = XxxWriter.ToBytes(XxxFile.FromRawImage(picture));
    Assert.That(_OurRead(XxxReader.FromBytes(bytes)), Is.EqualTo(EmbroideryTestSupport.WithScratchFile("written.xxx", bytes, EmbroideryTestSupport.PyEmbroideryRead)));
  }

  [TestCase(PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Rgba32)]
  [Category("Unit")]
  public void RoundTrip_APictureWithNoMoreColoursThanThePaletteIsLossless(PixelFormat format) {
    var source = EmbroideryTestSupport.Blocks(37, 21, 12);
    var input = format == PixelFormat.Rgb24 ? source : new RawImage { Width = 37, Height = 21, Format = PixelFormat.Rgba32, PixelData = source.ToRgba32() };
    var again = XxxFile.ToRawImage(_ReadBack(input));
    Assert.That((again.Width, again.Height), Is.EqualTo((37, 21)));
    Assert.That(again.ToRgb24(), Is.EqualTo(source.ToRgb24()));
  }

  [TestCaseSource(nameof(_WriterPictures))]
  [Category("Unit")]
  public void RoundTrip_TheShapesSurviveAndTheHeaderAgrees(RawImage picture) {
    var bytes = XxxWriter.ToBytes(XxxFile.FromRawImage(picture));
    var file = XxxReader.FromBytes(bytes);
    EmbroideryTestSupport.AssertSameShapes(picture, XxxFile.ToRawImage(file));
    Assert.Multiple(() => {
      Assert.That(file.Threads, Has.Count.LessThanOrEqualTo(XxxFile.PaletteSize));
      Assert.That(file.StatedStitchCount, Is.EqualTo(file.Stitches.Count - 1));
      Assert.That(BitConverter.ToInt32(bytes, 0xFC), Is.EqualTo(bytes.AsSpan().IndexOf(_EndEscape)));
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Xxx));
    });
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void AFixtureWrittenAgainReadsAsTheSameDesign(string name) {
    var file = XxxReader.FromBytes(_Fixture(name + ".xxx"));
    var again = XxxReader.FromBytes(XxxWriter.ToBytes(file));
    Assert.Multiple(() => {
      Assert.That(XxxFile.ToRawImage(again).PixelData, Is.EqualTo(XxxFile.ToRawImage(file).PixelData));
      Assert.That(again.Threads, Is.EqualTo(file.Threads));
      Assert.That(again.Stitches.Where(static s => s.Command is not (EmbroideryCommand.Jump or EmbroideryCommand.Stitch)),
        Is.EqualTo(file.Stitches.Where(static s => s.Command is not (EmbroideryCommand.Jump or EmbroideryCommand.Stitch))));
    });
  }

  [Test]
  [Category("Unit")]
  public void TrimsColourChangesAndLongMovesComeBackWhereTheyWerePut() {
    var design = new XxxFile {
      Threads = [new EmbroideryThread(0xED171F), new EmbroideryThread(0x0A55A3)],
      Stitches = [
        new(0, 0, EmbroideryCommand.Stitch),
        new(400, -10, EmbroideryCommand.Stitch),
        new(400, -10, EmbroideryCommand.Trim),
        new(-600, 300, EmbroideryCommand.ColorChange),
        new(-590, 300, EmbroideryCommand.Stitch),
        new(-590, 300, EmbroideryCommand.End),
      ],
    };
    var again = XxxReader.FromBytes(XxxWriter.ToBytes(design));
    Assert.That(again.Stitches.Where(static s => s.Command is not (EmbroideryCommand.Stitch or EmbroideryCommand.Jump)), Is.EqualTo(new EmbroideryStitch[] {
      new(400, -10, EmbroideryCommand.Trim),
      new(-600, 300, EmbroideryCommand.ColorChange),
      new(-590, 300, EmbroideryCommand.End),
    }));
    var sewn = again.Stitches.Where(static s => s.Command == EmbroideryCommand.Stitch).ToList();
    Assert.That(sewn.Select(static s => (s.X, s.Y)), Is.SupersetOf(new[] { (0.0, 0.0), (400.0, -10.0), (-590.0, 300.0) }));
    Assert.That(sewn.Count, Is.GreaterThanOrEqualTo(5), "the 400-unit stitch is sewn in pieces");
    Assert.That(again.Threads, Is.EqualTo(design.Threads));
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_ThroughTheRegistryIsLossless() {
    var source = EmbroideryTestSupport.Blocks(23, 11, 5);
    var entry = FormatRegistry.GetEntry(ImageFormat.Xxx);
    Assert.That(entry, Is.Not.Null);
    Assert.That(FormatRegistry.SupportedWriteFormats.Select(static e => e.Format), Does.Contain(ImageFormat.Xxx));
    var bytes = entry!.ConvertFromRawImage!(source);
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Xxx));
    Assert.That(entry.LoadRawImageFromBytes(bytes)!.ToRgb24(), Is.EqualTo(source.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void AFullyTransparentPictureIsRefused()
    => Assert.Throws<ArgumentException>(() => XxxFile.FromRawImage(new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[16] }));

  // ============================================================================================
  // Detection and refusal
  // ============================================================================================

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void AFileIsDetectedByItsStructure(string name)
    => Assert.That(FormatRegistry.DetectFromBytes(_Fixture(name + ".xxx")), Is.EqualTo(ImageFormat.Xxx));

  [TestCaseSource(typeof(EmbroideryTestSupport), nameof(EmbroideryTestSupport.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => XxxReader.FromBytes(foreign));
      Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(ImageFormat.Xxx));
      Assert.That(XxxFile.ReadImageInfo(foreign), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void AFileCutBeforeItsEndEscapeIsRefusedAsTruncated() {
    var bytes = _Fixture("spiralbox.xxx");
    var end = bytes.AsSpan().IndexOf(_EndEscape);
    var error = Assert.Throws<InvalidDataException>(() => XxxReader.FromBytes(bytes.AsSpan(0, end + 1).ToArray()));
    Assert.That(error!.Message, Does.Contain("truncated"));
  }

  [Test]
  [Category("Unit")]
  public void AFileCutInsideTheHeaderIsRefused()
    => Assert.Throws<InvalidDataException>(() => XxxReader.FromBytes(_Fixture("spiralbox.xxx").AsSpan(0, 200).ToArray()));

  [Test]
  [Explicit("Needs EMBROIDERY_CORPUS pointing at a directory of embroidery files.")]
  [Category("Integration")]
  public void TheSampleCorpus() {
    var directory = Environment.GetEnvironmentVariable("EMBROIDERY_CORPUS");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("EMBROIDERY_CORPUS is not set to an existing directory.");

    var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
      .Where(static f => Path.GetExtension(f).Equals(".xxx", StringComparison.OrdinalIgnoreCase)).ToList();
    if (files.Count == 0)
      Assert.Ignore("no XXX files in the corpus");

    foreach (var path in files)
      Assert.That(_OurRead(XxxReader.FromBytes(File.ReadAllBytes(path))), Is.EqualTo(EmbroideryTestSupport.PyEmbroideryRead(path)), path);
  }
}
