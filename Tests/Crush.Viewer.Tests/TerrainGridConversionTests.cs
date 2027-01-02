using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>Binary Terrain and ZMap Plus grids in the viewer.</summary>
[TestFixture]
public sealed class TerrainGridConversionTests {

  [TestCase(ImageFormat.BinaryTerrain, "crater-excerpt.bt")]
  [TestCase(ImageFormat.ZMapGrid, "NStopo-excerpt.dat")]
  [TestCase(ImageFormat.ZMapGrid, "rms-gaps.dat")]
  public void ConvertBatch_TerrainGridToAndFromPngTiffAndJpeg(ImageFormat kind, string name) {
    using var scratch = new ScratchFolder("batch-" + kind);
    var entry = FormatRegistry.GetEntry(kind)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a real grid, which is listed and opens as a grey picture of its heights.
    var grid = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    Assert.That(FolderModel.IsReadable(grid), Is.True);
    var heights = FormatRegistry.Read(grid)!;

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows the grid.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([grid], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().Single();
      var shown = FormatRegistry.Read(picture)!.ToRgb24();
      if (format != ImageFormat.Jpeg)
        Assert.That(shown, Is.EqualTo(heights.ToRgb24()), format.ToString());

      // And when that picture is converted to a grid, then the grid draws the same picture.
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
