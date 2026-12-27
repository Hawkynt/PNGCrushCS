using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Dst;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests.Embroidery;

namespace FileFormat.BrotherPmv.Tests;

/// <summary>
/// Brother PMV stitch patterns held to pyembroidery: its reading of random1.pmv, and, where it is
/// installed, its reading of what the writer here writes. pyembroidery scales the file's quarter
/// millimetres by 2.5 into tenths; the reader keeps the file's own unit.
/// </summary>
[TestFixture]
public sealed class BrotherPmvTests {

  private const string _Folder = "BrotherPmv";
  private const double _Scale = 2.5;

  private static BrotherPmvFile _Read(string name) => BrotherPmvReader.FromBytes(EmbroideryFixtures.Bytes(_Folder, name));

  [Test]
  [Category("Unit")]
  public void TheStitchListIsTheOnePyEmbroideryRead()
    => Assert.That(EmbroideryFixtures.Lines(_Read("random1.pmv").Stitches, _Scale), Is.EqualTo(EmbroideryFixtures.StitchLines(_Folder, "random1.pmv")));

  [Test]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheSampleAsTheReaderDoes()
    => Assert.That(EmbroideryFixtures.PyEmbroideryRead(EmbroideryFixtures.PathOf(_Folder, "random1.pmv")),
      Is.EqualTo(EmbroideryFixtures.Lines(_Read("random1.pmv").Stitches, _Scale)));

  [Test]
  [Category("Unit")]
  public void TheSamplesStepsBeyondSixBitsAreRefusedNotWrappedByTheWriter()
    => Assert.Throws<ArgumentException>(() => BrotherPmvWriter.ToBytes(_Read("random1.pmv")));

  private static BrotherPmvFile _Zigzag(int points, int width)
    => new() { Stitches = Enumerable.Range(0, points).Select(i => new DstStitch(i * 3, i % 2 == 0 ? 0 : -width, DstCommand.Stitch)).ToArray() };

  [TestCase(1, 0)]
  [TestCase(2, 16)]
  [TestCase(100, 15)]
  [TestCase(3, -15)]
  [Category("Unit")]
  public void APatternIsWrittenAndReadBack(int points, int width) {
    var file = _Zigzag(points, width);
    var again = BrotherPmvReader.FromBytes(BrotherPmvWriter.ToBytes(file));
    Assert.That(EmbroideryFixtures.Lines(again.Stitches.Where(static s => s.Command != DstCommand.End)), Is.EqualTo(EmbroideryFixtures.Lines(file.Stitches)));
  }

  [TestCase(2, 16)]
  [TestCase(100, 15)]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsWhatTheWriterWroteAsTheReaderDoes(int points, int width) {
    var written = BrotherPmvWriter.ToBytes(_Zigzag(points, width));
    Assert.That(EmbroideryFixtures.PyEmbroideryReadBytes(written, "written.pmv"),
      Is.EqualTo(EmbroideryFixtures.Lines(BrotherPmvReader.FromBytes(written).Stitches, _Scale)));
  }

  [Test]
  [Category("Unit")]
  public void TooManyPointsAreRefused()
    => Assert.Throws<ArgumentException>(() => BrotherPmvWriter.ToBytes(_Zigzag(101, 4)));

  [Test]
  [Category("Unit")]
  public void AStepOfThirtyTwoBothWaysIsTheEdgeOfTheRange() {
    var forward = new BrotherPmvFile { Stitches = [new(0, 0, DstCommand.Stitch), new(32, 0, DstCommand.Stitch), new(1, 0, DstCommand.Stitch)] };
    var again = BrotherPmvReader.FromBytes(BrotherPmvWriter.ToBytes(forward));
    Assert.Multiple(() => {
      Assert.That(again.Stitches.Take(3).Select(static s => s.X), Is.EqualTo(new[] { 0, 32, 1 }));
      Assert.Throws<ArgumentException>(() => BrotherPmvWriter.ToBytes(new BrotherPmvFile { Stitches = [new(0, 0, DstCommand.Stitch), new(-32, 0, DstCommand.Stitch)] }));
    });
  }

  [Test]
  [Category("Unit")]
  public void AnOffsetTheFiveBitsCannotHoldIsRefused()
    => Assert.Throws<ArgumentException>(() => BrotherPmvWriter.ToBytes(_Zigzag(3, 17)));

  [Test]
  [Category("Unit")]
  public void AJumpIsRefused()
    => Assert.Throws<ArgumentException>(() => BrotherPmvWriter.ToBytes(new BrotherPmvFile { Stitches = [new(0, 0, DstCommand.Stitch), new(5, 0, DstCommand.Jump)] }));

  [Test]
  [Category("Unit")]
  public void TheSampleIsDetectedByItsMagic()
    => Assert.That(EmbroideryFixtures.Detect(EmbroideryFixtures.Bytes(_Folder, "random1.pmv"), "random1.pmv"), Is.EqualTo(ImageFormat.BrotherPmv));

  [Test]
  [Category("Unit")]
  public void PointsRunningPastTheEndAreRefused() {
    var bytes = EmbroideryFixtures.Bytes(_Folder, "random1.pmv");
    Assert.Throws<InvalidDataException>(() => BrotherPmvReader.FromBytes(bytes[..0x80]));
  }

  [TestCaseSource(typeof(EmbroideryFixtures), nameof(EmbroideryFixtures.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Throws<InvalidDataException>(() => BrotherPmvReader.FromBytes(foreign));
    Assert.That(EmbroideryFixtures.Detect(foreign, "x.pmv"), Is.Not.EqualTo(ImageFormat.BrotherPmv));
  }
}
