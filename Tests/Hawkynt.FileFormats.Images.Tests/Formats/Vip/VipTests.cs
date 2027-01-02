using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Dst;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests.DstModelStitch;

namespace FileFormat.Vip.Tests;

/// <summary>
/// Husqvarna Viking / Pfaff VIP. No tool reads VIP that can serve as an oracle — pyembroidery has
/// no reader and libembroidery's crashes on every sample — so the VIP samples are held to the HUS
/// and PCS files the same program exported from the same design, which pyembroidery does read.
/// </summary>
[TestFixture]
public sealed class VipTests {

  private const string _Folder = "Vip";

  private static VipFile _Read(string name) => VipReader.FromBytes(DstModelFixtures.Bytes(_Folder, name));

  /// <summary>Embroidermodder's and Premier's VIP and HUS of a design hold the same records.</summary>
  [TestCase("random1-me.vip", "random1-me.hus")]
  [TestCase("random1-premier.vip", "random1-premier.hus")]
  [TestCase("spiralbox-me.vip", "spiralbox-me.hus")]
  [Category("Unit")]
  public void TheStitchListIsPyEmbroiderysReadingOfTheHusOfTheSameDesign(string vip, string hus)
    => Assert.That(DstModelFixtures.Lines(_Read(vip).Stitches), Is.EqualTo(DstModelFixtures.StitchLines("Hus", hus)));

  /// <summary>
  /// Wilcom's VIP is one record shorter than its HUS of the same design: every entry agrees but the
  /// last stitch, whose move the VIP carries on its end record instead. The reader reads the bytes;
  /// it does not repair the export.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void WilcomsExportAgreesWithItsHusButForTheLastStitch() {
    var ours = DstModelFixtures.Lines(_Read("random1-wilcom.VIP").Stitches);
    var hus = DstModelFixtures.StitchLines("Hus", "random1-wilcom.HUS");
    Assert.That(ours.Count, Is.EqualTo(hus.Count - 1));
    Assert.That(ours[..^1], Is.EqualTo(hus[..^2]));
  }

  /// <summary>The descrambled colours are the colour table of the PCS the same program wrote.</summary>
  [TestCase("random1-me.vip", "random1-me.pcs")]
  [TestCase("random1-wilcom.VIP", "random1-wilcom.PCS")]
  [Category("Unit")]
  public void TheColoursAreThePcsColourTableOfTheSameDesign(string vip, string pcs) {
    var threads = _Read(vip).Threads.Select(static t => $"#{t.Color:x6}").ToList();
    var table = DstModelFixtures.ThreadLines("PfaffPcs", pcs).Select(static l => l.Split(',')[0]).ToList();
    Assert.That(threads, Is.EqualTo(table.Take(threads.Count)));
  }

  [TestCase("random1-wilcom.VIP", "random1-wilcom")]
  [TestCase("random1-premier.vip", "Settings:")]
  [TestCase("random1-me.vip", "")]
  [Category("Unit")]
  public void TheNameInTheThreadBlockIsRead(string name, string expected)
    => Assert.That(_Read(name).Name, Is.EqualTo(expected));

  [TestCase("random1-me.vip")]
  [TestCase("random1-wilcom.VIP")]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithAFullDecode(string name) {
    var bytes = DstModelFixtures.Bytes(_Folder, name);
    var info = VipFile.ReadImageInfo(bytes)!.Value;
    var image = VipFile.ToRawImage(VipReader.FromBytes(bytes));
    Assert.That((info.Width, info.Height), Is.EqualTo((image.Width, image.Height)));
  }

  [TestCase("random1-me.vip")]
  [TestCase("random1-wilcom.VIP")]
  [Category("Unit")]
  public void ASampleIsDetectedByItsMagic(string name)
    => Assert.That(FormatRegistry.DetectFromBytes(DstModelFixtures.Bytes(_Folder, name)), Is.EqualTo(ImageFormat.Vip));

  private static IEnumerable<TestCaseData> _Pictures() {
    yield return new TestCaseData(DstModelFixtures.Blocks(1, 1, [0x123456])).SetArgDisplayNames("1x1");
    yield return new TestCaseData(DstModelFixtures.Blocks(7, 3, [0x102030, 0xA0B0C0, 0xFF8000])).SetArgDisplayNames("7x3");
    yield return new TestCaseData(DstModelFixtures.Blocks(301, 9, [0xFF0000, 0x00FF00])).SetArgDisplayNames("301x9");
    yield return new TestCaseData(DstModelFixtures.TransparentEdges(0x334455, 0xCC2211)).SetArgDisplayNames("transparent edges");
  }

  [TestCaseSource(nameof(_Pictures))]
  [Category("Unit")]
  public void RoundTrip_IsLosslessInAnyColours(RawImage picture) {
    var written = VipWriter.ToBytes(VipFile.FromRawImage(picture));
    DstModelFixtures.AssertSamePicture(VipFile.ToRawImage(VipReader.FromBytes(written)), picture);
  }

  [TestCase("random1-me.vip")]
  [TestCase("random1-premier.vip")]
  [TestCase("random1-wilcom.VIP")]
  [Category("Unit")]
  public void RewritingASampleKeepsEverythingButTheCompression(string name) {
    var bytes = DstModelFixtures.Bytes(_Folder, name);
    var file = VipReader.FromBytes(bytes);
    var rewritten = VipWriter.ToBytes(file);
    var again = VipReader.FromBytes(rewritten);
    var attributeOffset = BitConverter.ToInt32(bytes, 20);
    Assert.Multiple(() => {
      Assert.That(DstModelFixtures.Lines(again.Stitches), Is.EqualTo(DstModelFixtures.Lines(file.Stitches)));
      Assert.That(again.Threads, Is.EqualTo(file.Threads));
      Assert.That(again.Name, Is.EqualTo(file.Name));
      Assert.That(rewritten.AsSpan(0x2A, attributeOffset - 0x2A).ToArray(), Is.EqualTo(bytes.AsSpan(0x2A, attributeOffset - 0x2A).ToArray()),
        "the colours, scrambled, and the thread block come out byte for byte");
    });
  }

  [Test]
  [Category("Unit")]
  public void MoreThreadsThanTheScramblingKeyCoversAreRefused() {
    var file = new VipFile {
      Stitches = [new(0, 0, DstCommand.Stitch), new(1, 0, DstCommand.Stitch)],
      Threads = Enumerable.Range(0, 101).Select(static i => new DstThread(i)).ToArray(),
    };
    Assert.Throws<ArgumentException>(() => VipWriter.ToBytes(file));
  }

  [TestCaseSource(typeof(DstModelFixtures), nameof(DstModelFixtures.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => VipReader.FromBytes(foreign));
      Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(ImageFormat.Vip));
      Assert.That(VipFile.ReadImageInfo(foreign), Is.Null);
    });
  }

  /// <summary>The second count times four is 12 in 32 bits, which the key would seem to cover.</summary>
  [TestCase(500)]
  [TestCase(0x40000003)]
  [Category("Unit")]
  public void AColourCountBeyondTheKeyIsRefused(int colours) {
    var bytes = DstModelFixtures.Bytes(_Folder, "random1-me.vip");
    BitConverter.GetBytes(colours).CopyTo(bytes, 8);
    Assert.Throws<InvalidDataException>(() => VipReader.FromBytes(bytes));
  }
}
