using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using FileFormat.Core;

namespace FileFormat.Visio.Tests;

/// <summary>Pictures come back out of a drawing as they went in.</summary>
[TestFixture]
public sealed class VisioWriterTests {

  private static RawImage _Picture(int width, int height, PixelFormat format, ImageMetadata? metadata = null) {
    var pixels = new byte[(width * height * RawImage.BitsPerPixel(format) + 7) / 8];
    new Random(width * 31 + height).NextBytes(pixels);
    return new() {
      Width = width, Height = height, Format = format, PixelData = pixels, Metadata = metadata,
      Palette = format == PixelFormat.Indexed8 ? [.. Enumerable.Range(0, 768).Select(i => (byte)(i * 7))] : null, PaletteCount = format == PixelFormat.Indexed8 ? 256 : 0
    };
  }

  private static byte[] _Written(RawImage image, string extension) => VisioWriter.ToBytes(VisioFile.FromRawImage(image, extension));

  [Test]
  public void RoundTrip_GivesThePictureBack(
    [Values(".vsdx", ".vdx")] string extension,
    [Values(PixelFormat.Rgb24, PixelFormat.Rgba32, PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.Rgba64, PixelFormat.Indexed8)] PixelFormat format
  ) {
    foreach (var (width, height) in new[] { (1, 1), (7, 3), (33, 200), (301, 1), (1999, 11) }) {
      var image = _Picture(width, height, format);
      var file = VisioReader.FromBytes(_Written(image, extension));
      var back = VisioFile.ToRawImage(file);
      Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, format)));
      Assert.That(back.PixelData, Is.EqualTo(image.PixelData));
      Assert.That(back.Palette, Is.EqualTo(image.Palette));
      Assert.That(file.NotDrawn(), Is.Empty);
    }
  }

  [Test]
  public void Write_SeveralPictures_GivesEachAPage([Values(VisioKind.Package, VisioKind.Xml)] VisioKind kind) {
    RawImage[] images = [_Picture(20, 10, PixelFormat.Rgb24), _Picture(3, 41, PixelFormat.Rgba32), _Picture(20, 10, PixelFormat.Gray8)];
    var file = VisioReader.FromBytes(VisioWriter.ToBytes(VisioFile.FromRawImages(images, kind)));
    Assert.That(file.Kind, Is.EqualTo(kind));
    Assert.That(file.PageNames, Is.EqualTo(new[] { "Page-1", "Page-2", "Page-3" }));
    for (var i = 0; i < images.Length; ++i) {
      var back = VisioFile.ToRawImage(file, i);
      Assert.That((back.Width, back.Height), Is.EqualTo((images[i].Width, images[i].Height)));
      Assert.That(back.PixelData, Is.EqualTo(images[i].PixelData));
    }

    Assert.Throws<ArgumentOutOfRangeException>(() => VisioFile.ToRawImage(file, 3));
  }

  [Test]
  public void Write_APackage_HasATypeAndATargetForEveryPart() {
    using var archive = new ZipArchive(new MemoryStream(VisioWriter.ToBytes(VisioFile.FromRawImages([_Picture(5, 4, PixelFormat.Rgb24), _Picture(4, 5, PixelFormat.Rgb24)]))));
    XElement Part(string name) {
      using var stream = archive.GetEntry(name)!.Open();
      return XElement.Load(stream);
    }

    var types = Part("[Content_Types].xml");
    var overrides = types.Elements().Where(type => type.Name.LocalName == "Override").Select(type => type.Attribute("PartName")!.Value[1..]).ToArray();
    var defaults = types.Elements().Where(type => type.Name.LocalName == "Default").Select(type => "." + type.Attribute("Extension")!.Value).ToArray();
    var names = archive.Entries.Select(entry => entry.FullName).ToArray();
    Assert.That(names[0], Is.EqualTo("[Content_Types].xml"));
    Assert.That(overrides, Is.SubsetOf(names));
    Assert.That(names.Skip(1).Where(name => !overrides.Contains(name) && !defaults.Contains(Path.GetExtension(name))), Is.Empty);

    foreach (var relations in names.Where(name => name.EndsWith(".rels", StringComparison.Ordinal))) {
      var folder = new Uri(new("http://package/"), relations.Replace("_rels/", ""));
      foreach (var target in Part(relations).Elements().Select(relation => new Uri(folder, relation.Attribute("Target")!.Value).AbsolutePath[1..]))
        Assert.That(names, Does.Contain(target), relations);
    }
  }

  [Test]
  public void Write_KeepsWhatAPictureSaysAboutItself([Values(".vsdx", ".vdx")] string extension) {
    TextMetadataEntry[] texts = [
      new("Title", "Ein <Titel> & mehr"), new("Author", "Žofie"), new("Subject", "Tests"), new("Description", "two\nlines"), new("Keywords", "a, b"),
      new("Creation Time", "2024-05-06T07:08:09Z"), new("Disclaimer", "none")
    ];
    var image = _Picture(6, 5, PixelFormat.Rgb24, new() { DpiX = 300, DpiY = 300, TextEntries = texts });
    var file = VisioReader.FromBytes(_Written(image, extension));
    Assert.That(file.Texts.Select(entry => (entry.Keyword, entry.Text)), Is.EquivalentTo(texts.SkipLast(1).Select(entry => (entry.Keyword, entry.Text))));
    var metadata = VisioFile.ToRawImage(file).Metadata!;
    Assert.That(metadata.TextEntries.Select(entry => (entry.Keyword, entry.Text)), Is.EquivalentTo(texts.Select(entry => (entry.Keyword, entry.Text))));
    Assert.That(metadata.DpiX, Is.EqualTo(300).Within(0.01));
  }

  [Test]
  public void Write_CharactersXmlCannotHold_AreLeftOut([Values(".vsdx", ".vdx")] string extension) {
    var image = _Picture(2, 2, PixelFormat.Rgb24, new() { TextEntries = [new("Title", "a\u0001b\uD800c\U0001F58C"), new("Creation Time", "last week")] });
    Assert.That(VisioReader.FromBytes(_Written(image, extension)).Texts.Select(text => (text.Keyword, text.Text)), Is.EqualTo(new[] { ("Title", "abc\U0001F58C") }));
  }

  [TestCaseSource(typeof(VisioFixtures), nameof(VisioFixtures.Drawings))]
  public void Write_AFileThatWasRead_IsThatFile(string name) => Assert.That(VisioWriter.ToBytes(VisioFixtures.Open(name)), Is.EqualTo(VisioFixtures.Bytes(name)));

  [Test]
  public void Write_TheSamePictureTwice_MakesTheSameFile([Values(".vsdx", ".vdx")] string extension) {
    var image = _Picture(9, 9, PixelFormat.Rgb24);
    var first = _Written(image, extension);
    Assert.That(_Written(image, extension), Is.EqualTo(first));
  }

  [Test]
  public void Write_WhatCannotBeADrawing_IsRefused([Values(".vsd", ".vss", ".vssx", ".vsdm", ".png")] string extension) {
    Assert.Throws<NotSupportedException>(() => VisioFile.FromRawImage(_Picture(2, 2, PixelFormat.Rgb24), extension));
    Assert.Throws<NotSupportedException>(() => VisioFile.FromRawImages([_Picture(2, 2, PixelFormat.Rgb24)], VisioKind.Binary));
    Assert.Throws<ArgumentException>(() => VisioFile.FromRawImages([]));
    Assert.Throws<ArgumentException>(() => VisioFile.FromRawImage(new() { Width = 2, Height = 2, Format = PixelFormat.Rgb24, PixelData = new byte[3] }));
  }
}
