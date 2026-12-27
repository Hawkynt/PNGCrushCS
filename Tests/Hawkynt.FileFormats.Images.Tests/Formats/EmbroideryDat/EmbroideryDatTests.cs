using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.MachineEmbroidery;
using FileFormat.MachineEmbroidery.Tests;
using FileFormat.SpotImage;
using Hawkynt.FileFormats.Images;

namespace FileFormat.EmbroideryDat.Tests;

/// <summary>Barudan and Sunstar DAT held to pyembroidery's DatReader.</summary>
/// <remarks>Fixtures\EmbroideryDat\PROVENANCE.txt says how both fixtures were built.</remarks>
[TestFixture]
public sealed class EmbroideryDatTests {

  private static readonly object[] _Fixtures = [
    new object[] { "barudan", EmbroideryDatVariant.Barudan },
    new object[] { "sunstar", EmbroideryDatVariant.Sunstar },
  ];

  private static string _FixtureDirectory => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "EmbroideryDat");

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(_FixtureDirectory, name));

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void TheStitchListIsTheOnePyEmbroideryRead(string name, EmbroideryDatVariant variant) {
    var file = EmbroideryDatReader.FromBytes(_Fixture(name + ".dat"));
    Assert.Multiple(() => {
      Assert.That(file.Variant, Is.EqualTo(variant));
      Assert.That(EmbroideryTestSupport.Lines(file.Stitches),
        Is.EqualTo(EmbroideryTestSupport.ExpectedStitches(Path.Combine(_FixtureDirectory, name + ".stitches.txt"))));
    });
  }

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void TheDrawnDesignIsTheOneThePyEmbroideryConvertedPesDraws(string name, EmbroideryDatVariant _)
    => EmbroideryTestSupport.AssertDrawsAsThePes(EmbroideryDatFile.ToRawImage(EmbroideryDatReader.FromBytes(_Fixture(name + ".dat"))), _Fixture(name + ".pes"));

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheFixturesAsTheReaderDoes(string name, EmbroideryDatVariant _) {
    var path = Path.Combine(_FixtureDirectory, name + ".dat");
    Assert.That(EmbroideryTestSupport.Lines(EmbroideryDatReader.FromBytes(File.ReadAllBytes(path)).Stitches), Is.EqualTo(EmbroideryTestSupport.PyEmbroideryRead(path)));
  }

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithAFullDecode(string name, EmbroideryDatVariant _) {
    var bytes = _Fixture(name + ".dat");
    var info = EmbroideryDatFile.ReadImageInfo(bytes);
    var image = EmbroideryDatFile.ToRawImage(EmbroideryDatReader.FromBytes(bytes));
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((image.Width, image.Height)));
  }

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void AWholeFileIsDetectedByItsStructure(string name, EmbroideryDatVariant _)
    => Assert.That(FormatRegistry.DetectFromBytes(_Fixture(name + ".dat")), Is.EqualTo(ImageFormat.EmbroideryDat));

  [Test]
  [Category("Unit")]
  public void ABarudanFileIsDetectedFromItsPrefix()
    => Assert.That(FormatRegistry.DetectFromBytes(_Fixture("barudan.dat").AsSpan(0, 64)), Is.EqualTo(ImageFormat.EmbroideryDat));

  /// <summary>pyembroidery fails on a Barudan needle selection; this reader reads it as one.</summary>
  [Test]
  [Category("Unit")]
  public void ABarudanNeedleSelectionIsReadAsOne() {
    byte[] records = [0x80 | 0x09 + 2, 0, 0, 0xC0, 3, 4, 0xC0, 0, 5, 0xF8, 0, 0];
    var file = EmbroideryDatReader.FromBytes(records);
    Assert.That(file.Stitches[0], Is.EqualTo(new EmbroideryStitch(0, 0, EmbroideryCommand.NeedleSet, 3)));
  }

  [TestCaseSource(typeof(EmbroideryTestSupport), nameof(EmbroideryTestSupport.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => EmbroideryDatReader.FromBytes(foreign));
      Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(ImageFormat.EmbroideryDat));
      Assert.That(EmbroideryDatFile.ReadImageInfo(foreign), Is.Null);
    });
  }

  /// <summary>The other <c>.dat</c> format in the registry stays itself.</summary>
  [Test]
  [Category("Unit")]
  public void ASpotImageIsNotTakenForAStitchFile() {
    var bytes = SpotImageWriter.ToBytes(SpotImageFile.FromRawImage(EmbroideryTestSupport.Blocks(32, 16, 3)));
    Assert.Throws<InvalidDataException>(() => EmbroideryDatReader.FromBytes(bytes));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.Not.EqualTo(ImageFormat.EmbroideryDat));
  }

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Unit")]
  public void AFileCutBeforeItsEndRecordIsRefusedAsTruncated(string name, EmbroideryDatVariant _) {
    var bytes = _Fixture(name + ".dat");
    var error = Assert.Throws<InvalidDataException>(() => EmbroideryDatReader.FromBytes(bytes.AsSpan(0, bytes.Length - 3).ToArray()));
    Assert.That(error!.Message, Does.Contain("truncated"));
  }

  [Test]
  [Category("Unit")]
  public void ASunstarRecordWithAnUnknownControlByteIsRefused() {
    var bytes = _Fixture("sunstar.dat");
    bytes[0x100 + 3 * 5 + 2] = 0x42;
    var error = Assert.Throws<InvalidDataException>(() => EmbroideryDatReader.FromBytes(bytes));
    Assert.That(error!.Message, Does.Contain("record 5"));
  }

  [Test]
  [Category("Unit")]
  public void TheEmbroidermodderStarDatIsNotADat() {
    // Embroidermodder's test/Star.dat holds no Sunstar records at 0x100 and no Barudan ones at 0;
    // pyembroidery reads it as an empty design. A few of its bytes stand in for it here.
    byte[] start = [0x4B, 0x00, 0x00, 0x4C, 0xFF, 0x01, 0xFE, 0x02, 0x01, 0x02, 0xFE, 0x01];
    var bytes = start.Concat(new byte[300]).ToArray();
    Assert.Throws<InvalidDataException>(() => EmbroideryDatReader.FromBytes(bytes));
  }
}
