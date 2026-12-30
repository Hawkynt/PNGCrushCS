using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.FontCollection.Tests;
using FileFormat.TrueType;

namespace FileFormat.Woff.Tests;

/// <summary>WOFF 1.0 files made by fontTools, see Fixtures/FontCollection/PROVENANCE.txt.</summary>
[TestFixture]
public sealed class WoffTests {

  private const int _HeaderSize = 44, _RecordSize = 20;

  private static WoffFile _Read(string name) => WoffReader.FromBytes(FontFixtures.Bytes(name));

  /// <summary>Where the record of a table is in a file.</summary>
  private static int _Record(byte[] file, string tag)
    => Enumerable.Range(0, BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(12))).Select(static i => _HeaderSize + i * _RecordSize)
      .Single(at => Encoding.ASCII.GetString(file, at, 4) == tag);

  [TestCase("outlines.woff")]
  [TestCase("TestWOFF.woff")]
  [Category("Unit")]
  public void FromBytes_EveryTableIsTheOneFontToolsReads(string name)
    => Assert.That(FontFixtures.Rows(_Read(name).Font), Is.EqualTo(FontFixtures.Expected(name)));

  [Test]
  [Category("Unit")]
  public void FromBytes_TheFontInsideIsTheOneThatWentIn() {
    // The specification asks for the same bytes, order of the tables included.
    var font = SfntFont.FromBytes(FontFixtures.Bytes("outlines.ttf"));
    var file = WoffReader.FromBytes(WoffWriter.ToBytes(new() { Font = font }));
    Assert.That(file.Font.ToBytes(), Is.EqualTo(FontFixtures.Bytes("outlines.ttf")));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_ReadsMetadataPrivateDataAndVersion() {
    var file = _Read("outlines.woff");
    Assert.That((file.MajorVersion, file.MinorVersion), Is.EqualTo((3, 7)));
    Assert.That(Encoding.UTF8.GetString(file.Metadata.Span), Does.StartWith("<?xml").And.Contains("Prüffont für WOFF"));
    Assert.That(file.PrivateData.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7 }));
  }

  [Test]
  [Category("Unit")]
  public void ToRawImage_IsTheSheetOfTheFontInside()
    => FontFixtures.AssertDrawnAs(WoffFile.ToRawImage(_Read("outlines.woff")), "shared.0.sheet.png");

  [Test]
  [Category("Unit")]
  public void ToBytes_KeepsFontMetadataPrivateDataAndVersion() {
    var file = _Read("outlines.woff");
    var written = WoffWriter.ToBytes(file);
    var again = WoffReader.FromBytes(written);
    Assert.That(FontFixtures.Rows(again.Font), Is.EqualTo(FontFixtures.Expected("outlines.woff")));
    Assert.That(again.Metadata.ToArray(), Is.EqualTo(file.Metadata.ToArray()));
    Assert.That(again.PrivateData.ToArray(), Is.EqualTo(file.PrivateData.ToArray()));
    Assert.That((again.MajorVersion, again.MinorVersion), Is.EqualTo((3, 7)));

    Assert.That(BinaryPrimitives.ReadInt32BigEndian(written.AsSpan(8)), Is.EqualTo(written.Length));
    Assert.That(BinaryPrimitives.ReadInt32BigEndian(written.AsSpan(16)), Is.EqualTo(file.Font.ToBytes().Length), "size of the font");
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void ToBytes_MetadataAloneAndPrivateDataAloneComeBack(bool metadata) {
    byte[] block = [.. Enumerable.Range(0, 5).Select(static i => (byte)('a' + i))];
    var file = _Read("TestWOFF.woff") with { Metadata = metadata ? block : default, PrivateData = metadata ? default : block };
    var again = WoffReader.FromBytes(WoffWriter.ToBytes(file));
    Assert.That((metadata ? again.Metadata : again.PrivateData).ToArray(), Is.EqualTo(block));
    Assert.That((metadata ? again.PrivateData : again.Metadata).IsEmpty);
  }

  [Test]
  [Category("Unit")]
  public void ToBytes_StoresATableThatWouldNotGetSmaller() {
    var written = WoffWriter.ToBytes(_Read("outlines.woff"));
    (int Packed, int Length) Sizes(string tag) {
      var record = written.AsSpan(_Record(written, tag));
      return (BinaryPrimitives.ReadInt32BigEndian(record[8..]), BinaryPrimitives.ReadInt32BigEndian(record[12..]));
    }

    Assert.That(Sizes("maxp").Packed, Is.EqualTo(Sizes("maxp").Length));
    Assert.That(Sizes("glyf").Packed, Is.LessThan(Sizes("glyf").Length));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_LetsAWrongChecksumPass() {
    var file = FontFixtures.Bytes("outlines.woff");
    file[_Record(file, "glyf") + 16] ^= 0xFF;
    Assert.That(FontFixtures.Rows(WoffReader.FromBytes(file).Font), Is.EqualTo(FontFixtures.Expected("outlines.woff")));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_TakesDamagedMetadataForNone() {
    var file = FontFixtures.Bytes("outlines.woff");
    file[BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(24))] ^= 0xFF;
    var read = WoffReader.FromBytes(file);
    Assert.That(read.Metadata.IsEmpty);
    Assert.That(FontFixtures.Rows(read.Font), Is.EqualTo(FontFixtures.Expected("outlines.woff")));
  }

  [TestCase(12, 1u, Description = "unpacks to more than stated")]
  [TestCase(12, 0x7FFFFF00u, Description = "unpacks to less than stated")]
  [TestCase(4, 0x7FFFFF00u, Description = "past the end")]
  [Category("Unit")]
  public void FromBytes_RefusesATableThatIsNotAsStated(int field, uint value) {
    var file = FontFixtures.Bytes("outlines.woff");
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(_Record(file, "glyf") + field), value);

    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.That(() => WoffReader.FromBytes(file), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("glyf"));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(10_000_000));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_DamagedFilesAreReadOrRefused()
    => FontFixtures.AssertDamageIsRefusedOrRead(FontFixtures.Bytes("outlines.woff"), static data => _ = WoffFile.ToRawImage(WoffReader.FromBytes(data)));

  [Test]
  [Category("Unit")]
  public void ReadImageInfo_SaysWhatADecodeGives() {
    var sheet = WoffFile.ToRawImage(_Read("outlines.woff"));
    var info = WoffFile.ReadImageInfo(FontFixtures.Bytes("outlines.woff"))!.Value;
    Assert.That((info.Width, info.Height, info.BitsPerPixel), Is.EqualTo((sheet.Width, sheet.Height, RawImage.BitsPerPixel(sheet.Format))));
    Assert.That(WoffFile.ReadImageInfo(FontFixtures.Bytes("outlines.woff").AsSpan(0, 100)), Is.Null);
  }

  [TestCase(1, 1)]
  [TestCase(7, 5)]
  [TestCase(48, 33)]
  [Category("Unit")]
  public void FromRawImage_DrawsTheSameSheetAfterItWasWritten(int width, int height) {
    var picture = FontFixtures.Picture(width, height);
    var written = WoffReader.FromBytes(WoffWriter.ToBytes(WoffFile.FromRawImage(picture)));
    var expected = TrueTypeFile.ToRawImage(TrueTypeFile.FromRawImage(picture));
    Assert.That(WoffFile.ToRawImage(written).PixelData, Is.EqualTo(expected.PixelData));
  }
}
