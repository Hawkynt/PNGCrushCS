using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.DatumShiftGrid.Tests;

/// <summary>VDatum, NADCON 5 and BYN grids have no signature; VDatum shares <c>.gtx</c> with textures of the Wii U, NADCON <c>.geo</c> with GeoPaint.</summary>
[TestFixture]
[Category("Unit")]
public sealed class DatumShiftGridDetectionTests {

  private static FileInfo _Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "DatumShiftGridFixtures", name));

  [TestCase("hydroc1.gtx", ImageFormat.VdatumGrid)]
  [TestCase("test_nodata.gtx", ImageFormat.VdatumGrid)]
  [TestCase("nkgrf03vel_realigned_z_extract.gtx", ImageFormat.VdatumGrid)]
  [TestCase("test_ntv2_be.gsb", ImageFormat.Ntv2Grid)]
  [TestCase("test_ntv2_le.gsb", ImageFormat.Ntv2Grid)]
  [TestCase("pvhpgn.gsb", ImageFormat.Ntv2Grid)]
  [TestCase("pvhpgn.los", ImageFormat.NadconGrid)]
  [TestCase("pvhpgn.las", ImageFormat.NadconGrid)]
  [TestCase("haw93-excerpt.geo", ImageFormat.NadconGrid)]
  [TestCase("vertcone-excerpt.94", ImageFormat.NadconGrid)]
  [TestCase("nadcon5.nad83_2007.nad83_2011.prvi.lat.trn.20160901.b", ImageFormat.NoaaBGrid)]
  [TestCase("guvd63.guvd04.guam.trn.b", ImageFormat.NoaaBGrid)]
  [TestCase("cgg2013ai08_reduced.byn", ImageFormat.BynGrid)]
  [TestCase("test_invalid_header_bytes.byn", ImageFormat.BynGrid)]
  [TestCase("written-int32-little.err", ImageFormat.BynGrid)]
  [TestCase("test.isg", ImageFormat.IsgGrid)]
  [TestCase("Madeira_2015_GEOMAD_gravG_20210203.isg", ImageFormat.IsgGrid)]
  [TestCase("Ghana_2017_GGG2017_gravG_20220616.isg", ImageFormat.IsgGrid)]
  [TestCase("macas-excerpt.isg", ImageFormat.IsgGrid)]
  [TestCase("test.b", ImageFormat.NoaaBGrid)]
  [TestCase("test_little_endian.b", ImageFormat.NoaaBGrid)]
  public void RealGrids_AreDetected(string name, ImageFormat expected) {
    var file = _Fixture(name);
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(expected));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName)), Is.EqualTo(expected));
    Assert.That(FormatRegistry.Read(file), Is.Not.Null);
  }

  [Test]
  public void OtherFilesUnderTheNames_AreNotTaken([Values(".gtx", ".gsb", ".los", ".las", ".geo", ".94", ".b", ".byn", ".err", ".isg")] string extension) {
    var directory = Directory.CreateTempSubdirectory("shift");
    try {
      var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 192).Select(static i => (byte)(i * 5)).ToArray() };
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp, ImageFormat.Gtx }) {
        var file = new FileInfo(Path.Combine(directory.FullName, format + extension));
        File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
        var data = File.ReadAllBytes(file.FullName);
        Assert.That(() => VdatumGridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
        Assert.That(() => Ntv2GridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
        Assert.That(() => NadconGridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
        Assert.That(() => NoaaBGridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
        Assert.That(() => BynGridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
        Assert.That(() => IsgGridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
      }
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  public void GeoPaint_KeepsItsExtension() {
    var file = new FileInfo(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".geo"));
    try {
      var picture = new RawImage { Width = 640, Height = 720, Format = PixelFormat.Gray8, PixelData = Enumerable.Range(0, 640 * 720).Select(static i => (byte)(i / 7 % 2 * 255)).ToArray() };
      File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, ImageFormat.GeoPaint)!);
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.GeoPaint));
    } finally {
      file.Delete();
    }
  }
}
