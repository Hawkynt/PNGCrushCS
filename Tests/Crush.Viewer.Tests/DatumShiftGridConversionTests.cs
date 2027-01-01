using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>NTv2, VDatum, NADCON and geoid grids in the viewer.</summary>
[TestFixture]
public sealed class DatumShiftGridConversionTests {

  [TestCase(ImageFormat.Ntv2Grid, "pvhpgn.gsb", 4)]
  [TestCase(ImageFormat.VdatumGrid, "hydroc1.gtx", 1)]
  [TestCase(ImageFormat.NadconGrid, "pvhpgn.los", 1)]
  [TestCase(ImageFormat.NadconGrid, "vertcone-excerpt.94", 1)]
  [TestCase(ImageFormat.NoaaBGrid, "nadcon5.nad83_2007.nad83_2011.prvi.lat.trn.20160901.b", 1)]
  [TestCase(ImageFormat.BynGrid, "cgg2013ai08_reduced.byn", 1)]
  [TestCase(ImageFormat.IsgGrid, "Madeira_2015_GEOMAD_gravG_20210203.isg", 1)]
  public void ConvertBatch_ShiftGridToAndFromPngTiffAndJpeg(ImageFormat kind, string name, int pictures) {
    using var scratch = new ScratchFolder("batch-" + kind);
    var entry = FormatRegistry.GetEntry(kind)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given a real grid, which is listed and opens as grey pictures of its shifts.
    var grid = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    Assert.That(FolderModel.IsReadable(grid), Is.True);
    var shifts = FormatRegistry.Read(grid)!;
    Assert.That(entry.ReadImageInfo!(File.ReadAllBytes(grid.FullName))!.Value.FrameCount, Is.EqualTo(pictures));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When it is converted to a picture, then the picture shows the grid.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([grid], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var picture = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      var shown = FormatRegistry.Read(picture)!.ToRgb24();
      if (format != ImageFormat.Jpeg)
        Assert.That(shown, Is.EqualTo(shifts.ToRgb24()), format.ToString());

      // And when that picture is converted to a grid, then the grid draws the same picture.
      var grids = scratch.Sub("from-" + format);
      results = ConversionService.ConvertBatch([picture], entry, grids, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var written = grids.GetFiles().Single();
      Assert.That(written.Extension, Is.EqualTo(entry.PrimaryExtension));
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(kind));
      var again = FormatRegistry.Read(written)!;
      Assert.That((again.Width, again.Height), Is.EqualTo((shifts.Width, shifts.Height)));
      if (format != ImageFormat.Jpeg)
        Assert.That(again.ToRgb24(), Is.EqualTo(shifts.ToRgb24()), format.ToString());
    }
  }
}
