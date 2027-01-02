using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.DatumShiftGrid.Tests;

/// <summary>VDatum grids have no signature and share <c>.gtx</c> with the textures of the Wii U.</summary>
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
  public void RealGrids_AreDetected(string name, ImageFormat expected) {
    var file = _Fixture(name);
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(expected));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName)), Is.EqualTo(expected));
    Assert.That(FormatRegistry.Read(file), Is.Not.Null);
  }

  [Test]
  public void OtherFilesUnderTheNames_AreNotTaken([Values(".gtx", ".gsb")] string extension) {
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
      }
    } finally {
      directory.Delete(true);
    }
  }
}
