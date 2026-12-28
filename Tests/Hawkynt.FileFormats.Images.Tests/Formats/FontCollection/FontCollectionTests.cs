using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.OpenTypeCff;
using FileFormat.TrueType;

namespace FileFormat.FontCollection.Tests;

/// <summary>Collections made by fontTools, see Fixtures/FontCollection/PROVENANCE.txt.</summary>
[TestFixture]
public sealed class FontCollectionTests {

  private static FontCollectionFile _Read(string name) => FontCollectionReader.FromBytes(FontFixtures.Bytes(name));

  [TestCase("shared.ttc", 3)]
  [TestCase("TestTTC.ttc", 2)]
  [TestCase("TestTTCv2.ttc", 2)]
  [Category("Unit")]
  public void FromBytes_EveryTableOfEveryFontIsTheOneFontToolsReads(string name, int fonts) {
    var file = _Read(name);
    Assert.That(FontCollectionFile.ImageCount(file), Is.EqualTo(fonts));
    Assert.That(FontFixtures.Rows(file.Fonts), Is.EqualTo(FontFixtures.Expected(name)));
  }

  [TestCase(0, false)]
  [TestCase(1, false)]
  [TestCase(2, true)]
  [Category("Unit")]
  public void ToRawImage_EachFontIsASheetOfItsOwn(int index, bool cff) {
    var file = _Read("shared.ttc");
    var sheet = FontCollectionFile.ToRawImage(file, index);
    FontFixtures.AssertDrawnAs(sheet, $"shared.{index}.sheet.png");

    // The font taken out is a file the readers of single fonts draw the same.
    Assert.That(file.Fonts[index].HasCffOutlines, Is.EqualTo(cff));
    var alone = file.Fonts[index].ToBytes();
    var single = cff ? OpenTypeCffFile.ToRawImage(OpenTypeCffReader.FromBytes(alone)) : TrueTypeFile.ToRawImage(TrueTypeReader.FromBytes(alone));
    Assert.That(sheet.PixelData, Is.EqualTo(single.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void ToRawImage_RefusesAFontThatIsNotThere() {
    var file = _Read("shared.ttc");
    Assert.Throws<ArgumentOutOfRangeException>(() => FontCollectionFile.ToRawImage(file, 3));
    Assert.Throws<ArgumentOutOfRangeException>(() => FontCollectionFile.ToRawImage(file, -1));
  }

  [TestCase("shared.ttc")]
  [TestCase("TestTTC.ttc")]
  [TestCase("TestTTCv2.ttc")]
  [Category("Unit")]
  public void ToBytes_KeepsEveryTableAndStoresSharedOnesOnce(string name) {
    var file = _Read(name);
    var written = FontCollectionWriter.ToBytes(file);
    var again = FontCollectionReader.FromBytes(written);

    Assert.That(again.MajorVersion, Is.EqualTo(file.MajorVersion));
    Assert.That(FontFixtures.Rows(again.Fonts), Is.EqualTo(FontFixtures.Expected(name)));
    Assert.That(written.Length + file.Signature.Length, Is.EqualTo(FontFixtures.Bytes(name).Length), "fontTools shares the same tables");
  }

  [Test]
  [Category("Unit")]
  public void Signature_IsReadFromVersion2AndNotWrittenAgain() {
    // Given a version 2 collection, which comes with an empty signature, and another one put after its tables.
    Assert.That(_Read("TestTTCv2.ttc").Signature.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 1, 0, 0, 0, 0 }));
    byte[] signature = [1, 2, 3, 4, 5];
    var unsigned = FontCollectionWriter.ToBytes(_Read("TestTTCv2.ttc"));
    byte[] signed = [.. unsigned, .. signature];
    var fields = signed.AsSpan(12 + 2 * 4);
    "DSIG"u8.CopyTo(fields);
    BinaryPrimitives.WriteInt32BigEndian(fields[4..], signature.Length);
    BinaryPrimitives.WriteInt32BigEndian(fields[8..], unsigned.Length);

    // When it is read, then the signature is there and the fonts are what they were.
    var file = FontCollectionReader.FromBytes(signed);
    Assert.That(file.MajorVersion, Is.EqualTo(2));
    Assert.That(file.Signature.ToArray(), Is.EqualTo(signature));
    Assert.That(FontFixtures.Rows(file.Fonts), Is.EqualTo(FontFixtures.Expected("TestTTCv2.ttc")));

    // And when it is written, then it is a version 2 collection without one.
    Assert.That(FontCollectionWriter.ToBytes(file), Is.EqualTo(unsigned));

    // And a signature that is not where it is said to be costs no font.
    BinaryPrimitives.WriteInt32BigEndian(fields[8..], int.MaxValue);
    Assert.That(FontCollectionReader.FromBytes(signed).Signature.IsEmpty);
  }

  [TestCase(12, 0x7FFFFFFFu, Description = "a font past the end")]
  [TestCase(12, 0xFFFFFFF0u, Description = "a font past the end, above 2 GB")]
  [TestCase(8, 0u, Description = "no fonts")]
  [TestCase(8, 0xFFFFFFFFu, Description = "more fonts than bytes")]
  [TestCase(4, 0x00030000u, Description = "a version there is not")]
  [TestCase(0, 0x00010000u, Description = "a single font")]
  [Category("Unit")]
  public void FromBytes_RefusesWhatDoesNotHoldTogether(int offset, uint value) {
    var file = FontFixtures.Bytes("shared.ttc");
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(offset), value);
    Assert.Throws<InvalidDataException>(() => FontCollectionReader.FromBytes(file));
    Assert.That(FontCollectionFile.ReadImageInfo(file), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_RefusesATableOutsideTheFile() {
    var file = FontFixtures.Bytes("shared.ttc");
    var directory = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(12));
    BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(directory + 12 + 8), file.Length + 1);
    Assert.That(() => FontCollectionReader.FromBytes(file), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("Font 0"));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_DamagedFilesAreReadOrRefused()
    => FontFixtures.AssertDamageIsRefusedOrRead(FontFixtures.Bytes("shared.ttc"), static data => {
      var file = FontCollectionReader.FromBytes(data);
      for (var i = 0; i < file.Fonts.Count; ++i)
        _ = FontCollectionFile.ToRawImage(file, i);
    });

  [TestCase("shared.ttc")]
  [TestCase("TestTTCv2.ttc")]
  [Category("Unit")]
  public void ReadImageInfo_SaysWhatADecodeGives(string name) {
    var file = _Read(name);
    var sheet = FontCollectionFile.ToRawImage(file);
    var info = FontCollectionFile.ReadImageInfo(FontFixtures.Bytes(name))!.Value;
    Assert.That((info.Width, info.Height, info.BitsPerPixel), Is.EqualTo((sheet.Width, sheet.Height, RawImage.BitsPerPixel(sheet.Format))));
    Assert.That(info.FrameCount, Is.EqualTo(file.Fonts.Count));
  }

  [TestCase(1, 1)]
  [TestCase(7, 5)]
  [TestCase(48, 33)]
  [Category("Unit")]
  public void FromRawImage_DrawsTheSameSheetAfterItWasWritten(int width, int height) {
    var picture = FontFixtures.Picture(width, height);
    var written = FontCollectionReader.FromBytes(FontCollectionWriter.ToBytes(FontCollectionFile.FromRawImage(picture)));
    var expected = TrueTypeFile.ToRawImage(TrueTypeFile.FromRawImage(picture));
    Assert.That(FontCollectionFile.ToRawImage(written).PixelData, Is.EqualTo(expected.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Font_RefusesOneWithoutOutlinesOrWithTablesOfTheSameName() {
    var font = _Read("shared.ttc").Fonts[0];
    Assert.That(() => (font with { Tables = [.. font.Tables.Where(static t => t.Tag != "glyf")] }).ToBytes(), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("no outlines"));
    Assert.That(() => (font with { Tables = [.. font.Tables, font.Tables[0]] }).ToBytes(), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("two tables"));
  }
}
