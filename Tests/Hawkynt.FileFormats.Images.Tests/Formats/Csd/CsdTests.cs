using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests.Embroidery;

namespace FileFormat.Csd.Tests;

/// <summary>
/// Singer/Husqvarna CSD held to libembroidery's reading of the EmbroidePy samples (pyembroidery has
/// no CSD reader), and to pyembroidery's reading of the HUS Wilcom exported from the same design.
/// </summary>
[TestFixture]
public sealed class CsdTests {

  private const string _Folder = "Csd";
  private static readonly string[] _Samples = ["random1-wilcom.CSD", "scene-wilcom.CSD", "spiralbox-wilcom-b.CSD"];

  private static CsdFile _Read(string name) => CsdReader.FromBytes(EmbroideryFixtures.Bytes(_Folder, name));

  /// <summary>
  /// libembroidery writes a move without sewing as TRIM where this, as for HUS, writes it JUMP, and
  /// it marks a colour change as COLOR; generate.py maps both, so only the stitch model differs.
  /// </summary>
  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void TheStitchListIsTheOneLibEmbroideryRead(string name)
    => Assert.That(EmbroideryFixtures.Lines(_Read(name).Stitches), Is.EqualTo(EmbroideryFixtures.StitchLines(_Folder, name)));

  /// <summary>
  /// The CSD repeats the stitch at every colour change, which HUS does not: with those repeats
  /// left out, the CSD is pyembroidery's reading of the HUS, but for the HUS's closing stitch.
  /// </summary>
  [TestCase("random1-wilcom.CSD", "random1-wilcom.HUS")]
  [TestCase("scene-wilcom.CSD", "scene-wilcom.HUS")]
  [Category("Unit")]
  public void TheDesignIsTheHusOfTheSameDesign(string csd, string hus) {
    var stitches = _Read(csd).Stitches;
    var lines = EmbroideryFixtures.Lines(stitches.Where((s, i) => !(i > 0 && stitches[i - 1].Command == FileFormat.Dst.DstCommand.ColorChange && s == stitches[i - 1] with { Command = s.Command })));
    var expected = EmbroideryFixtures.StitchLines("Hus", hus);
    Assert.That(lines.Where(static l => !l.EndsWith(",END")), Is.EqualTo(expected.Where(static l => !l.EndsWith(",END")).Take(lines.Count - 1)));
  }

  [Test]
  [Category("Unit")]
  public void ThePaletteAndOrderGiveTheThreads() {
    var file = _Read("scene-wilcom.CSD");
    Assert.Multiple(() => {
      Assert.That(file.Palette.Take(3), Is.EqualTo(new[] { 0x095BA6, 0x4E2990, 0xF64A8A }));
      Assert.That(file.ColorOrder, Is.EqualTo(Enumerable.Range(0, 14).Select(static i => (byte)i)));
      Assert.That(file.Threads.Take(3).Select(static t => t.Color), Is.EqualTo(file.Palette.Take(3)));
    });
  }

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void ASampleIsDetectedByItsMagic(string name)
    => Assert.That(FormatRegistry.DetectFromBytes(EmbroideryFixtures.Bytes(_Folder, name)), Is.EqualTo(ImageFormat.Csd));

  [TestCaseSource(typeof(EmbroideryFixtures), nameof(EmbroideryFixtures.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Throws<InvalidDataException>(() => CsdReader.FromBytes(foreign));
    Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(ImageFormat.Csd));
  }

  [Test]
  [Category("Unit")]
  public void AFileCutInsideItsHeaderIsRefused()
    => Assert.Throws<InvalidDataException>(() => CsdReader.FromBytes(EmbroideryFixtures.Bytes(_Folder, "scene-wilcom.CSD")[..40]));
}
