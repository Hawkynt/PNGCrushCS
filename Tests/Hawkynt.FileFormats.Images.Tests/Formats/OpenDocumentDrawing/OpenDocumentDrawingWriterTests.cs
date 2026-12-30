using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.OpenDocumentDrawing.Tests;

/// <summary>Pictures come back out of a drawing as they went in.</summary>
[TestFixture]
public sealed class OpenDocumentDrawingWriterTests {

  private static readonly string[] _EXTENSIONS = [".odg", ".otg", ".fodg", ".sxd", ".std"];

  private static RawImage _Picture(int width, int height, PixelFormat format, ImageMetadata? metadata = null) {
    var pixels = new byte[(width * height * RawImage.BitsPerPixel(format) + 7) / 8];
    new Random(width * 31 + height).NextBytes(pixels);
    return new() {
      Width = width, Height = height, Format = format, PixelData = pixels, Metadata = metadata,
      Palette = format == PixelFormat.Indexed8 ? [.. Enumerable.Range(0, 768).Select(i => (byte)(i * 7))] : null, PaletteCount = format == PixelFormat.Indexed8 ? 256 : 0
    };
  }

  private static byte[] _Written(RawImage image, string extension) => OpenDocumentDrawingWriter.ToBytes(OpenDocumentDrawingFile.FromRawImage(image, extension));

  [Test]
  public void RoundTrip_GivesThePictureBack(
    [ValueSource(nameof(_EXTENSIONS))] string extension,
    [Values(PixelFormat.Rgb24, PixelFormat.Rgba32, PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.Rgba64, PixelFormat.Indexed8)] PixelFormat format
  ) {
    foreach (var (width, height) in new[] { (1, 1), (7, 3), (33, 200), (301, 1) }) {
      var image = _Picture(width, height, format);
      var file = OpenDocumentDrawingReader.FromBytes(_Written(image, extension));
      var back = OpenDocumentDrawingFile.ToRawImage(file);
      Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, format)));
      Assert.That(back.PixelData, Is.EqualTo(image.PixelData));
      Assert.That(back.Palette, Is.EqualTo(image.Palette));
      Assert.That(file.NotDrawn(), Is.Empty);
    }
  }

  [TestCase(".odg", OpenDocumentDrawingKind.Drawing, "application/vnd.oasis.opendocument.graphics")]
  [TestCase(".otg", OpenDocumentDrawingKind.Template, "application/vnd.oasis.opendocument.graphics-template")]
  [TestCase(".sxd", OpenDocumentDrawingKind.StarOffice, "application/vnd.sun.xml.draw")]
  [TestCase(".std", OpenDocumentDrawingKind.StarOffice, "application/vnd.sun.xml.draw")]
  public void Write_APackage_BeginsWithItsMediaType(string extension, OpenDocumentDrawingKind kind, string type) {
    var data = _Written(_Picture(5, 4, PixelFormat.Rgb24), extension);
    Assert.That(OpenDocumentDrawingReader.FromBytes(data).Kind, Is.EqualTo(kind));

    // At a fixed place, unpacked and without anything in between: that is how other programs tell.
    Assert.That(Encoding.ASCII.GetString(data, 30, 8 + type.Length), Is.EqualTo("mimetype" + type));
    Assert.That(BitConverter.ToUInt16(data, 8), Is.Zero);
    using var archive = new ZipArchive(new MemoryStream(data));
    Assert.That(archive.Entries.Select(entry => entry.FullName), Is.SupersetOf(new[] { "content.xml", "styles.xml", "Pictures/image1.png", "META-INF/manifest.xml" }));
  }

  [Test]
  public void Write_SeveralPictures_GivesEachAPage([Values] OpenDocumentDrawingKind kind) {
    RawImage[] images = [_Picture(20, 10, PixelFormat.Rgb24), _Picture(3, 41, PixelFormat.Rgba32), _Picture(20, 10, PixelFormat.Gray8)];
    var file = OpenDocumentDrawingReader.FromBytes(OpenDocumentDrawingWriter.ToBytes(OpenDocumentDrawingFile.FromRawImages(images, kind)));
    Assert.That(OpenDocumentDrawingFile.ImageCount(file), Is.EqualTo(3));
    for (var i = 0; i < images.Length; ++i) {
      var back = OpenDocumentDrawingFile.ToRawImage(file, i);
      Assert.That((back.Width, back.Height), Is.EqualTo((images[i].Width, images[i].Height)));
      Assert.That(back.PixelData, Is.EqualTo(images[i].PixelData));
    }

    Assert.Throws<ArgumentOutOfRangeException>(() => OpenDocumentDrawingFile.ToRawImage(file, 3));
  }

  [Test]
  public void Write_KeepsWhatAPictureSaysAboutItself([ValueSource(nameof(_EXTENSIONS))] string extension) {
    TextMetadataEntry[] texts = [
      new("Title", "Ein <Titel> & mehr"), new("Author", "Žofie"), new("Description", "two\nlines"), new("Keywords", "a, b"),
      new("Creation Time", "2024-05-06T07:08:09"), new("Software", "a tool"), new("Disclaimer", "none")
    ];
    var image = _Picture(6, 5, PixelFormat.Rgb24, new() { DpiX = 300, DpiY = 300, TextEntries = texts });
    var file = OpenDocumentDrawingReader.FromBytes(_Written(image, extension));

    // The document says it, and so does the picture in it, which is read back once.
    Assert.That(file.Texts, Is.EquivalentTo(texts));
    var metadata = OpenDocumentDrawingFile.ToRawImage(file).Metadata!;
    Assert.That(metadata.TextEntries.Select(entry => (entry.Keyword, entry.Text)), Is.EquivalentTo(texts.Select(entry => (entry.Keyword, entry.Text))));
    Assert.That(metadata.DpiX, Is.EqualTo(300).Within(0.01));
  }

  [Test]
  public void Write_CharactersXmlCannotHold_AreLeftOut() {
    var image = _Picture(2, 2, PixelFormat.Rgb24, new() { TextEntries = [new("Title", "a\u0001b\uD800c"), new("Creation Time", "last week"), new("", "bare")] });
    var texts = OpenDocumentDrawingReader.FromBytes(_Written(image, ".odg")).Texts;
    Assert.That(texts.Select(text => (text.Keyword, text.Text)), Is.EqualTo(new[] { ("Title", "ab\uFFFDc"), ("Creation Time", "last week"), ("Comment", "bare") }));
  }

  [TestCaseSource(typeof(OdgFixtures), nameof(OdgFixtures.Readable))]
  public void Write_AFileThatWasRead_IsThatFile(string name)
    => Assert.That(OpenDocumentDrawingWriter.ToBytes(OpenDocumentDrawingReader.FromBytes(OdgFixtures.Bytes(name))), Is.EqualTo(OdgFixtures.Bytes(name)));

  [Test]
  public void Write_TheSamePictureTwice_MakesTheSameFile([ValueSource(nameof(_EXTENSIONS))] string extension) {
    var image = _Picture(9, 9, PixelFormat.Rgb24);
    var first = _Written(image, extension);
    Assert.That(_Written(image, extension), Is.EqualTo(first));
  }

  [Test]
  public void Write_WhatCannotBeADrawing_IsRefused() {
    Assert.Throws<ArgumentException>(() => OpenDocumentDrawingFile.FromRawImage(_Picture(2, 2, PixelFormat.Rgb24), ".odt"));
    Assert.Throws<ArgumentException>(() => OpenDocumentDrawingFile.FromRawImages([]));
    Assert.Throws<ArgumentException>(() => OpenDocumentDrawingFile.FromRawImage(new() { Width = 2, Height = 2, Format = PixelFormat.Rgb24, PixelData = new byte[3] }));
  }
}
