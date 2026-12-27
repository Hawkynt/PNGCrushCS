using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Embroidery;
using FileFormat.Embroidery.Tests;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Pec.Tests;

/// <summary>Stand-alone Brother PEC held to pyembroidery: its reading of the same bytes and of what the writer wrote.</summary>
[TestFixture]
public sealed class PecTests {

  private static readonly string[] _Designs = EmbroideryFixtures.Designs;

  private static List<string> _Lines(PecFile file) => EmbroideryOracle.Lines(file.Stitches, file.Threads);

  private static PecFile _Fixture(string design) => PecReader.FromBytes(EmbroideryFixtures.Bytes(design + ".pec"));

  /// <summary>Pictures only in named chart colours, so that the round trip keeps every pixel.</summary>
  private static IEnumerable<TestCaseData> _ChartPictures() {
    yield return new TestCaseData(EmbroideryFixtures.Picture(1, 1, [0xED171F])).SetArgDisplayNames("1x1");
    yield return new TestCaseData(EmbroideryFixtures.Picture(37, 11, [0xED171F, 0x0A55A3, 0xFFFF00, 0x000000, 0xF0F0F0])).SetArgDisplayNames("37x11 five threads");
    yield return new TestCaseData(EmbroideryFixtures.Framed(0x008777)).SetArgDisplayNames("transparent frame");
  }

  private static IEnumerable<TestCaseData> _WriterPictures() {
    foreach (var data in _ChartPictures())
      yield return data;
    yield return new TestCaseData(EmbroideryFixtures.Picture(300, 7, [0x123456, 0xABCDEF, 0x777777])).SetArgDisplayNames("off-chart, long runs");
  }

  // ============================================================================================
  // Against pyembroidery's reading, captured
  // ============================================================================================

  [TestCaseSource(nameof(_Designs))]
  [Category("Unit")]
  public void TheStitchListAndThreadsAreThePyEmbroideryRead(string design)
    => Assert.That(_Lines(_Fixture(design)), Is.EqualTo(EmbroideryFixtures.Expected(design + ".pec")));

  [TestCaseSource(nameof(_Designs))]
  [Category("Unit")]
  public void TheDrawnDesignIsTheOneThePyEmbroideryConvertedPesDraws(string design) {
    var file = _Fixture(design);
    EmbroideryFixtures.AssertDrawsLikePes(file.Stitches, PecFile.ToRawImage(file), EmbroideryFixtures.Bytes(design + ".pec.pes"));
  }

  [Test]
  [Category("Unit")]
  public void ADuplicateColourIsReadAsAStopAndWrittenBackAsTheSameIndex() {
    var file = _Fixture("stops");
    Assert.That(file.Stitches.Count(static s => s.Command == EmbroideryCommand.Stop), Is.EqualTo(1));
    Assert.That(file.ColorIndices, Is.EqualTo(new byte[] { 13, 13, 2 }));

    var again = PecReader.FromBytes(PecWriter.ToBytes(file with { }));
    Assert.That(again.ColorIndices, Is.EqualTo(file.ColorIndices));
    Assert.That(_Lines(again), Is.EqualTo(_Lines(file)));
  }

  [TestCaseSource(nameof(_Designs))]
  [Category("Unit")]
  public void TheIconsAreDecodedOnePerBlockAndOneForTheDesign(string design) {
    var file = _Fixture(design);
    var blocks = file.ColorIndices.Count;
    Assert.Multiple(() => {
      Assert.That(file.Icons, Has.Count.EqualTo(blocks + 1));
      Assert.That(PecFile.ImageCount(file), Is.EqualTo(blocks + 2));
      var icon = PecFile.ToRawImage(file, 1);
      Assert.That((icon.Width, icon.Height), Is.EqualTo((48, 38)));
      // The blank frame's top edge: x 4..43 on row 1.
      Assert.That(icon.PixelData[(1 * 48 + 4) * 3], Is.Zero);
      Assert.That(icon.PixelData[(1 * 48 + 3) * 3], Is.EqualTo(255));
    });
  }

  [TestCaseSource(nameof(_Designs))]
  [Category("Unit")]
  public void IconsDrawnForTheStitchesArePyEmbroiderysWhereItDrewTheSameStitches(string design) {
    // pyembroidery drew its icons from the design before writing; for these designs that list
    // has the same bounds and stitch positions as the one read back.
    var file = _Fixture(design);
    var (minX, minY, maxX, maxY) = (file.Stitches.Min(s => s.X), file.Stitches.Min(s => s.Y), file.Stitches.Max(s => s.X), file.Stitches.Max(s => s.Y));
    var drawn = PecWriter.DrawIcons(file.Stitches, (minX, minY, maxX, maxY));
    Assert.That(drawn, Has.Count.EqualTo(file.Icons.Count));
    Assert.That(drawn[0], Is.EqualTo(file.Icons[0]), "design icon");
  }

  // ============================================================================================
  // Against pyembroidery, live
  // ============================================================================================

  [TestCaseSource(nameof(_Designs))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheFixturesAsTheReaderDoes(string design)
    => Assert.That(_Lines(_Fixture(design)), Is.EqualTo(EmbroideryOracle.Read(EmbroideryFixtures.PathOf(design + ".pec"))));

  [TestCaseSource(nameof(_WriterPictures))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsWhatTheWriterWroteAsTheReaderDoes(RawImage picture) {
    var bytes = PecWriter.ToBytes(PecFile.FromRawImage(picture));
    var theirs = EmbroideryFixtures.WithFile("written.pec", bytes, EmbroideryOracle.Read);
    Assert.That(_Lines(PecReader.FromBytes(bytes)), Is.EqualTo(theirs));
  }

  [TestCaseSource(nameof(_Designs))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsARewrittenFixtureAsTheReaderDoes(string design) {
    var file = _Fixture(design);
    var bytes = PecWriter.ToBytes(new PecFile { Label = file.Label, Stitches = file.Stitches, Threads = file.Threads });
    var theirs = EmbroideryFixtures.WithFile("rewritten.pec", bytes, EmbroideryOracle.Read);
    Assert.That(_Lines(PecReader.FromBytes(bytes)), Is.EqualTo(theirs));
    Assert.That(EmbroideryOracle.StitchLines(theirs), Is.EqualTo(EmbroideryOracle.StitchLines(_Lines(file))));
  }

  // ============================================================================================
  // Round trips
  // ============================================================================================

  [TestCaseSource(nameof(_ChartPictures))]
  [Category("Unit")]
  public void RoundTrip_APictureInChartColoursIsLossless(RawImage picture) {
    var back = PecFile.ToRawImage(PecReader.FromBytes(PecWriter.ToBytes(PecFile.FromRawImage(picture))));
    var expected = picture.ToRgba32();
    var rgb = new byte[picture.Width * picture.Height * 3];
    for (var i = 0; i < picture.Width * picture.Height; ++i)
      if (expected[i * 4 + 3] == 0)
        rgb.AsSpan(i * 3, 3).Fill(255);
      else
        expected.AsSpan(i * 4, 3).CopyTo(rgb.AsSpan(i * 3));

    Assert.That((back.Width, back.Height), Is.EqualTo((picture.Width, picture.Height)));
    Assert.That(back.PixelData, Is.EqualTo(rgb));
  }

  [TestCaseSource(nameof(_Designs))]
  [Category("Unit")]
  public void AFixtureWrittenAgainKeepsItsStitchesLabelIndicesAndIcons(string design) {
    var file = _Fixture(design);
    var again = PecReader.FromBytes(PecWriter.ToBytes(file));
    Assert.Multiple(() => {
      Assert.That(_Lines(again), Is.EqualTo(_Lines(file)));
      Assert.That(again.Label, Is.EqualTo(file.Label));
      Assert.That(again.ColorIndices, Is.EqualTo(file.ColorIndices));
      Assert.That(again.Icons, Is.EqualTo(file.Icons));
    });
  }

  [Test]
  [Category("Unit")]
  public void ASixteenCharacterLabelSurvivesAndALongerOneIsRefused() {
    var file = _Fixture("plain");
    Assert.That(PecReader.FromBytes(PecWriter.ToBytes(file with { Label = "ABCDEFGHIJKLMNOP" })).Label, Is.EqualTo("ABCDEFGHIJKLMNOP"));
    Assert.Throws<ArgumentException>(() => PecWriter.ToBytes(file with { Label = "ABCDEFGHIJKLMNOPQ" }));
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_ThroughTheRegistry() {
    var picture = EmbroideryFixtures.Picture(23, 9, [0xED171F, 0x0A55A3]);
    var bytes = FormatRegistry.GetEntry(ImageFormat.Pec)!.ConvertFromRawImage!(picture);
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Pec));
    Assert.That(FormatRegistry.SupportedWriteFormats.Select(static e => e.Format), Does.Contain(ImageFormat.Pec));
  }

  [Test]
  [Category("Unit")]
  public void AMoveLongerThanOneRecordIsSplitAndComesBackWhole() {
    var file = new PecFile {
      Stitches = [new(0, 0, EmbroideryCommand.Stitch), new(5000, -3000, EmbroideryCommand.Jump), new(5010, -3000, EmbroideryCommand.Stitch), new(5010, -3000, EmbroideryCommand.End)],
      Threads = [new(0xED171F)],
    };
    var back = PecReader.FromBytes(PecWriter.ToBytes(file));
    Assert.That(back.Stitches.Where(static s => s.Command == EmbroideryCommand.Stitch).Select(static s => (s.X, s.Y)), Is.EqualTo(new[] { (0d, 0d), (5010d, -3000d) }));
  }

  [TestCaseSource(nameof(_Designs))]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithAFullDecode(string design) {
    var bytes = EmbroideryFixtures.Bytes(design + ".pec");
    var file = PecReader.FromBytes(bytes);
    var picture = PecFile.ToRawImage(file);
    var info = PecFile.ReadImageInfo(bytes);
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.FrameCount), Is.EqualTo((picture.Width, picture.Height, PecFile.ImageCount(file))));
  }

  // ============================================================================================
  // Detection and refusal
  // ============================================================================================

  [TestCaseSource(nameof(_Designs))]
  [Category("Unit")]
  public void AFileIsDetectedByItsSignature(string design)
    => Assert.That(FormatRegistry.DetectFromBytes(EmbroideryFixtures.Bytes(design + ".pec")), Is.EqualTo(ImageFormat.Pec));

  [TestCaseSource(typeof(EmbroideryFixtures), nameof(EmbroideryFixtures.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => PecReader.FromBytes(foreign));
      Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(ImageFormat.Pec));
      Assert.That(PecFile.ReadImageInfo(foreign), Is.Null);
    });
  }

  [TestCase(100)]
  [TestCase(520)]
  [Category("Unit")]
  public void AFileCutInsideTheHeaderIsRefused(int length)
    => Assert.Throws<InvalidDataException>(() => PecReader.FromBytes(EmbroideryFixtures.Bytes("plain.pec").AsSpan(0, length).ToArray()));

  [Test]
  [Category("Unit")]
  public void AStitchBlockWithoutItsEndIsRefused() {
    var bytes = EmbroideryFixtures.Bytes("plain.pec");
    var stitchStart = 8 + 512 + 16;
    var end = Array.IndexOf(bytes, (byte)0xFF, stitchStart);
    bytes[end] = 0x01;
    bytes[end + 1] = 0x01;
    Assert.Throws<InvalidDataException>(() => PecReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void AStitchBlockLongerThanTheFileIsRefused() {
    var bytes = EmbroideryFixtures.Bytes("plain.pec");
    bytes[8 + 512 + 4] = 0x7F;
    Assert.Throws<InvalidDataException>(() => PecReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void AFullyTransparentPictureIsRefused()
    => Assert.Throws<ArgumentException>(() => PecFile.FromRawImage(new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[16] }));

  // ============================================================================================
  // Real files
  // ============================================================================================

  [Test]
  [Category("Integration")]
  public void TheSampleCorpus() {
    var files = EmbroideryOracle.Corpus().GetFiles("*.pec", SearchOption.AllDirectories);
    if (files.Length == 0)
      Assert.Ignore("no .pec files in EMBROIDERY_CORPUS");

    foreach (var path in files) {
      var file = PecReader.FromFile(path);
      Assert.That(_Lines(file), Is.EqualTo(EmbroideryOracle.Read(path.FullName)), path.Name);
      Assert.That(PecFile.ToRawImage(file).Width, Is.GreaterThan(0));
      // Real files often carry only the design icon.
      Assert.That(file.Icons, Has.Count.InRange(1, file.ColorIndices.Count + 1), path.Name);
      var again = PecReader.FromBytes(PecWriter.ToBytes(file));
      Assert.That(_Lines(again), Is.EqualTo(_Lines(file)), path.Name + " written again");
      Assert.That(again.Icons.Take(file.Icons.Count), Is.EqualTo(file.Icons), path.Name + " icons kept");
      Assert.That(again.Icons, Has.Count.EqualTo(file.ColorIndices.Count + 1), path.Name + " icons completed");
    }
  }
}
