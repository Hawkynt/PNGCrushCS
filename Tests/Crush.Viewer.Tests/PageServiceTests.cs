using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>Reading the pages out of a multi-page file, and writing each one to its own file.</summary>
[TestFixture]
public sealed class PageServiceTests {

  private static FileInfo _TwoPageIcon(ScratchFolder scratch)
    => ViewerTestPictures.WriteIcon(
      scratch.Directory,
      "pair.ico",
      [
        ViewerTestPictures.PngBytes(16, 16, 0, 0, 255),
        ViewerTestPictures.PngBytes(32, 32, 255, 0, 0),
      ],
      [(16, 16), (32, 32)]);

  [Test]
  public void PageCount_AnIconHoldingTwoPictures_SaysTwo() {
    using var scratch = new ScratchFolder("ico-count");
    var icon = _TwoPageIcon(scratch);
    var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromFile(icon));

    Assert.That(entry?.Name, Is.Not.Null);
    Assert.That(PageService.PageCount(icon, entry), Is.EqualTo(2));
  }

  [Test]
  public void PageCount_AnOrdinarySinglePictureFile_SaysOne() {
    using var scratch = new ScratchFolder("png-count");
    var png = ViewerTestPictures.WritePng(scratch.Directory, "one.png", 4, 4, 0, 0, 0);
    var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromFile(png));

    Assert.That(PageService.PageCount(png, entry), Is.EqualTo(1));
  }

  [Test]
  public void LoadPage_HandsBackThePageThatWasAskedFor() {
    using var scratch = new ScratchFolder("ico-page");
    var icon = _TwoPageIcon(scratch);
    var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromFile(icon));

    var first = PageService.LoadPage(icon, entry, 0);
    var second = PageService.LoadPage(icon, entry, 1);

    Assert.That(first, Is.Not.Null);
    Assert.That(second, Is.Not.Null);
    Assert.That((first!.Width, first.Height), Is.EqualTo((16, 16)));
    Assert.That((second!.Width, second.Height), Is.EqualTo((32, 32)));
  }

  [Test]
  public void ExtractPages_WritesEveryPageToItsOwnNumberedFile() {
    using var scratch = new ScratchFolder("ico-extract");
    var icon = _TwoPageIcon(scratch);
    var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromFile(icon));
    var destination = scratch.Sub("pages");

    var results = PageService.ExtractPages(icon, entry, FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);

    Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    Assert.That(results, Has.Exactly(2).Items);

    destination.Refresh();
    var written = destination.GetFiles().OrderBy(f => f.Name).ToArray();
    Assert.That(written.Select(f => f.Name), Is.EqualTo(new[] { "pair.01.png", "pair.02.png" }));

    // The pages come out in their own order and are the pictures that went in, not one of them twice.
    var sizes = written.Select(f => FormatRegistry.Read(f)!).Select(i => (i.Width, i.Height)).ToArray();
    Assert.That(sizes, Is.EqualTo(new[] { (16, 16), (32, 32) }));
  }

  [Test]
  public void ExtractPages_ATitleMakerExecutable_WritesItsFourDisplaysInOrder() {
    using var scratch = new ScratchFolder("titlemaker-extract");
    FileFormat.TitleMaker.TitleMakerDisplay[] displays = [
      FileFormat.TitleMaker.TitleMakerDisplay.Vga, FileFormat.TitleMaker.TitleMakerDisplay.Ega,
      FileFormat.TitleMaker.TitleMakerDisplay.Cga, FileFormat.TitleMaker.TitleMakerDisplay.EgaMonochrome,
    ];
    var rasters = displays.Select(static (d, n) => {
      var colors = FileFormat.TitleMaker.TitleMakerDisplays.MaximumColors(d);
      var width = FileFormat.TitleMaker.TitleMakerDisplays.Width(d);
      var height = FileFormat.TitleMaker.TitleMakerDisplays.Height(d);
      var pixels = new byte[width * height];
      for (var i = 0; i < pixels.Length; ++i)
        pixels[i] = (byte)((i / 7 + n) % colors);
      var palette = new byte[colors * 3];
      for (var i = 0; i < palette.Length; ++i)
        palette[i] = (byte)(i * 15 + n * 40);
      return new RawImage { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = colors };
    }).ToArray();
    var stub = new byte[256];
    stub[0] = (byte)'M';
    stub[1] = (byte)'Z';
    var title = new FileInfo(Path.Combine(scratch.Directory.FullName, "title.exe"));
    File.WriteAllBytes(title.FullName, FileFormat.TitleMaker.TitleMakerWriter.Create(stub, rasters));
    var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromFile(title));
    var destination = scratch.Sub("pages");

    Assert.That(entry?.Format, Is.EqualTo(ImageFormat.TitleMaker));
    Assert.That(PageService.PageCount(title, entry), Is.EqualTo(4));
    var results = PageService.ExtractPages(title, entry, FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);

    Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    destination.Refresh();
    var written = destination.GetFiles().OrderBy(f => f.Name).ToArray();
    Assert.That(written.Select(f => f.Name), Is.EqualTo(new[] { "title.01.png", "title.02.png", "title.03.png", "title.04.png" }));
    for (var i = 0; i < 4; ++i)
      Assert.That(FormatRegistry.Read(written[i])!.ToRgba32(), Is.EqualTo(rasters[i].ToRgba32()), displays[i].ToString());
  }

  [Test]
  public void ExtractPages_WhenAPageFileIsAlreadyThereAndOverwritingIsOff_RefusesThatPageOnly() {
    using var scratch = new ScratchFolder("ico-extract-refuse");
    var icon = _TwoPageIcon(scratch);
    var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromFile(icon));
    var destination = scratch.Sub("pages");
    var occupied = Path.Combine(destination.FullName, "pair.01.png");
    File.WriteAllText(occupied, "in the way");

    var results = PageService.ExtractPages(icon, entry, FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: false);

    Assert.That(results, Has.Exactly(2).Items);
    Assert.That(results[0].Succeeded, Is.False);
    Assert.That(results[0].Message, Does.Contain("already there"));
    Assert.That(results[1].Succeeded, Is.True, results[1].Message);
    Assert.That(File.ReadAllText(occupied), Is.EqualTo("in the way"));
  }

  [Test]
  public void ExtractPages_ASinglePictureFile_WritesOnePage() {
    using var scratch = new ScratchFolder("png-extract");
    var png = ViewerTestPictures.WritePng(scratch.Directory, "one.png", 5, 3, 9, 8, 7);
    var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromFile(png));
    var destination = scratch.Sub("pages");

    var results = PageService.ExtractPages(png, entry, FormatRegistry.GetEntry(ImageFormat.Bmp)!, destination, overwrite: true);

    Assert.That(results, Has.Exactly(1).Items);
    Assert.That(results[0].Succeeded, Is.True, results[0].Message);
    destination.Refresh();
    Assert.That(destination.GetFiles().Single().Name, Is.EqualTo("one.01.bmp"));
  }

  [Test]
  public void AssemblyUnavailable_StaysTrueOnlyWhileNoFormatCanBeHandedSeveralPictures() {
    // The ribbon shows this as the disabled "Assemble pages…" button's tooltip. It is a claim about
    // the format layer, not about the viewer, so it has to fail the day that layer grows the
    // counterpart it names — otherwise the button stays greyed out long after the reason is gone.
    Assert.That(PageService.AssemblyUnavailable, Does.Contain("IMultiImageFileFormat"));

    var multiImage = typeof(IMultiImageFileFormat<>);
    var writesSeveral = multiImage
      .GetMethods()
      .Where(m => m.GetParameters().Any(p => typeof(System.Collections.IEnumerable).IsAssignableFrom(p.ParameterType)))
      .Select(m => m.Name)
      .ToArray();

    Assert.That(
      writesSeveral,
      Is.Empty,
      "IMultiImageFileFormat now takes a list of pictures, so 'Assemble pages…' can be built and enabled");
  }

  [Test]
  public void PageCache_HandsBackTheSamePagesAsReadingThemOneAtATime() {
    using var scratch = new ScratchFolder("page-cache");
    var icon = _TwoPageIcon(scratch);
    var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromFile(icon));
    var cache = new PageCache();

    // The first turn decodes every page in one pass; the turns after it are answered from it.
    _ = cache.Load(icon, entry, 0, long.MaxValue);

    for (var page = 0; page < 2; ++page) {
      var single = PageService.LoadPage(icon, entry, page)!;
      var cached = cache.Load(icon, entry, page, long.MaxValue)!;
      Assert.That((cached.Width, cached.Height, cached.Format), Is.EqualTo((single.Width, single.Height, single.Format)), $"page {page}");
      Assert.That(cached.PixelData, Is.EqualTo(single.PixelData), $"page {page}");
    }

    Assert.That(ReferenceEquals(cache.Load(icon, entry, 1, long.MaxValue), cache.Load(icon, entry, 1, long.MaxValue)), Is.True, "kept, not read again");
  }

  [Test]
  public void PageCache_KeepsNothingPastItsBudget() {
    using var scratch = new ScratchFolder("page-cache-budget");
    var icon = _TwoPageIcon(scratch);
    var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromFile(icon));
    var cache = new PageCache();

    _ = cache.Load(icon, entry, 0, budgetBytes: 1);

    var first = cache.Load(icon, entry, 1, budgetBytes: 1);
    var second = cache.Load(icon, entry, 1, budgetBytes: 1);
    Assert.That(first, Is.Not.Null);
    Assert.That(ReferenceEquals(first, second), Is.False, "read anew every time");
    Assert.That((second!.Width, second.Height), Is.EqualTo((32, 32)));
  }

  [Test]
  public void PageCache_WithNoBudget_ReadsPageByPage() {
    using var scratch = new ScratchFolder("page-cache-none");
    var icon = _TwoPageIcon(scratch);
    var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromFile(icon));
    var cache = new PageCache();

    var page = cache.Load(icon, entry, 1, budgetBytes: 0);
    Assert.That((page!.Width, page.Height), Is.EqualTo((32, 32)));
    Assert.That(ReferenceEquals(page, cache.Load(icon, entry, 1, budgetBytes: 0)), Is.False);
  }
}
