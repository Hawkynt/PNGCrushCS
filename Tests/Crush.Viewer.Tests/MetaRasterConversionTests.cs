using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>Rasters of the Meta Raster Format in the viewer.</summary>
[TestFixture]
public sealed class MetaRasterConversionTests {

  [TestCase("gdal-png.mrf")]
  [TestCase("gdal-lerc-v1.mrf")]
  [TestCase("onearth-paletted.mrf")]
  public void ConvertBatch_MetaRasterToAndFromPngTiffAndJpeg(string name) {
    using var scratch = new ScratchFolder("batch-" + name);
    var entry = FormatRegistry.GetEntry(ImageFormat.MetaRaster)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a real raster with index and tiles beside it, which is listed and opens.
    var raster = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    Assert.That(FolderModel.IsReadable(raster), Is.True);
    var image = FormatRegistry.Read(raster)!;

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows the raster.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([raster], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(static f => f.Name.Length).ThenBy(static f => f.Name).First();
      var shown = FormatRegistry.Read(picture)!;
      if (format != ImageFormat.Jpeg)
        Assert.That(shown.ToRgba32(), Is.EqualTo(image.ToRgba32()), format.ToString());

      // And when that picture is converted to a raster, then header, index and tiles are written and draw the same picture.
      var rasters = scratch.Sub("from-" + format);
      results = ConversionService.ConvertBatch([picture], entry, rasters, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      Assert.That(rasters.GetFiles(), Has.Length.EqualTo(3));
      var written = rasters.GetFiles("*.mrf").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.MetaRaster));
      Assert.That(FormatRegistry.Read(written)!.ToRgba32(), Is.EqualTo(shown.ToRgba32()), format.ToString());
    }
  }
}
