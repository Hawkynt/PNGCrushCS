using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using FileFormat.ComicArchive;
using FileFormat.Core;

namespace FileFormat.ComicArchive.Tests;

[TestFixture]
[Category("Unit")]
public sealed class ComicArchiveTests {

  private static readonly string _folder = Path.Combine(AppContext.BaseDirectory, "ComicArchiveFixtures");

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(_folder, name));

  /// <summary>What other unpackers find in the fixtures: the files of each by name, with length and MD5.</summary>
  private static ILookup<string, (string Name, int Length, string Hash)> _Expected()
    => File.ReadLines(Path.Combine(_folder, "expected.tsv")).Select(static l => l.Split('\t')).ToLookup(static p => p[0], static p => (p[1], int.Parse(p[2]), p[3]));

  private static IEnumerable<string> _Books() => _Expected().Select(static g => g.Key);

  private static bool _IsPage(string name) => Path.GetExtension(name) is ".png" or ".jpg" or ".bmp" && !name.Contains("__MACOSX");

  private static RawImage _Picture(int width, int height, PixelFormat format = PixelFormat.Rgb24, int seed = 1, params TextMetadataEntry[] texts) {
    var data = new byte[width * height * (RawImage.BitsPerPixel(format) / 8)];
    new Random(seed).NextBytes(data);
    return new() { Width = width, Height = height, Format = format, PixelData = data, Metadata = texts.Length == 0 ? null : new() { TextEntries = texts } };
  }

  #region reading

  [TestCaseSource(nameof(_Books))]
  public void Pages_AreWhatOtherUnpackersFind(string name) {
    var book = ComicArchiveFile.FromBytes(_Fixture(name));
    var pages = book.PageNames.Select((page, i) => (Name: page, Data: book.GetPageData(i))).Select(static p => (p.Name, p.Data.Length, Hash: Convert.ToHexStringLower(MD5.HashData(p.Data))));
    Assert.That(pages, Is.EquivalentTo(_Expected()[name].Where(static e => _IsPage(e.Name))));
  }

  [TestCase("rar155-solid.cbr"), TestCase("rar200-media-solid.cbr"), TestCase("rar393-solid.cbr"), TestCase("rar5-solid.cbr"), TestCase("ace-solid.cba"), TestCase("made-lzma2.cb7"), TestCase("science.cbr")]
  public void Pages_AreTheSameInWhateverOrderTheyAreAskedFor(string name) {
    var inOrder = ComicArchiveFile.FromBytes(_Fixture(name));
    var expected = Enumerable.Range(0, inOrder.PageNames.Count).Select(inOrder.GetPageData).ToArray();
    var backwards = ComicArchiveFile.FromBytes(_Fixture(name));
    for (var i = expected.Length; --i >= 0;)
      Assert.That(backwards.GetPageData(i), Is.EqualTo(expected[i]), backwards.PageNames[i]);
    Assert.That(backwards.GetPageData(0), Is.EqualTo(expected[0]));
  }

  [TestCase("made-copy.cbz", ComicArchiveKind.Zip), TestCase("made-lzma2.cb7", ComicArchiveKind.SevenZip), TestCase("made-xz.cbt", ComicArchiveKind.Tar)]
  public void Pages_AreInTheOrderOfTheirNumbers(string name, ComicArchiveKind kind) {
    var book = ComicArchiveFile.FromBytes(_Fixture(name));
    Assert.That(book.Kind, Is.EqualTo(kind));
    Assert.That(book.PageNames, Is.EqualTo(new[] { "Book/page 1.bmp", "Book/page 2.bmp", "Book/page 10.bmp" }));
    Assert.That(ComicArchiveFile.ImageCount(book), Is.EqualTo(3));
    Assert.That(ComicArchiveFile.ToRawImage(book, 2).ToRgb24(), Is.EqualTo(Hawkynt.FileFormats.Images.FormatRegistry.Read(book.GetPageData(2))!.ToRgb24()));
  }

  [Test]
  public void PageOrder_IsNaturalAndIgnoresCase() {
    string[] sorted = ["cover.png", "Page 1.png", "page 1b.png", "page 002.png", "Page 3.png", "page 10.png", "page 99999999999999999999.png", "page 100000000000000000000.png"];
    var book = ComicArchiveFile.FromBytes(_Zip([.. sorted.Reverse().Select(static n => (n, new byte[1]))]));
    Assert.That(book.PageNames, Is.EqualTo(sorted));
  }

  [Test]
  public void FilesOfAMacAndHiddenOnes_AreNoPages() {
    Assert.That(ComicArchiveFile.FromBytes(_Fixture("mac.cbz")).PageNames, Is.EqualTo(new[] { "CaptainScience#1_01.jpg", "CaptainScience#1_02.jpg" }));
    Assert.That(ComicArchiveFile.FromBytes(_Zip(("a/.hidden.png", [1]), ("a/b.PNG", [1]), ("a/c.txt", [1]))).PageNames, Is.EqualTo(new[] { "a/b.PNG" }));
  }

  [TestCase("science.cbz"), TestCase("science.cbt"), TestCase("science.cb7"), TestCase("science.cbr")]
  public void Information_ComesWithEveryPage(string name) {
    var book = ComicArchiveFile.FromBytes(_Fixture(name));
    Assert.That(book.Information["Series"], Is.EqualTo("Captain Science"));
    Assert.That(book.Information["Number"], Is.EqualTo("1"));
    Assert.That(book.Information, Does.Not.ContainKey("Pages"));
    for (var i = 0; i < 5; ++i)
      Assert.That(ComicArchiveFile.ToRawImage(book, i).Metadata!.TextEntries!.Single(static t => t.Keyword == "ComicInfo.Series").Text, Is.EqualTo("Captain Science"));
  }

  [Test]
  public void DamagedInformation_DoesNotKeepThePagesFromBeingRead() {
    foreach (var information in new[] { "<ComicInfo><Title>", "", "<Other><Title>a</Title></Other>", "<!DOCTYPE a [<!ENTITY b 'c'>]><ComicInfo><Title>&b;</Title></ComicInfo>" }) {
      var book = ComicArchiveFile.FromBytes(_Zip(("ComicInfo.xml", Encoding.UTF8.GetBytes(information)), ("1.png", [1])));
      Assert.That(book.Information, Is.Empty, information);
      Assert.That(book.GetPageData(0), Is.EqualTo(new byte[] { 1 }));
    }
  }

  [TestCase("science.cbz", "Zip", 5), TestCase("science.cbr", "Rar", 5), TestCase("made-ppmd.cb7", "SevenZip", 3), TestCase("made-plain.cbt", "Tar", 3)]
  public void ReadImageInfo_AgreesWithThePicture(string name, string kind, int pages) {
    var info = ComicArchiveFile.ReadImageInfo(_Fixture(name))!.Value;
    var first = ComicArchiveFile.ToRawImage(ComicArchiveFile.FromBytes(_Fixture(name)));
    Assert.That((info.Width, info.Height, info.FrameCount, info.Compression), Is.EqualTo((first.Width, first.Height, pages, kind)));
  }

  [Test]
  public void ReadImageInfo_OfOtherFiles_IsNull() {
    Assert.That(ComicArchiveFile.ReadImageInfo([]), Is.Null);
    Assert.That(ComicArchiveFile.ReadImageInfo(new byte[1000]), Is.Null);
    Assert.That(ComicArchiveFile.ReadImageInfo(_Fixture("empty.cbz")), Is.Null);
    Assert.That(ComicArchiveFile.ReadImageInfo(_Fixture("ace-solid.cba")), Is.Null, "pages that are no pictures");
  }

  #endregion

  #region refusals

  [TestCase("made-encrypted.cbz"), TestCase("made-encrypted.cb7"), TestCase("rar4-encrypted.cbr"), TestCase("rar5-encrypted.cbr"), TestCase("ace-encrypted.cba")]
  public void EncryptedPages_AreRefusedByName(string name) {
    var book = ComicArchiveFile.FromBytes(_Fixture(name));
    var failures = Enumerable.Range(0, book.PageNames.Count).Select(i => {
      try {
        book.GetPageData(i);
        return null;
      } catch (NotSupportedException failure) {
        return failure.Message;
      }
    }).OfType<string>().ToList();
    Assert.That(failures, Is.Not.Empty);
    Assert.That(failures, Has.All.Contains("encrypt"));
  }

  [TestCase("made-deflate64.cbz"), TestCase("made-ppmd.cbz")]
  public void PackingsThatAreRare_AreReadOrRefusedByName(string name) {
    var book = ComicArchiveFile.FromBytes(_Fixture(name));
    if (name.Contains("ppmd"))
      Assert.That(() => book.GetPageData(0), Throws.InstanceOf<NotSupportedException>());
    else
      Assert.That(book.GetPageData(0), Is.EqualTo(ComicArchiveFile.FromBytes(_Fixture("made-copy.cbz")).GetPageData(0)));
  }

  [Test]
  public void Volumes_AreRefused() {
    // The flag of a RAR 4 archive that is one of several, in a header whose checksum is right.
    var data = _Fixture("rar393-ppm.cbr");
    data[10] |= 1;
    var check = (ushort)System.IO.Hashing.Crc32.HashToUInt32(data.AsSpan(9, 11));
    (data[7], data[8]) = ((byte)check, (byte)(check >> 8));
    Assert.That(() => ComicArchiveFile.FromBytes(data), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("volumes"));
  }

  [Test]
  public void ArchivesWithoutPictures_AreNoBooks() {
    Assert.That(() => ComicArchiveFile.FromBytes(_Fixture("empty.cbz")), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => ComicArchiveFile.FromBytes(_Zip(("a.txt", [1]))), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => ComicArchiveFile.FromBytes([]), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => ComicArchiveFile.FromBytes(new byte[4096]), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void ABookInABook_IsNoPage() {
    var inner = ComicArchiveFile.ToBytes(ComicArchiveFile.FromRawImage(_Picture(4, 4)));
    var book = ComicArchiveFile.FromBytes(_Zip(("1.png", inner)));
    Assert.That(() => ComicArchiveFile.ToRawImage(book), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void SizesThatCannotBe_AreRefusedBeforeMemoryIsTaken() {
    // A ZIP of one page that claims to hold two thousand million bytes.
    var data = _Zip(("1.png", new byte[100]));
    var directory = data.AsSpan().LastIndexOf("PK\x1\x2"u8);
    BitConverter.TryWriteBytes(data.AsSpan(directory + 24), 2_000_000_000);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.That(() => ComicArchiveFile.FromBytes(data).GetPageData(0), Throws.InstanceOf<InvalidDataException>());
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(10_000_000));
  }

  private static IEnumerable<string> _Small() => _Books().Concat(["made-encrypted.cb7", "made-encrypted.cbz", "rar4-encrypted.cbr", "rar5-encrypted.cbr", "ace-encrypted.cba"]).Where(static n => new FileInfo(Path.Combine(_folder, n)).Length < 24_000);

  [TestCaseSource(nameof(_Small))]
  public void DamagedBooks_AreReadOrRefused(string name) {
    var good = _Fixture(name);
    var random = new Random(name.Length);
    for (var n = 0; n < 60; ++n) {
      var data = good[..];
      if (n < 20)
        data = data[..random.Next(data.Length)];
      else
        for (var i = 0; i < 1 + n % 4; ++i)
          data[n % 2 == 0 ? random.Next(Math.Min(200, data.Length)) : random.Next(data.Length)] = (byte)random.Next(256);

      try {
        var book = ComicArchiveFile.FromBytes(data);
        for (var i = 0; i < book.PageNames.Count; ++i)
          try {
            book.GetPageData(i);
          } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) { }
      } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) { }
    }
  }

  [TestCase("rar155-solid.cbr"), TestCase("rar393-ppm.cbr"), TestCase("rar5-delta.cbr"), TestCase("ace-picture.cba"), TestCase("made-lzma.cb7"), TestCase("made-deflate.cbz")]
  public void PagesWithAWrongChecksum_AreRefused(string name) {
    var data = _Fixture(name);
    data[data.Length / 2] ^= 0x10;
    Assert.That(() => {
      var book = ComicArchiveFile.FromBytes(data);
      for (var i = 0; i < book.PageNames.Count; ++i)
        book.GetPageData(i);
    }, Throws.InstanceOf<InvalidDataException>());
  }

  #endregion

  #region writing

  [TestCase(ComicArchiveKind.Zip, PixelFormat.Rgb24, 1), TestCase(ComicArchiveKind.Zip, PixelFormat.Rgba32, 12), TestCase(ComicArchiveKind.Zip, PixelFormat.Gray8, 3), TestCase(ComicArchiveKind.Tar, PixelFormat.Rgb24, 2), TestCase(ComicArchiveKind.Tar, PixelFormat.Gray8, 1)]
  public void WrittenBooks_ReadBackWithoutLoss(ComicArchiveKind kind, PixelFormat format, int count) {
    var pages = Enumerable.Range(0, count).Select(i => _Picture(1 + i * 7, 1 + i * 5, format, i)).ToList();
    var data = ComicArchiveFile.ToBytes(ComicArchiveFile.FromPages(pages, kind: kind));
    var book = ComicArchiveFile.FromBytes(data);
    Assert.That(book.Kind, Is.EqualTo(kind));
    Assert.That(ComicArchiveFile.ImageCount(book), Is.EqualTo(count));
    for (var i = 0; i < count; ++i) {
      var page = ComicArchiveFile.ToRawImage(book, i);
      Assert.That((page.Width, page.Height), Is.EqualTo((pages[i].Width, pages[i].Height)));
      Assert.That(page.ToRgba32(), Is.EqualTo(pages[i].ToRgba32()));
    }

    Assert.That(ComicArchiveFile.ToBytes(ComicArchiveFile.FromPages(pages, kind: kind)), Is.EqualTo(data), "the same pages make the same bytes");
  }

  [Test]
  public void WrittenInformation_IsInTheOrderOfTheSchema_AndComesBack() {
    var fields = new Dictionary<string, string> { ["Number"] = "1½", ["Title"] = "Ä & <b> \u0001 😀", ["Unknown"] = "x", ["Writer"] = "A, B", ["PageCount"] = "99", ["GTIN"] = "978" };
    var data = ComicArchiveFile.ToBytes(ComicArchiveFile.FromPages([_Picture(3, 4), _Picture(5, 6)], fields));
    using (var archive = new ZipArchive(new MemoryStream(data))) {
      Assert.That(archive.Entries.Select(static e => e.FullName), Is.EqualTo(new[] { "ComicInfo.xml", "001.png", "002.png" }));
      using var stream = archive.Entries[0].Open();
      var root = XDocument.Load(stream).Root!;
      Assert.That(root.Elements().Select(static e => e.Name.LocalName), Is.EqualTo(new[] { "Title", "Number", "Writer", "PageCount", "Pages", "GTIN" }));
      Assert.That(root.Element("PageCount")!.Value, Is.EqualTo("2"));
      var page = root.Element("Pages")!.Elements("Page").Last();
      Assert.That((page.Attribute("Image")!.Value, page.Attribute("ImageWidth")!.Value, page.Attribute("ImageHeight")!.Value, page.Attribute("ImageSize")!.Value), Is.EqualTo(("1", "5", "6", archive.Entries[2].Length.ToString())));
    }

    var book = ComicArchiveFile.FromBytes(data);
    Assert.That(book.Information, Is.EquivalentTo(new Dictionary<string, string> { ["Title"] = "Ä & <b>  😀", ["Number"] = "1½", ["Writer"] = "A, B", ["PageCount"] = "2", ["GTIN"] = "978" }));

    // And the texts of a page make the same book again.
    Assert.That(ComicArchiveFile.FromRawImage(ComicArchiveFile.ToRawImage(book)).Information["Title"], Is.EqualTo("Ä & <b>  😀"));
  }

  [Test]
  public void PictureFiles_BecomePagesAsTheyAre() {
    var source = ComicArchiveFile.FromBytes(_Fixture("science.cbr"));
    byte[][] files = [source.GetPageData(0), ComicArchiveFile.FromRawImage(_Picture(3, 2)).GetPageData(0)];
    foreach (var kind in new[] { ComicArchiveKind.Zip, ComicArchiveKind.Tar }) {
      var book = ComicArchiveFile.FromBytes(ComicArchiveFile.ToBytes(ComicArchiveFile.FromPageData(files, source.Information, kind)));
      Assert.That(book.PageNames, Is.EqualTo(new[] { "001.jpg", "002.png" }));
      Assert.That(new[] { book.GetPageData(0), book.GetPageData(1) }, Is.EqualTo(files));
      Assert.That(book.Information["Series"], Is.EqualTo("Captain Science"));
    }

    Assert.That(() => ComicArchiveFile.FromPageData([files[0], "no picture at all"u8.ToArray()]), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("Page 2"));
    Assert.That(() => ComicArchiveFile.FromPageData([_Fixture("science.cbz")]), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => ComicArchiveFile.FromPageData([]), Throws.ArgumentException);
  }

  [Test]
  public void TextsOfAPage_StayInItsPng_AndThoseOfTheBookDoNot() {
    var book = ComicArchiveFile.FromRawImage(_Picture(2, 2, texts: [new("Author", "me"), new("ComicInfo.Series", "S")]));
    Assert.That(Hawkynt.FileFormats.Images.FormatRegistry.Read(book.GetPageData(0))!.Metadata!.TextEntries!.Select(static t => t.Keyword), Is.EqualTo(new[] { "Author" }));
    Assert.That(book.Information["Series"], Is.EqualTo("S"));
  }

  [TestCase("science.cbr"), TestCase("science.cb7"), TestCase("ace-solid.cba")]
  public void BooksOfOtherArchives_BecomeZipWithEveryFileAsItIs(string name) {
    var source = ComicArchiveFile.FromBytes(_Fixture(name));
    using var archive = new ZipArchive(new MemoryStream(ComicArchiveFile.ToBytes(source)));
    var files = archive.Entries.Select(static e => {
      using var stream = e.Open();
      var data = new MemoryStream();
      stream.CopyTo(data);
      return (e.FullName, (int)data.Length, Convert.ToHexStringLower(MD5.HashData(data.ToArray())));
    });
    Assert.That(files, Is.EquivalentTo(_Expected()[name]));
    Assert.That(ComicArchiveFile.FromBytes(ComicArchiveFile.ToBytes(source, ComicArchiveKind.Tar)).PageNames, Is.EqualTo(source.PageNames));
  }

  [Test]
  public void BooksOfWrittenKinds_StayAsTheyAre() {
    foreach (var name in new[] { "science.cbz", "science.cbt", "made-xz.cbt" })
      Assert.That(ComicArchiveFile.ToBytes(ComicArchiveFile.FromBytes(_Fixture(name))), Is.EqualTo(_Fixture(name)), name);
  }

  [Test]
  public void WrittenTar_IsReadByOthers() {
    using var reader = new TarReader(new MemoryStream(ComicArchiveFile.ToBytes(ComicArchiveFile.FromRawImage(_Picture(9, 9), ".cbt"))));
    Assert.That(reader.GetNextEntry()!.Name, Is.EqualTo("ComicInfo.xml"));
    Assert.That(reader.GetNextEntry()!.Name, Is.EqualTo("001.png"));
    Assert.That(reader.GetNextEntry(), Is.Null);
  }

  [Test]
  public void KindsThatAreNotWritten_AreRefused() {
    foreach (var extension in new[] { ".cbr", ".cb7", ".cba" })
      Assert.That(() => ComicArchiveFile.FromRawImage(_Picture(1, 1), extension), Throws.InstanceOf<NotSupportedException>().With.Message.Contains(extension));
    Assert.That(() => ComicArchiveFile.FromPages([_Picture(1, 1)], kind: ComicArchiveKind.Rar), Throws.InstanceOf<NotSupportedException>());
    Assert.That(() => ComicArchiveFile.FromPages([]), Throws.ArgumentException);
  }

  #endregion

  private static byte[] _Zip(params (string Name, byte[] Data)[] files) {
    using var result = new MemoryStream();
    using (var archive = new ZipArchive(result, ZipArchiveMode.Create, true))
      foreach (var (name, data) in files) {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(data);
      }

    return result.ToArray();
  }
}
