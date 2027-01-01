using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.SurferGrid.Tests;

/// <summary>Four formats share <c>.grd</c>; the first bytes tell them apart.</summary>
[TestFixture]
[Category("Unit")]
public sealed class SurferGridDetectionTests {

  private static FileInfo _Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "SurferGridFixtures", name));

  [TestCase("gsg_ascii.grd", ImageFormat.SurferAsciiGrid)]
  [TestCase("vendor-example.grd", ImageFormat.SurferAsciiGrid)]
  [TestCase("gsg_binary.grd", ImageFormat.Surfer6Grid)]
  [TestCase("gsg_7binary.grd", ImageFormat.Surfer7Grid)]
  public void RealGrids_AreDetected(string name, ImageFormat expected) {
    var file = _Fixture(name);
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(expected));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName).AsSpan(0, 32)), Is.EqualTo(expected));
    Assert.That(FormatRegistry.Read(file)!.Width, Is.EqualTo(name[0] == 'v' ? 10 : 20));
  }

  [Test]
  public void OtherFilesUnderTheName_AreNotTaken() {
    var directory = Directory.CreateTempSubdirectory("surfer");
    try {
      var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 192).Select(static i => (byte)(i * 5)).ToArray() };
      foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp, ImageFormat.ArcInfoAsciiGrid }) {
        var file = new FileInfo(Path.Combine(directory.FullName, format + ".grd"));
        File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
        var data = File.ReadAllBytes(file.FullName);
        Assert.That(() => SurferAsciiGridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
        Assert.That(() => Surfer6GridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
        Assert.That(() => Surfer7GridFile.FromBytes(data), Throws.TypeOf<InvalidDataException>());
      }
    } finally {
      directory.Delete(true);
    }
  }
}
