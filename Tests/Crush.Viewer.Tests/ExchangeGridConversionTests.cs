using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>GXF, GRASS ASCII and SIGDEM grids in the viewer.</summary>
[TestFixture]
public sealed class ExchangeGridConversionTests {

  [TestCase(ImageFormat.GxfGrid, "gdal-small2.gxf")]
  [TestCase(ImageFormat.GrassAsciiGrid, "written-alpha.asc")]
  [TestCase(ImageFormat.Sigdem, "written-gray16.sigdem")]
  public void ConvertBatch_ExchangeGridToAndFromPngTiffAndJpeg(ImageFormat kind, string name) {
    using var scratch = new ScratchFolder("batch-" + kind);
    var entry = FormatRegistry.GetEntry(kind)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a grid, which is listed and opens as a grey picture of its values.
    var grid = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    Assert.That(FolderModel.IsReadable(grid), Is.True);
    var values = FormatRegistry.Read(grid)!;

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows the values.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([grid], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      var shown = FormatRegistry.Read(picture)!.ToRgb24();
      if (format != ImageFormat.Jpeg)
        Assert.That(shown, Is.EqualTo(values.ToRgb24()), format.ToString());

      // And when that picture is converted to a grid, then that draws the same picture.
      var grids = scratch.Sub("from-" + format);
      results = ConversionService.ConvertBatch([picture], entry, grids, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = grids.GetFiles().Single(static f => f.Extension != ".prj");
      Assert.That(written.Extension, Is.EqualTo(entry.PrimaryExtension));
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(kind));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((values.Width, values.Height)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(values.ToRgb24()), format.ToString());
    }
  }
}
