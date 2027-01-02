using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.TerrainGrid.Tests;

/// <summary>Terrain grids open with an identification; <c>.dat</c> is shared with several other formats.</summary>
[TestFixture]
[Category("Unit")]
public sealed class TerrainGridDetectionTests {

  private static FileInfo _Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "TerrainGridFixtures", name));

  [TestCase("crater-excerpt.bt", ImageFormat.BinaryTerrain, 24)]
  [TestCase("NStopo-excerpt.dat", ImageFormat.ZMapGrid, 5)]
  [TestCase("rms-gaps.dat", ImageFormat.ZMapGrid, 6)]
  [TestCase("rms-surface.zmap", ImageFormat.ZMapGrid, 4)]
  public void RealGrids_AreDetected(string name, ImageFormat expected, int width) {
    var file = _Fixture(name);
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(expected));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName)), Is.EqualTo(expected));
    Assert.That(FormatRegistry.Read(file)!.Width, Is.EqualTo(width));
  }

  [Test]
  public void OtherFilesUnderTheNames_AreNotTaken() {
    var directory = Directory.CreateTempSubdirectory("terrain");
    try {
      var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 192).Select(static i => (byte)(i * 5)).ToArray() };
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp })
        foreach (var extension in new[] { ".bt", ".zmap", ".dat", ".zyc", ".zycor" }) {
          var file = new FileInfo(Path.Combine(directory.FullName, format + extension));
          var data = FormatRegistry.Write(picture, format)!;
          File.WriteAllBytes(file.FullName, data);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
          Assert.That(() => BinaryTerrainFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
          Assert.That(() => ZMapGridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
        }
    } finally {
      directory.Delete(true);
    }
  }
}
