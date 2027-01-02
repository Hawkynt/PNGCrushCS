using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Heightfield.Tests;

/// <summary>Terragen and Leveller share <c>.ter</c>, and HF2 lies under gzip as several other formats do; the first bytes decide.</summary>
[TestFixture]
[Category("Unit")]
public sealed class HeightfieldDetectionTests {

  private static FileInfo _Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "HeightfieldFixtures", name));

  [TestCase("terragen-float32.ter", ImageFormat.Terragen, 20)]
  [TestCase("realistic-excerpt.ter", ImageFormat.Terragen, 23)]
  [TestCase("leveller-ter6test.ter", ImageFormat.Leveller, 64)]
  [TestCase("written-tiles.hf2", ImageFormat.Hf2, 11)]
  [TestCase("gdal-degrees.hfz", ImageFormat.Hf2, 37)]
  public void Heightfields_AreDetected(string name, ImageFormat expected, int width) {
    var file = _Fixture(name);
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(expected));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName)), Is.EqualTo(expected));
    Assert.That(FormatRegistry.Read(file)!.Width, Is.EqualTo(width));
  }

  [Test]
  public void OtherFilesUnderTheNames_AreNotTaken() {
    var directory = Directory.CreateTempSubdirectory("height");
    try {
      var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 192).Select(static i => (byte)(i * 5)).ToArray() };
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp })
        foreach (var extension in new[] { ".ter", ".hf2", ".hfz" }) {
          var file = new FileInfo(Path.Combine(directory.FullName, format + extension));
          var data = FormatRegistry.Write(picture, format)!;
          File.WriteAllBytes(file.FullName, data);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
          Assert.That(() => TerragenFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
          Assert.That(() => LevellerFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
          Assert.That(() => Hf2File.FromBytes(data), Throws.TypeOf<InvalidDataException>());
        }
    } finally {
      directory.Delete(true);
    }
  }
}
