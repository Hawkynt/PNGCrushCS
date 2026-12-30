using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Dst;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests.DstModelStitch;

namespace FileFormat.PfaffPcs.Tests;

/// <summary>
/// Pfaff PCS (and its PCD and PCQ names) and the Macintosh PCM, held to pyembroidery's reading of
/// the EmbroidePy samples. pyembroidery scales the file's sixths of a millimetre by 5/3 into tenths;
/// the reader keeps the file's own unit, so the comparison applies the same scale.
/// </summary>
[TestFixture]
public sealed class PfaffPcsTests {

  private const string _Folder = "PfaffPcs";
  private const double _Scale = 5.0 / 3.0;
  private static readonly string[] _PcsSamples = ["random1-wilcom.PCS", "random1-me.pcs", "random1-premier.pcs", "spiralbox-wilcom-b.PCD", "spiralbox-wilcom-a.PCQ"];
  private static readonly string[] _PcmSamples = ["random1-me.pcm", "scene-wilcom.PCM"];

  private static PfaffPcsFile _Pcs(string name) => PfaffPcsReader.FromBytes(DstModelFixtures.Bytes(_Folder, name));
  private static PfaffPcmFile _Pcm(string name) => PfaffPcmReader.FromBytes(DstModelFixtures.Bytes(_Folder, name));

  [TestCaseSource(nameof(_PcsSamples))]
  [Category("Unit")]
  public void Pcs_TheStitchListIsTheOnePyEmbroideryRead(string name)
    => Assert.That(DstModelFixtures.Lines(_Pcs(name).Stitches, _Scale), Is.EqualTo(DstModelFixtures.StitchLines(_Folder, name)));

  [TestCaseSource(nameof(_PcsSamples))]
  [Category("Unit")]
  public void Pcs_ThePaletteIsTheThreadListPyEmbroideryRead(string name)
    => Assert.That(_Pcs(name).Palette.Select(static c => $"#{c:x6}"), Is.EqualTo(DstModelFixtures.ThreadLines(_Folder, name).Select(static l => l.Split(',')[0])));

  [TestCaseSource(nameof(_PcmSamples))]
  [Category("Unit")]
  public void Pcm_TheStitchListIsTheOnePyEmbroideryRead(string name)
    => Assert.That(DstModelFixtures.Lines(_Pcm(name).Stitches, _Scale), Is.EqualTo(DstModelFixtures.StitchLines(_Folder, name)));

  [TestCaseSource(nameof(_PcmSamples))]
  [Category("Unit")]
  public void Pcm_TheColourIndicesNameTheThreadsPyEmbroideryRead(string name)
    => Assert.That(_Pcm(name).ColorIndices.Select(static i => $"#{PfaffPcmFile.Table[i]:x6}"), Is.EqualTo(DstModelFixtures.ThreadLines(_Folder, name).Select(static l => l.Split(',')[0])));

  [TestCaseSource(nameof(_PcsSamples))]
  [TestCaseSource(nameof(_PcmSamples))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheStitchesAsTheReaderDoes(string name) {
    var path = DstModelFixtures.PathOf(_Folder, name);
    var stitches = name.EndsWith("pcm", StringComparison.OrdinalIgnoreCase) ? _Pcm(name).Stitches : _Pcs(name).Stitches;
    var theirs = DstModelFixtures.PyEmbroideryRead(path).Where(static l => !l.StartsWith("THREAD ", StringComparison.Ordinal));
    Assert.That(theirs, Is.EqualTo(DstModelFixtures.Lines(stitches, _Scale)));
  }

  [TestCase("random1-wilcom.PCS")]
  [TestCase("random1-me.pcs")]
  [TestCase("spiralbox-wilcom-b.PCD")]
  [TestCase("spiralbox-wilcom-a.PCQ")]
  [Category("Unit")]
  public void Pcs_ASampleIsDetectedByContent(string name) {
    var bytes = DstModelFixtures.Bytes(_Folder, name);
    Assert.That(DstModelFixtures.Detect(bytes, name), Is.EqualTo(ImageFormat.PfaffPcs));
  }

  [TestCase("random1-me.pcm")]
  [TestCase("scene-wilcom.PCM")]
  [Category("Unit")]
  public void Pcm_ASampleIsDetectedByContent(string name)
    => Assert.That(DstModelFixtures.Detect(DstModelFixtures.Bytes(_Folder, name), name), Is.EqualTo(ImageFormat.PfaffPcm));

  private static IEnumerable<TestCaseData> _Pictures() {
    yield return new TestCaseData(DstModelFixtures.Blocks(1, 1, [0x123456])).SetArgDisplayNames("1x1");
    yield return new TestCaseData(DstModelFixtures.Blocks(7, 3, [0x102030, 0xA0B0C0, 0xFF8000])).SetArgDisplayNames("7x3");
    yield return new TestCaseData(DstModelFixtures.Blocks(64, 48, [0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0x00FFFF, 0xFF00FF])).SetArgDisplayNames("64x48");
    yield return new TestCaseData(DstModelFixtures.TransparentEdges(0x334455, 0xCC2211)).SetArgDisplayNames("transparent edges");
  }

  [TestCaseSource(nameof(_Pictures))]
  [Category("Unit")]
  public void Pcs_RoundTrip_IsLosslessInAnyColours(RawImage picture) {
    var written = PfaffPcsWriter.ToBytes(PfaffPcsFile.FromRawImage(picture));
    DstModelFixtures.AssertSamePicture(PfaffPcsFile.ToRawImage(PfaffPcsReader.FromBytes(written)), picture);
  }

  [Test]
  [Category("Unit")]
  public void Pcs_APictureInManyColoursIsFoldedIntoSixteen() {
    var file = PfaffPcsFile.FromRawImage(DstModelFixtures.Gradient(40, 30));
    var again = PfaffPcsReader.FromBytes(PfaffPcsWriter.ToBytes(file));
    Assert.That(again.Threads.Select(static t => t.Color).Distinct().Count(), Is.LessThanOrEqualTo(PfaffPcsFile.ColorSlots));
  }

  [TestCaseSource(nameof(_Pictures))]
  [Category("Unit")]
  public void Pcm_RoundTrip_IsLosslessInTableColours(RawImage picture) {
    var file = PfaffPcmFile.FromRawImage(picture);
    var again = PfaffPcmReader.FromBytes(PfaffPcmWriter.ToBytes(file));
    Assert.Multiple(() => {
      // Read back, the opening colour change the writer adds is an entry of its own, with its thread.
      Assert.That(DstModelFixtures.Lines(again.Stitches), Is.EqualTo(DstModelFixtures.Lines(file.Stitches).Prepend("0,0,COLOR_CHANGE")));
      Assert.That(again.Threads.Skip(1).Select(static t => t.Color), Is.EqualTo(file.Threads.Select(static t => t.Color)));
      Assert.That(file.Threads.Select(static t => t.Color), Is.SubsetOf(PfaffPcmFile.Table));
    });
  }

  [TestCaseSource(nameof(_PcsSamples))]
  [Category("Unit")]
  public void Pcs_RewritingASampleKeepsItsDesign(string name) {
    var file = _Pcs(name);
    var again = PfaffPcsReader.FromBytes(PfaffPcsWriter.ToBytes(file));
    Assert.Multiple(() => {
      Assert.That(DstModelFixtures.Lines(again.Stitches), Is.EqualTo(DstModelFixtures.Lines(file.Stitches)));
      Assert.That(again.Threads.Select(static t => t.Color), Is.EqualTo(file.Threads.Select(static t => t.Color)));
    });
  }

  [TestCaseSource(nameof(_Pictures))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsWhatTheWritersWroteAsTheReadersDo(RawImage picture) {
    var pcs = PfaffPcsWriter.ToBytes(PfaffPcsFile.FromRawImage(picture));
    var pcm = PfaffPcmWriter.ToBytes(PfaffPcmFile.FromRawImage(picture));
    // Asked outside the assertion block: where pyembroidery is missing the test is ignored, and
    // NUnit refuses Assert.Ignore inside Assert.Multiple.
    var pcsRead = DstModelFixtures.PyEmbroideryReadBytes(pcs, "written.pcs").Where(static l => !l.StartsWith("THREAD ", StringComparison.Ordinal)).ToList();
    var pcmRead = DstModelFixtures.PyEmbroideryReadBytes(pcm, "written.pcm").Where(static l => !l.StartsWith("THREAD ", StringComparison.Ordinal)).ToList();
    Assert.Multiple(() => {
      Assert.That(pcsRead, Is.EqualTo(DstModelFixtures.Lines(PfaffPcsReader.FromBytes(pcs).Stitches, _Scale)));
      Assert.That(pcmRead, Is.EqualTo(DstModelFixtures.Lines(PfaffPcmReader.FromBytes(pcm).Stitches, _Scale)));
    });
  }

  [TestCaseSource(typeof(DstModelFixtures), nameof(DstModelFixtures.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => PfaffPcsReader.FromBytes(foreign));
      Assert.Throws<InvalidDataException>(() => PfaffPcmReader.FromBytes(foreign));
      Assert.That(DstModelFixtures.Detect(foreign, "x.pcs"), Is.Not.EqualTo(ImageFormat.PfaffPcs));
      Assert.That(DstModelFixtures.Detect(foreign, "x.pcm"), Is.Not.EqualTo(ImageFormat.PfaffPcm));
    });
  }

  [Test]
  [Category("Unit")]
  public void AFileCutInsideItsColourTableIsRefused() {
    var bytes = DstModelFixtures.Bytes(_Folder, "random1-wilcom.PCS");
    Assert.Throws<InvalidDataException>(() => PfaffPcsReader.FromBytes(bytes[..30]));
  }

  /// <summary>pyembroidery stops at a record cut short and keeps what it read; so does the reader.</summary>
  [Test]
  [Category("Unit")]
  public void ARecordCutShortEndsTheStitches() {
    var bytes = DstModelFixtures.Bytes(_Folder, "random1-wilcom.PCS");
    var whole = PfaffPcsReader.FromBytes(bytes).Stitches;
    const int recordsAt = 4 + 16 * 4 + 2;
    var cut = PfaffPcsReader.FromBytes(bytes[..(recordsAt + 10 * 9 + 4)]).Stitches;
    Assert.That(DstModelFixtures.Lines(cut.Take(10)), Is.EqualTo(DstModelFixtures.Lines(whole.Take(10))));
    Assert.That(cut.Select(static s => s.Command), Is.EqualTo(whole.Take(10).Select(static s => s.Command).Append(DstCommand.End)));
  }

  [Test]
  [Category("Unit")]
  public void MoreThanSixteenDistinctColoursAreRefused() {
    var stitches = new List<DstStitch> { new(0, 0, DstCommand.Stitch) };
    var threads = new List<DstThread> { new(0) };
    for (var i = 1; i <= 16; ++i) {
      stitches.Add(new(i, 0, DstCommand.ColorChange));
      stitches.Add(new(i, 1, DstCommand.Stitch));
      threads.Add(new(i * 0x010101));
    }

    Assert.Throws<ArgumentException>(() => PfaffPcsWriter.ToBytes(new PfaffPcsFile { Stitches = stitches, Threads = threads }));
  }

  /// <summary>
  /// A damaged coordinate must not make a small file draw a picture of hundreds of megabytes; a
  /// design of more than a metre each way is still drawn.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void ADesignSpreadTooFarToDrawIsRefused() {
    static byte[] Pcs(int side) => PfaffPcsWriter.ToBytes(new PfaffPcsFile { Stitches = [new(0, 0, DstCommand.Stitch), new(side, side, DstCommand.Stitch)], Threads = [new(0)] });
    static byte[] Pcm(int side) => PfaffPcmWriter.ToBytes(new PfaffPcmFile { Stitches = [new(0, 0, DstCommand.Stitch), new(side, side, DstCommand.Stitch)], Threads = [new(PfaffPcmFile.Table[0])] });
    Assert.Multiple(() => {
      Assert.That(PfaffPcsReader.FromBytes(Pcs(11000)).Stitches, Is.Not.Empty);
      Assert.That(PfaffPcmReader.FromBytes(Pcm(11000)).Stitches, Is.Not.Empty);
      Assert.Throws<InvalidDataException>(() => PfaffPcsReader.FromBytes(Pcs(13000)));
      Assert.Throws<InvalidDataException>(() => PfaffPcmReader.FromBytes(Pcm(13000)));
    });
  }
}
