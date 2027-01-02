using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>MBTiles, GeoPackages and Esri tile packages in the viewer.</summary>
[TestFixture]
public sealed class TileSetConversionTests {

  [TestCase(ImageFormat.MbTiles, "gdal-byte.mbtiles")]
  [TestCase(ImageFormat.GeoPackage, "made-colours.gpkg")]
  [TestCase(ImageFormat.GeoPackage, "written-alpha16.gpkg")]
  [TestCase(ImageFormat.EsriCompactCache, "esri-usa.tpkx")]
  public void ConvertBatch_TileSetToAndFromPngTiffAndJpeg(ImageFormat kind, string name) {
    using var scratch = new ScratchFolder("batch-" + name);
    var entry = FormatRegistry.GetEntry(kind)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a tile set, which is listed and opens as the picture of its finest level.
    var tiles = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    Assert.That(FolderModel.IsReadable(tiles), Is.True);
    var level = FormatRegistry.Read(tiles)!;

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows that level.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([tiles], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      foreach (var picture in target.GetFiles()) {
        var shown = FormatRegistry.Read(picture)!;

        // And when that picture is converted to a tile set, then that draws the same picture.
        var sets = scratch.Sub("from-" + Path.GetFileNameWithoutExtension(picture.Name) + format);
        results = ConversionService.ConvertBatch([picture], entry, sets, overwrite: true);
        Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
        var written = sets.GetFiles().Single();
        Assert.That(written.Extension, Is.EqualTo(entry.PrimaryExtension));
        Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(kind));
        var again = FormatRegistry.Read(written)!;
        Assert.That((again.Width, again.Height), Is.EqualTo((shown.Width, shown.Height)));
        Assert.That(again.ToRgb24(), Is.EqualTo(shown.ToRgb24()), format.ToString());
      }

      Assert.That(target.GetFiles().Select(f => FormatRegistry.Read(f)!).Any(p => p.Width == level.Width && p.Height == level.Height && (format == ImageFormat.Jpeg || p.ToRgb24().AsSpan().SequenceEqual(level.ToRgb24()))), Is.True, format.ToString());
    }
  }
}
