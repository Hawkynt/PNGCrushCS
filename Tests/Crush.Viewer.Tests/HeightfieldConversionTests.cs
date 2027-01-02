using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>Terragen, Leveller and HF2 heightfields in the viewer.</summary>
[TestFixture]
public sealed class HeightfieldConversionTests {

  [TestCase(ImageFormat.Terragen, "terragen-float32.ter")]
  [TestCase(ImageFormat.Leveller, "leveller-ter6test.ter")]
  [TestCase(ImageFormat.Hf2, "gdal-degrees.hfz")]
  public void ConvertBatch_HeightfieldToAndFromPngTiffAndJpeg(ImageFormat kind, string name) {
    using var scratch = new ScratchFolder("batch-" + kind);
    var entry = FormatRegistry.GetEntry(kind)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a heightfield, which is listed and opens as a grey picture of its heights.
    var grid = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    Assert.That(FolderModel.IsReadable(grid), Is.True);
    var heights = FormatRegistry.Read(grid)!;

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows the heights.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([grid], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      var shown = FormatRegistry.Read(picture)!.ToRgb24();
      if (format != ImageFormat.Jpeg)
        Assert.That(shown, Is.EqualTo(heights.ToRgb24()), format.ToString());

      // And when that picture is converted to a heightfield, then that draws the same picture.
      var grids = scratch.Sub("from-" + format);
      results = ConversionService.ConvertBatch([picture], entry, grids, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = grids.GetFiles().Single();
      Assert.That(written.Extension, Is.EqualTo(entry.PrimaryExtension));
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(kind));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((heights.Width, heights.Height)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(heights.ToRgb24()), format.ToString());
    }
  }
}
