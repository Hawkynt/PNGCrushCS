using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ComicArchive.Tests;

/// <summary>Any archive of pictures could be a comic book; only the name or a <c>ComicInfo.xml</c> says that it is one.</summary>
[TestFixture]
[Category("Unit")]
public sealed class ComicArchiveDetectionTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "ComicArchiveFixtures", name);

  [TestCase("science.cbz"), TestCase("science.cbr"), TestCase("science.cb7"), TestCase("science.cbt"), TestCase("mac.cbz"), TestCase("made-gz.cbt"), TestCase("made-xz.cbt"), TestCase("made-delta.cb7"), TestCase("ace-solid.cba")]
  public void Books_AreDetectedByName(string name) => Assert.That(FormatRegistry.DetectFromFile(new(_Fixture(name))), Is.EqualTo(ImageFormat.ComicArchive));

  [TestCase("science.cbz"), TestCase("science.cbr"), TestCase("science.cb7")]
  public void BooksWithInformation_AreDetectedByTheirBytes(string name) => Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(_Fixture(name))), Is.EqualTo(ImageFormat.ComicArchive));

  [TestCase("mac.cbz"), TestCase("empty.cbz"), TestCase("made-plain.cbt"), TestCase("made-delta.cb7"), TestCase("rar5-solid.cbr"), TestCase("ace-solid.cba")]
  public void OtherArchives_AreNoBooksByTheirBytes(string name) => Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(_Fixture(name))), Is.Not.EqualTo(ImageFormat.ComicArchive));

  [Test]
  public void WrittenBooks_AreDetectedAndHaveEveryPage() {
    var picture = new RawImage { Width = 8, Height = 6, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 144).Select(static i => (byte)(i * 5)).ToArray() };
    foreach (var kind in new[] { ComicArchiveKind.Zip, ComicArchiveKind.Tar })
      Assert.That(FormatRegistry.DetectFromBytes(ComicArchiveFile.ToBytes(ComicArchiveFile.FromPages([picture, picture], kind: kind))), Is.EqualTo(ImageFormat.ComicArchive));
  }

  [Test]
  public void OtherFilesUnderTheNames_AreWhatTheyAre() {
    var directory = Directory.CreateTempSubdirectory("comic");
    try {
      ImageFormat Detect(string name, byte[] data) {
        var file = new FileInfo(Path.Combine(directory.FullName, name));
        File.WriteAllBytes(file.FullName, data);
        return FormatRegistry.DetectFromFile(file);
      }

      var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 192).Select(static i => (byte)(i * 5)).ToArray() };
      foreach (var extension in new[] { ".cbz", ".cbr", ".cb7", ".cbt", ".cba" }) {
        foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp })
          Assert.That(Detect(format + extension, FormatRegistry.Write(picture, format)!), Is.EqualTo(format), format + extension);
        var text = new FileInfo(Path.Combine(directory.FullName, "text" + extension));
        File.WriteAllText(text.FullName, "nothing of the kind, but long enough to be looked at");
        Assert.That(() => ComicArchiveFile.FromBytes(File.ReadAllBytes(text.FullName)), Throws.InstanceOf<InvalidDataException>(), extension);

        // Books go by the wrong name more often than not: what counts is that the name is one of them.
        Assert.That(Detect("book" + extension, File.ReadAllBytes(_Fixture("mac.cbz"))), Is.EqualTo(ImageFormat.ComicArchive), extension);
      }

      // Documents that are ZIP archives keep their own readers.
      using var other = new MemoryStream();
      using (var archive = new ZipArchive(other, ZipArchiveMode.Create, true))
        archive.CreateEntry("picture.png");
      Assert.That(Detect("a.zip", other.ToArray()), Is.Not.EqualTo(ImageFormat.ComicArchive));
    } finally {
      directory.Delete(true);
    }
  }
}
