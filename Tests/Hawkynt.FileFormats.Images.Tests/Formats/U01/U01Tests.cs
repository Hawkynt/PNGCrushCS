using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.MachineEmbroidery;
using FileFormat.MachineEmbroidery.Tests;
using Hawkynt.FileFormats.Images;

namespace FileFormat.U01.Tests;

/// <summary>Barudan U01 held to pyembroidery: real files, a file it wrote, and files this writer wrote.</summary>
/// <remarks>Fixtures\U01\PROVENANCE.txt says where every fixture came from.</remarks>
[TestFixture]
public sealed class U01Tests {

  private static readonly string[] _FixtureNames = ["Star", "generated", "random1-wilcom", "scene", "scene-me", "spiralbox"];

  private static string _FixtureDirectory => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "U01");

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(_FixtureDirectory, name));

  private static U01File _ReadBack(RawImage picture) => U01Reader.FromBytes(U01Writer.ToBytes(U01File.FromRawImage(picture)));

  // ============================================================================================
  // The reader against pyembroidery's reading of the same bytes
  // ============================================================================================

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void TheStitchListIsTheOnePyEmbroideryRead(string name) {
    var file = U01Reader.FromBytes(_Fixture(name + ".u01"));
    Assert.That(EmbroideryTestSupport.Lines(file.Stitches),
      Is.EqualTo(EmbroideryTestSupport.ExpectedStitches(Path.Combine(_FixtureDirectory, name + ".stitches.txt"))));
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void TheDrawnDesignIsTheOneThePyEmbroideryConvertedPesDraws(string name)
    => EmbroideryTestSupport.AssertDrawsAsThePes(U01File.ToRawImage(U01Reader.FromBytes(_Fixture(name + ".u01"))), _Fixture(name + ".pes"));

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithAFullDecode(string name) {
    var bytes = _Fixture(name + ".u01");
    var info = U01File.ReadImageInfo(bytes);
    var image = U01File.ToRawImage(U01Reader.FromBytes(bytes));
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.BitsPerPixel), Is.EqualTo((image.Width, image.Height, 24)));
  }

  [Test]
  [Category("Unit")]
  public void TheHeaderFieldsAreRead() {
    var file = U01Reader.FromBytes(_Fixture("generated.u01"));
    var stitches = file.Stitches.Where(static s => s.Command != EmbroideryCommand.End).ToList();
    Assert.Multiple(() => {
      Assert.That(file.StatedMinX, Is.EqualTo(stitches.Min(static s => s.X)));
      Assert.That(file.StatedMaxX, Is.EqualTo(stitches.Max(static s => s.X)));
      Assert.That(file.StatedMinY, Is.EqualTo(-stitches.Max(static s => s.Y)));
      Assert.That(file.StatedMaxY, Is.EqualTo(-stitches.Min(static s => s.Y)));
      Assert.That(((double)file.StatedEndX, (double)-file.StatedEndY), Is.EqualTo((file.Stitches[^1].X, file.Stitches[^1].Y)));
    });
  }

  // ============================================================================================
  // The writer
  // ============================================================================================

  private static IEnumerable<TestCaseData> _WriterPictures() {
    yield return new TestCaseData(EmbroideryTestSupport.Blocks(1, 1, 1)).SetArgDisplayNames("1x1");
    yield return new TestCaseData(EmbroideryTestSupport.Blocks(7, 3, 4)).SetArgDisplayNames("7x3, four colours");
    yield return new TestCaseData(EmbroideryTestSupport.Blocks(300, 9, 15)).SetArgDisplayNames("300x9, fifteen needles, runs longer than a record");
    yield return new TestCaseData(EmbroideryTestSupport.Gradient(64, 48)).SetArgDisplayNames("64x48 gradient");
    yield return new TestCaseData(EmbroideryTestSupport.TransparentEdges()).SetArgDisplayNames("transparent edges");
  }

  [TestCaseSource(nameof(_WriterPictures))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsWhatTheWriterWroteAsTheReaderDoes(RawImage picture) {
    var bytes = U01Writer.ToBytes(U01File.FromRawImage(picture));
    var ours = EmbroideryTestSupport.Lines(U01Reader.FromBytes(bytes).Stitches);
    Assert.That(ours, Is.EqualTo(EmbroideryTestSupport.WithScratchFile("written.u01", bytes, EmbroideryTestSupport.PyEmbroideryRead)));
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheFixturesAsTheReaderDoes(string name) {
    var path = Path.Combine(_FixtureDirectory, name + ".u01");
    Assert.That(EmbroideryTestSupport.Lines(U01Reader.FromBytes(File.ReadAllBytes(path)).Stitches), Is.EqualTo(EmbroideryTestSupport.PyEmbroideryRead(path)));
  }

  [TestCaseSource(nameof(_WriterPictures))]
  [Category("Unit")]
  public void RoundTrip_TheShapesAndTheSplitIntoNeedlesSurvive(RawImage picture) {
    var file = _ReadBack(picture);
    var map = EmbroideryTestSupport.AssertSameShapes(picture, U01File.ToRawImage(file));
    var needles = file.Stitches.Count(static s => s.Command == EmbroideryCommand.NeedleSet);
    Assert.That(needles, Is.LessThanOrEqualTo(U01File.MaximumNeedle));
    if (map.Count <= U01File.MaximumNeedle)
      Assert.That(map.Values.Distinct().Count(), Is.EqualTo(map.Count), "each colour on its own needle");
  }

  [TestCaseSource(nameof(_WriterPictures))]
  [Category("Unit")]
  public void EveryRecordTheWriterEmitsCarriesBit7AndTheFileEnds(RawImage picture) {
    var bytes = U01Writer.ToBytes(U01File.FromRawImage(picture));
    Assert.That((bytes.Length - U01File.HeaderSize) % 3, Is.Zero);
    for (var at = U01File.HeaderSize; at < bytes.Length; at += 3)
      Assert.That(bytes[at] & 0x80, Is.EqualTo(0x80), $"record at {at}");
    Assert.That(bytes[^3] & 0x1F, Is.EqualTo(0x18), "the end record");
    Assert.That(BitConverter.ToInt32(bytes, 0x8C), Is.EqualTo((bytes.Length - U01File.HeaderSize) / 3 + 1));
  }

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void AFixtureWrittenAgainReadsAsTheSameDesign(string name) {
    var file = U01Reader.FromBytes(_Fixture(name + ".u01"));
    var again = U01Reader.FromBytes(U01Writer.ToBytes(file));
    Assert.That(U01File.ToRawImage(again).PixelData, Is.EqualTo(U01File.ToRawImage(file).PixelData));
    Assert.That(again.Stitches.Where(static s => s.Command is not (EmbroideryCommand.Jump or EmbroideryCommand.Stitch)),
      Is.EqualTo(file.Stitches.Where(static s => s.Command is not (EmbroideryCommand.Jump or EmbroideryCommand.Stitch))));
  }

  [Test]
  [Category("Unit")]
  public void EveryCommandComesBackWhereItWasPut() {
    var design = new U01File {
      Stitches = [
        new(0, 0, EmbroideryCommand.NeedleSet, 3),
        new(10, 5, EmbroideryCommand.Stitch),
        new(10, 5, EmbroideryCommand.Slow),
        new(10, 5, EmbroideryCommand.Stitch),
        new(400, -300, EmbroideryCommand.Stitch),
        new(400, -300, EmbroideryCommand.Fast),
        new(400, -300, EmbroideryCommand.Trim),
        new(-500, 20, EmbroideryCommand.Stop),
        new(-500, 20, EmbroideryCommand.ColorChange),
        new(-490, 20, EmbroideryCommand.Stitch),
        new(-490, 20, EmbroideryCommand.NeedleSet, 15),
        new(-480, 30, EmbroideryCommand.Stitch),
        new(-480, 30, EmbroideryCommand.End),
      ],
    };
    var again = U01Reader.FromBytes(U01Writer.ToBytes(design));
    var commands = again.Stitches.Where(static s => s.Command is not (EmbroideryCommand.Stitch or EmbroideryCommand.Jump)).ToList();
    Assert.That(commands, Is.EqualTo(new EmbroideryStitch[] {
      new(0, 0, EmbroideryCommand.NeedleSet, 3),
      new(10, 5, EmbroideryCommand.Slow),
      new(400, -300, EmbroideryCommand.Fast),
      new(400, -300, EmbroideryCommand.Trim),
      new(-500, 20, EmbroideryCommand.Stop),
      new(-500, 20, EmbroideryCommand.NeedleSet, 4),
      new(-490, 20, EmbroideryCommand.NeedleSet, 15),
      new(-480, 30, EmbroideryCommand.End),
    }));
    var sewn = again.Stitches.Where(static s => s.Command == EmbroideryCommand.Stitch).Select(static s => (s.X, s.Y)).ToList();
    Assert.That(sewn, Is.SupersetOf(new[] { (10.0, 5.0), (400.0, -300.0), (-490.0, 20.0), (-480.0, 30.0) }));
    Assert.That(sewn.Count(static p => p == (10, 5)), Is.EqualTo(2), "the zero-length stitch after the speed change");
  }

  [Test]
  [Category("Unit")]
  public void ANeedleBeyondFifteenIsRefused() {
    var design = new U01File { Stitches = [new(0, 0, EmbroideryCommand.NeedleSet, 16), new(1, 0, EmbroideryCommand.Stitch)] };
    Assert.Throws<ArgumentException>(() => U01Writer.ToBytes(design));
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_ThroughTheRegistry() {
    var source = EmbroideryTestSupport.Blocks(23, 11, 5);
    var entry = FormatRegistry.GetEntry(ImageFormat.U01);
    Assert.That(entry, Is.Not.Null);
    Assert.That(FormatRegistry.SupportedWriteFormats.Select(static e => e.Format), Does.Contain(ImageFormat.U01));

    var bytes = entry!.ConvertFromRawImage!(source);
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.U01));
    EmbroideryTestSupport.AssertSameShapes(source, entry.LoadRawImageFromBytes(bytes)!);
  }

  [Test]
  [Category("Unit")]
  public void AFullyTransparentPictureIsRefused()
    => Assert.Throws<ArgumentException>(() => U01File.FromRawImage(new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[16] }));

  // ============================================================================================
  // Detection and refusal
  // ============================================================================================

  [TestCaseSource(nameof(_FixtureNames))]
  [Category("Unit")]
  public void AFileIsDetectedByItsFiller(string name) {
    var bytes = _Fixture(name + ".u01");
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.U01));
      Assert.That(FormatRegistry.DetectFromBytes(bytes.AsSpan(0, 64)), Is.EqualTo(ImageFormat.U01), "from the 64-byte prefix");
    });
  }

  [TestCaseSource(typeof(EmbroideryTestSupport), nameof(EmbroideryTestSupport.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => U01Reader.FromBytes(foreign));
      Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(ImageFormat.U01));
      Assert.That(U01File.ReadImageInfo(foreign), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void AFileCutInsideTheHeaderIsRefused() {
    var error = Assert.Throws<InvalidDataException>(() => U01Reader.FromBytes(_Fixture("scene.u01").AsSpan(0, 200).ToArray()));
    Assert.That(error!.Message, Does.Contain("header"));
  }

  [TestCase(3)]
  [TestCase(4)]
  [Category("Unit")]
  public void AFileCutBeforeItsEndRecordIsRefusedAsTruncated(int bytesCut) {
    var bytes = U01Writer.ToBytes(U01File.FromRawImage(EmbroideryTestSupport.Blocks(7, 3, 4)));
    var error = Assert.Throws<InvalidDataException>(() => U01Reader.FromBytes(bytes.AsSpan(0, bytes.Length - bytesCut).ToArray()));
    Assert.That(error!.Message, Does.Contain("truncated"));
  }

  [Test]
  [Category("Unit")]
  public void AHeaderWithNoStitchesAfterItIsRefused() {
    var bytes = _Fixture("scene.u01").AsSpan(0, U01File.HeaderSize).ToArray().Concat(new byte[] { 0xF8, 0, 0 }).ToArray();
    var error = Assert.Throws<InvalidDataException>(() => U01Reader.FromBytes(bytes));
    Assert.That(error!.Message, Does.Contain("no stitches"));
  }

  [Test]
  [Category("Unit")]
  public void ADesignTooLargeToDrawIsRefusedBeforeAnythingIsAllocated() {
    var records = new List<byte>(_Fixture("scene.u01").AsSpan(0, U01File.HeaderSize).ToArray());
    for (var i = 0; i < 200; ++i)
      records.AddRange([0x81, 0, 127]); // jump right
    for (var i = 0; i < 200; ++i)
      records.AddRange([0xC1, 127, 0]); // jump down
    records.AddRange([0x80, 0, 1]);
    records.AddRange([0xF8, 0, 0]);
    var file = U01Reader.FromBytes(records.ToArray());
    var error = Assert.Throws<ArgumentException>(() => U01File.ToRawImage(file));
    Assert.That(error!.Message, Does.Contain("more than"));
  }

  // ============================================================================================
  // An external corpus
  // ============================================================================================

  /// <summary>Reads every U01 under the directory <c>EMBROIDERY_CORPUS</c> names and compares it with pyembroidery.</summary>
  [Test]
  [Explicit("Needs EMBROIDERY_CORPUS pointing at a directory of embroidery files.")]
  [Category("Integration")]
  public void TheSampleCorpus() {
    var directory = Environment.GetEnvironmentVariable("EMBROIDERY_CORPUS");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("EMBROIDERY_CORPUS is not set to an existing directory.");

    var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
      .Where(static f => Path.GetExtension(f).ToLowerInvariant() is ".u01" or ".u00" or ".u02").ToList();
    if (files.Count == 0)
      Assert.Ignore("no U01 files in the corpus");

    foreach (var path in files) {
      var file = U01Reader.FromBytes(File.ReadAllBytes(path));
      Assert.That(EmbroideryTestSupport.Lines(file.Stitches), Is.EqualTo(EmbroideryTestSupport.PyEmbroideryRead(path).Where(static l => !l.StartsWith("THREAD", StringComparison.Ordinal))), path);
    }
  }
}
