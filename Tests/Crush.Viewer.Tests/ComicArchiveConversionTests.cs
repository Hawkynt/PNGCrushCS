using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>Comic books in the viewer.</summary>
[TestFixture]
public sealed class ComicArchiveConversionTests {

  [TestCase("science.cbz")]
  [TestCase("science.cbr")]
  public void ConvertBatch_BookToAndFromPngTiffAndJpeg(string name) {
    using var scratch = new ScratchFolder("batch-" + name);
    var entry = FormatRegistry.GetEntry(ImageFormat.ComicArchive)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a book, which is listed and opens at its first page.
    var book = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    Assert.That(FolderModel.IsReadable(book), Is.True);
    var first = FormatRegistry.Read(book)!;

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to pictures, then one of them is that page.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([book], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      Assert.That(target.GetFiles().Select(f => FormatRegistry.Read(f)!).Any(p => p.Width == first.Width && p.Height == first.Height && (format == ImageFormat.Jpeg || p.ToRgb24().AsSpan().SequenceEqual(first.ToRgb24()))), Is.True, format.ToString());

      foreach (var picture in target.GetFiles()) {
        // And when a picture is converted to a book, then that shows the same picture.
        var shown = FormatRegistry.Read(picture)!;
        var books = scratch.Sub("from-" + Path.GetFileNameWithoutExtension(picture.Name) + format);
        results = ConversionService.ConvertBatch([picture], entry, books, overwrite: true);
        Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
        var written = books.GetFiles().Single();
        Assert.That(written.Extension, Is.EqualTo(".cbz"));
        Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.ComicArchive));
        Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(shown.ToRgb24()), format.ToString());
      }
    }
  }
}
