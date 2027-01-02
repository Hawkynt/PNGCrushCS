using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mrf;
using Hawkynt.FileFormats.Images;

namespace FileFormat.MetaRaster.Tests;

/// <summary>Meta Raster Format files open with an identification; <c>.mrf</c> is shared with zgv's recursive bitmaps.</summary>
[TestFixture]
[Category("Unit")]
public sealed class MetaRasterDetectionTests {

  private static FileInfo _Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "MetaRasterFixtures", name));

  [TestCase("gdal-png.mrf", 20)]
  [TestCase("modis-quality.mrf", 2400)]
  [TestCase("onearth-paletted.mrf", 2048)]
  [TestCase("made-zstd-int16-1.mrf", 138)]
  public void Rasters_AreDetected(string name, int width) {
    var file = _Fixture(name);
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.MetaRaster));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName)), Is.EqualTo(ImageFormat.MetaRaster));
    Assert.That(FormatRegistry.Read(file)!.Width, Is.EqualTo(width));
  }

  [Test]
  public void OtherFilesUnderTheName_AreNotTaken() {
    var directory = Directory.CreateTempSubdirectory("mrf");
    try {
      var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 192).Select(static i => (byte)(i * 5)).ToArray() };
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp, ImageFormat.Mrf }) {
        var file = new FileInfo(Path.Combine(directory.FullName, format + ".mrf"));
        var data = format == ImageFormat.Mrf
          ? FormatIO.Encode<MrfFile>(new() { Width = 64, Height = 64, Format = PixelFormat.Indexed1, PixelData = new byte[512], Palette = [0, 0, 0, 255, 255, 255], PaletteCount = 2 })
          : FormatRegistry.Write(picture, format)!;
        File.WriteAllBytes(file.FullName, data);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
        Assert.That(() => MetaRasterReader.FromSpan(data), Throws.TypeOf<InvalidDataException>());
      }

      // All three files in one have the same extension, or are told by their content.
      var whole = new FileInfo(Path.Combine(directory.FullName, "archive.mrf"));
      File.Copy(_Fixture("written-tif.mrf.tar").FullName, whole.FullName);
      Assert.That(FormatRegistry.DetectFromFile(whole), Is.EqualTo(ImageFormat.MetaRaster));
      Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(whole.FullName)), Is.EqualTo(ImageFormat.MetaRaster));
      Assert.That(FormatRegistry.Read(whole)!.Width, Is.EqualTo(70));

      // An archive of something else, and a list of links that starts like a raster.
      var archive = MetaRasterWriter.ToBytes(MetaRasterFile.FromRawImage(picture));
      archive.AsSpan(512, 10).Fill((byte)' ');
      Assert.That(FormatRegistry.DetectFromBytes(archive), Is.Not.EqualTo(ImageFormat.MetaRaster));
      Assert.That(FormatRegistry.DetectFromBytes("<MRF_METADATA/> and so on, for as long as a header is."u8.ToArray()), Is.Not.EqualTo(ImageFormat.MetaRaster));
    } finally {
      directory.Delete(true);
    }
  }
}
