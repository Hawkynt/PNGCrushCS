using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Phc;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests.DstModelStitch;

namespace FileFormat.Phb.Tests;

/// <summary>
/// Brother PHB and PHC, both carrying a PEC stitch block, held to pyembroidery: PHB on
/// Embroidermodder's Star.phb, PHC on a synthetic file (the one public PHC is broken).
/// </summary>
/// <remarks>
/// pyembroidery's Brother chart and the PES package's differ in a few colours (index 3 is
/// #008777 there, #308777 here); the thread is the chart entry either way, so threads are compared
/// by their chart index, the catalogue number.
/// </remarks>
[TestFixture]
public sealed class PhbTests {

  private static PhbFile _Phb() => PhbReader.FromBytes(DstModelFixtures.Bytes("Phb", "Star.phb"));
  private static PhcFile _Phc() => PhcReader.FromBytes(DstModelFixtures.Bytes("Phc", "synthetic.phc"));

  private static string[] _Catalogs(string folder, string name)
    => DstModelFixtures.ThreadLines(folder, name).Select(static l => l.Split(',')[2]).ToArray();

  [Test]
  [Category("Unit")]
  public void Phb_TheStitchListIsTheOnePyEmbroideryRead()
    => Assert.That(DstModelFixtures.Lines(_Phb().Stitches), Is.EqualTo(DstModelFixtures.StitchLines("Phb", "Star.phb")));

  [Test]
  [Category("Unit")]
  public void Phb_TheThreadsAreTheChartEntriesPyEmbroideryNamed()
    => Assert.That(_Phb().Threads.Select(static t => t.Catalog), Is.EqualTo(_Catalogs("Phb", "Star.phb")));

  [Test]
  [Category("Unit")]
  public void Phc_TheStitchListIsTheOnePyEmbroideryRead()
    => Assert.That(DstModelFixtures.Lines(_Phc().Stitches), Is.EqualTo(DstModelFixtures.StitchLines("Phc", "synthetic.phc")));

  [Test]
  [Category("Unit")]
  public void Phc_ADuplicateColourBecomesAStopAndLosesItsThread()
    => Assert.That(_Phc().Threads.Select(static t => t.Catalog), Is.EqualTo(_Catalogs("Phc", "synthetic.phc")));

  [TestCase("Phb", "Star.phb")]
  [TestCase("Phc", "synthetic.phc")]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheStitchesAsTheReaderDoes(string folder, string name) {
    var stitches = folder == "Phb" ? _Phb().Stitches : _Phc().Stitches;
    var theirs = DstModelFixtures.PyEmbroideryRead(DstModelFixtures.PathOf(folder, name)).Where(static l => !l.StartsWith("THREAD "));
    Assert.That(theirs, Is.EqualTo(DstModelFixtures.Lines(stitches)));
  }

  [Test]
  [Category("Unit")]
  public void Phb_IsDetectedByItsMagic()
    => Assert.That(DstModelFixtures.Detect(DstModelFixtures.Bytes("Phb", "Star.phb"), "Star.phb"), Is.EqualTo(ImageFormat.Phb));

  [Test]
  [Category("Unit")]
  public void Phc_IsDetectedByItsMagicThoughPhotoChromeSharesTheExtension()
    => Assert.That(DstModelFixtures.Detect(DstModelFixtures.Bytes("Phc", "synthetic.phc"), "synthetic.phc"), Is.EqualTo(ImageFormat.Phc));

  [Test]
  [Category("Unit")]
  public void Phb_DecodesToAPicture()
    => Assert.That(DstModelFixtures.Marked(PhbFile.ToRawImage(_Phb())).Count(static m => m), Is.GreaterThan(0));

  [TestCaseSource(typeof(DstModelFixtures), nameof(DstModelFixtures.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => PhbReader.FromBytes(foreign));
      Assert.Throws<InvalidDataException>(() => PhcReader.FromBytes(foreign));
      Assert.That(DstModelFixtures.Detect(foreign, "x.phb"), Is.Not.EqualTo(ImageFormat.Phb));
      Assert.That(DstModelFixtures.Detect(foreign, "x.phc"), Is.Not.EqualTo(ImageFormat.Phc));
    });
  }

  [Test]
  [Category("Unit")]
  public void Phb_ASectionChainLeadingPastTheEndIsRefused() {
    var bytes = DstModelFixtures.Bytes("Phb", "Star.phb");
    System.BitConverter.GetBytes(0x7FFF0000).CopyTo(bytes, 0x54);
    Assert.Throws<InvalidDataException>(() => PhbReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void Phc_StitchesCutShortEndWhereTheDataDoes() {
    var whole = _Phc().Stitches;
    var cut = PhcReader.FromBytes(DstModelFixtures.Bytes("Phc", "synthetic.phc")[..^4]).Stitches;
    Assert.That(DstModelFixtures.Lines(cut)[..^1], Is.EqualTo(DstModelFixtures.Lines(whole)[..(cut.Count - 1)]));
  }

  [Test]
  [Category("Unit")]
  public void Phc_AnOffsetLeadingPastTheEndIsRefused() {
    var bytes = DstModelFixtures.Bytes("Phc", "synthetic.phc");
    bytes[0x30] = 0xFF;
    bytes[0x31] = 0xFF;
    Assert.Throws<InvalidDataException>(() => PhcReader.FromBytes(bytes));
  }
}
