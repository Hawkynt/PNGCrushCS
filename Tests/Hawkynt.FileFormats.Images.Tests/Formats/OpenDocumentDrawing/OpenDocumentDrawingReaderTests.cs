using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Png;
using Hawkynt.FileFormats.Images;

namespace FileFormat.OpenDocumentDrawing.Tests;

/// <summary>What is taken for a drawing, and what is refused.</summary>
[TestFixture]
public sealed class OpenDocumentDrawingReaderTests {

  private static readonly string[] _EXTENSIONS = [".odg", ".otg", ".fodg", ".sxd", ".std"];

  private static byte[] _Package(string type, string content, params (string Name, string Text)[] others) {
    using var memory = new MemoryStream();
    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
      foreach (var (name, text) in others.Prepend(("content.xml", content)).Prepend(("mimetype", type)))
        using (var writer = new StreamWriter(archive.CreateEntry(name, name == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open()))
          writer.Write(text);

    return memory.ToArray();
  }

  [TestCaseSource(typeof(OdgFixtures), nameof(OdgFixtures.Readable))]
  public void Detect_KnowsADrawingByItsContentAndByItsName(string name) {
    Assert.That(FormatRegistry.DetectFromBytes(OdgFixtures.Bytes(name)), Is.EqualTo(ImageFormat.OpenDocumentDrawing));
    Assert.That(FormatRegistry.DetectFromFile(new(Path.Combine(OdgFixtures.Folder, name))), Is.EqualTo(ImageFormat.OpenDocumentDrawing));
  }

  [Test]
  public void Read_OtherPicturesUnderTheseNames_AreRefused([ValueSource(nameof(_EXTENSIONS))] string extension, [Values(ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp)] ImageFormat format) {
    var image = new RawImage { Width = 9, Height = 7, Format = PixelFormat.Rgb24, PixelData = new byte[9 * 7 * 3] };
    var data = FormatRegistry.GetEntry(format)!.ConvertFromRawImage!(image);
    Assert.Throws<InvalidDataException>(() => OpenDocumentDrawingReader.FromBytes(data), extension);
    Assert.That(OpenDocumentDrawingFile.ReadImageInfo(data), Is.Null);

    var file = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N") + extension);
    File.WriteAllBytes(file, data);
    try {
      Assert.That(FormatRegistry.DetectFromFile(new(file)), Is.EqualTo(format));
    } finally {
      File.Delete(file);
    }
  }

  [Test]
  public void Read_AnEncryptedDrawing_SaysSo()
    => Assert.That(() => OpenDocumentDrawingReader.FromBytes(OdgFixtures.Bytes("Encrypted.odg")), Throws.TypeOf<NotSupportedException>().With.Message.Contains("encrypted"));

  [TestCase("application/vnd.oasis.opendocument.text")]
  [TestCase("application/vnd.oasis.opendocument.presentation")]
  [TestCase("application/vnd.sun.xml.impress")]
  public void Read_AnotherKindOfDocument_IsRefusedByName(string type)
    => Assert.That(() => OpenDocumentDrawingReader.FromBytes(_Package(type, "<x/>")), Throws.TypeOf<InvalidDataException>().With.Message.Contains(type));

  [Test]
  public void Read_APackageWithoutContent_IsRefused() {
    using var memory = new MemoryStream();
    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
      archive.CreateEntry("other");
    Assert.Throws<InvalidDataException>(() => OpenDocumentDrawingReader.FromBytes(memory.ToArray()));
  }

  [TestCase("")]
  [TestCase("<")]
  [TestCase("<svg xmlns=\"http://www.w3.org/2000/svg\"/>")]
  [TestCase("<office:document xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\"/>")]
  public void Read_OtherText_IsRefused(string text) => Assert.Throws<InvalidDataException>(() => OpenDocumentDrawingReader.FromBytes(Encoding.UTF8.GetBytes(text)));

  [Test]
  public void Read_AFileCutShort_IsRefused([Values("TwoPages.odg", "TwoPages.fodg", "StarOffice.sxd")] string name) {
    var data = OdgFixtures.Bytes(name);
    for (var length = 0; length < data.Length - 8; length += Math.Max(1, data.Length / 60))
      Assert.That(() => OpenDocumentDrawingReader.FromBytes(data[..length]), Throws.TypeOf<InvalidDataException>(), $"{length} of {data.Length} bytes");
  }

  [Test]
  public void Read_DamagedFiles_FailInAnOrderlyWay([Values("TwoPages.odg", "StarOffice.sxd", "CustomShapes.fodg", "Measures.fodg", "tdf126319.odg")] string name) {
    var original = OdgFixtures.Bytes(name);
    var random = new Random(890);
    for (var round = 0; round < 25; ++round) {
      var data = original[..];
      for (var i = random.Next(1, 6); i > 0; --i)
        data[random.Next(data.Length)] = name.EndsWith(".fodg", StringComparison.Ordinal) ? (byte)random.Next('0', '9' + 1) : (byte)random.Next(256);
      try {
        _ = OpenDocumentDrawingFile.ToRawImage(OpenDocumentDrawingReader.FromBytes(data));
      } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
        // Refused, as it should be.
      }
    }
  }

  [Test]
  public void Read_ElementsWithoutEnd_AreRefused() {
    var body = string.Concat(Enumerable.Repeat("<draw:g>", 5000)) + string.Concat(Enumerable.Repeat("</draw:g>", 5000));
    Assert.Throws<InvalidDataException>(() => OpenDocumentDrawingReader.FromBytes(OdgFixtures.Page(body)));
  }

  [Test]
  public void Read_APageAsLargeAsAField_IsDrawnSmaller() {
    var data = Encoding.UTF8.GetString(OdgFixtures.Page("<draw:rect svg:width=\"900000cm\" svg:height=\"900000cm\"/>")).Replace("20cm", "900000cm").Replace("5cm", "900000cm");
    var image = OpenDocumentDrawingFile.ToRawImage(OpenDocumentDrawingReader.FromBytes(Encoding.UTF8.GetBytes(data)));
    Assert.That(image.Width, Is.EqualTo(image.Height).And.InRange(1000, 32768));
  }

  [Test]
  public void Read_ALinkOutOfTheFile_IsNotFollowed() {
    // Given a picture that is not in the file, but elsewhere on the computer.
    var elsewhere = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N") + ".png");
    File.WriteAllBytes(elsewhere, PngWriter.ToBytes(PngFile.FromRawImage(new RawImage { Width = 1, Height = 1, Format = PixelFormat.Rgb24, PixelData = [255, 0, 0] })));
    try {
      var page = OdgFixtures.Page($"<draw:frame svg:x=\"1cm\" svg:y=\"1cm\" svg:width=\"3cm\" svg:height=\"3cm\"><draw:image xlink:href=\"{new Uri(elsewhere)}\"/></draw:frame><draw:rect svg:x=\"9cm\" svg:width=\"1cm\" svg:height=\"1cm\"/>");

      // When the page is drawn, then that picture is missing and said to be.
      var file = OpenDocumentDrawingReader.FromBytes(page);
      Assert.That(file.NotDrawn(), Has.Some.Contains("not in the file"));
      var image = OpenDocumentDrawingFile.ToRawImage(file);
      Assert.That(image.PixelData[(75 * image.Width + 75) * 4 + 3], Is.Zero);
    } finally {
      File.Delete(elsewhere);
    }
  }

  [Test]
  public void Read_APageOfNothingButAMissingPicture_IsRefusedInsteadOfShownEmpty() {
    var file = OpenDocumentDrawingReader.FromBytes(OdgFixtures.Page("<draw:frame svg:width=\"3cm\" svg:height=\"3cm\"><draw:image xlink:href=\"Pictures/none.png\"/></draw:frame>"));
    Assert.Throws<NotSupportedException>(() => OpenDocumentDrawingFile.ToRawImage(file));
  }

  [Test]
  public void Read_AnEmptyPage_IsClear() {
    var image = OpenDocumentDrawingFile.ToRawImage(OpenDocumentDrawingReader.FromBytes(OdgFixtures.Page("")));
    Assert.That((image.Width, image.Height), Is.EqualTo((756, 189)));
    Assert.That(Enumerable.Range(0, image.Width * image.Height).All(i => image.PixelData[i * 4 + 3] == 0));
  }
}
