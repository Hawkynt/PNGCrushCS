using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Visio.Tests;

/// <summary>What is taken for a Visio drawing, and what is refused.</summary>
[TestFixture]
public sealed class VisioReaderTests {

  private static byte[] _Package(string type) {
    using var memory = new MemoryStream();
    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true)) {
      using (var writer = new StreamWriter(archive.CreateEntry("[Content_Types].xml").Open()))
        writer.Write($"<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Override PartName=\"/main.xml\" ContentType=\"{type}\"/></Types>");
      using (var writer = new StreamWriter(archive.CreateEntry("_rels/.rels").Open()))
        writer.Write("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"a\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"main.xml\"/></Relationships>");
      using (var writer = new StreamWriter(archive.CreateEntry("main.xml").Open()))
        writer.Write("<document/>");
    }

    return memory.ToArray();
  }

  [TestCaseSource(typeof(VisioFixtures), nameof(VisioFixtures.Drawings))]
  public void Detect_KnowsADrawingByItsContentAndByItsName(string name) {
    Assert.That(FormatRegistry.DetectFromBytes(VisioFixtures.Bytes(name)), Is.EqualTo(ImageFormat.Visio));
    Assert.That(FormatRegistry.DetectFromFile(new(Path.Combine(VisioFixtures.Folder, name))), Is.EqualTo(ImageFormat.Visio));
  }

  [Test]
  public void Detect_KnowsADrawingInOneXmlFile() => Assert.That(FormatRegistry.DetectFromBytes(VisioFixtures.Page("")), Is.EqualTo(ImageFormat.Visio));

  [TestCase("Visio5TextFieldsWithUnits.vsd", VisioKind.Binary)]
  [TestCase("Visio6TextFieldsWithUnits.vsd", VisioKind.Binary)]
  [TestCase("Visio11TextFieldsWithUnits.vsd", VisioKind.Binary)]
  [TestCase("testVISIO.vssm", VisioKind.Package)]
  public void Read_TellsTheKind(string name, VisioKind kind) => Assert.That(VisioFixtures.Open(name).Kind, Is.EqualTo(kind));

  [Test]
  public void Read_OtherPicturesUnderTheseNames_AreRefused([Values(ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Fpx, ImageFormat.OpenDocumentDrawing)] ImageFormat format) {
    var image = new RawImage { Width = 9, Height = 7, Format = PixelFormat.Rgb24, PixelData = new byte[9 * 7 * 3] };
    var data = FormatRegistry.GetEntry(format)!.ConvertFromRawImage!(image);
    Assert.Throws<InvalidDataException>(() => VisioReader.FromBytes(data));
    Assert.That(VisioFile.ReadImageInfo(data), Is.Null);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(format));
  }

  [TestCase("application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml")]
  [TestCase("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")]
  public void Read_AnotherKindOfPackage_IsRefused(string type) => Assert.Throws<InvalidDataException>(() => VisioReader.FromBytes(_Package(type)));

  [TestCase("")]
  [TestCase("<")]
  [TestCase("<svg xmlns=\"http://www.w3.org/2000/svg\"/>")]
  [TestCase("<VisioDocument xmlns=\"urn:other\"/>")]
  public void Read_OtherText_IsRefused(string text) => Assert.Throws<InvalidDataException>(() => VisioReader.FromBytes(Encoding.UTF8.GetBytes(text)));

  [Test]
  public void Read_AFileCutShort_FailsInAnOrderlyWay([Values("v5_Connection_Types.vsd", "Visio11TextFieldsWithUnits.vsd", "recursion-cycle.vsdx")] string name) {
    var data = VisioFixtures.Bytes(name);
    for (var length = 0; length < data.Length - 8; length += Math.Max(1, data.Length / 40))
      _ReadOrRefuse(data[..length]);
    Assert.Throws<InvalidDataException>(() => VisioReader.FromBytes(data[..100]));
  }

  [Test]
  public void Read_DamagedFiles_FailInAnOrderlyWay([Values("v5_Connection_Types.vsd", "Visio6TextFieldsWithUnits.vsd", "Visio11TextFieldsWithUnits.vsd", "bgcolor.vsdx")] string name) {
    var random = new Random(889);
    for (var round = 0; round < 40; ++round) {
      var data = VisioFixtures.Bytes(name);
      for (var i = random.Next(1, 8); i > 0; --i)
        data[random.Next(data.Length)] = (byte)random.Next(256);
      _ReadOrRefuse(data);
    }
  }

  private static void _ReadOrRefuse(byte[] data) {
    try {
      _ = VisioFile.ToRawImage(VisioReader.FromBytes(data));
    } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
      // Refused, as it should be.
    }
  }

  [TestCase(0x7FFFFFFFu)]
  [TestCase(0xFFFFFFFFu)]
  public void Read_ACompoundFileWithMoreTablesThanSectors_IsRefused(uint count) {
    // At 48h stands how many sectors go on with the list of allocation tables.
    var data = VisioFixtures.Bytes("v5_Connection_Types.vsd");
    BitConverter.TryWriteBytes(data.AsSpan(0x48), count);
    Assert.Throws<InvalidDataException>(() => VisioReader.FromBytes(data));
  }

  [Test]
  public void Read_ShapesWithoutEnd_AreRefusedOrDrawn() {
    const int depth = 5000;
    _ReadOrRefuse(VisioFixtures.Page(string.Concat(Enumerable.Repeat("<Shape ID=\"1\" Type=\"Group\"><Shapes>", depth)) + string.Concat(Enumerable.Repeat("</Shapes></Shape>", depth))));
  }

  [Test]
  public void Read_AnEmptyPage_IsClear() {
    var image = VisioFile.ToRawImage(VisioReader.FromBytes(VisioFixtures.Page("")));
    Assert.That((image.Width, image.Height), Is.EqualTo((384, 192)));
    Assert.That(Enumerable.Range(0, image.Width * image.Height).All(i => image.PixelData[i * 4 + 3] == 0));
  }

  [Test]
  public void Read_ATypeDefinition_IsNotFollowed() {
    var text = Encoding.UTF8.GetString(VisioFixtures.Page("")).Replace("<VisioDocument", "<!DOCTYPE VisioDocument [<!ENTITY a SYSTEM \"file:///etc/hostname\">]><VisioDocument");
    Assert.That(VisioReader.FromBytes(Encoding.UTF8.GetBytes(text)).PageNames, Is.EqualTo(new[] { "First" }));
    Assert.Throws<InvalidDataException>(() => VisioReader.FromBytes(Encoding.UTF8.GetBytes(text.Replace("\"First\"", "\"&a;\""))));
  }
}
