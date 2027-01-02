using System;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ExchangeGrid.Tests;

/// <summary>GXF may open with any text, and GRASS shares its names with the grids of Esri and the pictures of ImageMagick.</summary>
[TestFixture]
[Category("Unit")]
public sealed class ExchangeGridDetectionTests {

  private static FileInfo _Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "ExchangeGridFixtures", name));

  [TestCase("gdal-small.gxf", ImageFormat.GxfGrid, 4)]
  [TestCase("gdal-small2.gxf", ImageFormat.GxfGrid, 10)]
  [TestCase("baker-excerpt.gxf", ImageFormat.GxfGrid, 237)]
  [TestCase("written-plain.gxf", ImageFormat.GxfGrid, 4)]
  [TestCase("written-heights.asc", ImageFormat.GrassAsciiGrid, 3)]
  [TestCase("written-heights.sigdem", ImageFormat.Sigdem, 3)]
  public void Grids_AreDetected(string name, ImageFormat expected, int width) {
    var file = _Fixture(name);
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(expected));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName)), Is.EqualTo(expected));
    Assert.That(FormatRegistry.Read(file)!.Width, Is.EqualTo(width));
  }

  [Test]
  public void TextUnderASharedName_IsToldApartByItsFirstLines() {
    var directory = Directory.CreateTempSubdirectory("exchange");
    try {
      ImageFormat Detect(string extension, string text) {
        var file = new FileInfo(Path.Combine(directory.FullName, "a" + extension));
        File.WriteAllText(file.FullName, text, Encoding.ASCII);
        return FormatRegistry.DetectFromFile(file);
      }

      const string grass = "north:    4299000.00\nsouth:    4247000.00\neast:     528000.00\nwest:     500000.00\nrows:     1\ncols:     2\n1 2\n";
      Assert.That(Detect(".asc", grass), Is.EqualTo(ImageFormat.GrassAsciiGrid));
      Assert.That(Detect(".txt", grass), Is.EqualTo(ImageFormat.GrassAsciiGrid));
      Assert.That(Detect(".asc", "ncols 2\nnrows 1\nxllcorner 0\nyllcorner 0\ncellsize 1\n1 2\n"), Is.EqualTo(ImageFormat.ArcInfoAsciiGrid));
      Assert.That(Detect(".txt", "# ImageMagick pixel enumeration: 1,1,255,gray\n0,0: (5)  #050505  gray(5)\n"), Is.EqualTo(ImageFormat.MagickText));
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  public void OtherFilesUnderTheNames_AreNotTaken() {
    var directory = Directory.CreateTempSubdirectory("exchange");
    try {
      var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 192).Select(static i => (byte)(i * 5)).ToArray() };
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp })
        foreach (var extension in new[] { ".gxf", ".asc", ".txt", ".sigdem" }) {
          var file = new FileInfo(Path.Combine(directory.FullName, format + extension));
          var data = FormatRegistry.Write(picture, format)!;
          File.WriteAllBytes(file.FullName, data);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
          Assert.That(() => GxfGridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
          Assert.That(() => GrassAsciiGridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
          Assert.That(() => SigdemFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
        }
    } finally {
      directory.Delete(true);
    }
  }
}
