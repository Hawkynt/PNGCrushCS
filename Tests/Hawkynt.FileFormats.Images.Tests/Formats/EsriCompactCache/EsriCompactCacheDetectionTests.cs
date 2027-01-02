using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.EsriCompactCache.Tests;

/// <summary>Packages are ZIP archives as many other files are, and Git and others call their files bundles too.</summary>
[TestFixture]
[Category("Unit")]
public sealed class EsriCompactCacheDetectionTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "EsriCompactCacheFixtures", name);

  [TestCase("esri-usa.tpkx", 317)]
  [TestCase("written-rgb.tpkx", 300)]
  public void Packages_AreDetected(string name, int width) {
    var file = new FileInfo(_Fixture(name));
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.EsriCompactCache));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName)), Is.EqualTo(ImageFormat.EsriCompactCache));
    Assert.That(FormatRegistry.Read(file)!.Width, Is.EqualTo(width));
  }

  [Test]
  public void Folders_AreDetectedByTheirConfXml() {
    var directory = Directory.CreateTempSubdirectory("cache");
    try {
      var level = directory.CreateSubdirectory("_alllayers").CreateSubdirectory("L00");
      foreach (var (from, to) in new[] { ("osgearth-conf.xml", "conf.xml"), ("osgearth-conf.cdi", "conf.cdi"), ("osgearth-L00.bundle", "_alllayers/L00/R0000C0000.bundle"), ("osgearth-L00.bundlx", "_alllayers/L00/R0000C0000.bundlx") })
        File.Copy(_Fixture(from), Path.Combine(directory.FullName, to));
      foreach (var (name, height) in new[] { (Path.Combine(directory.FullName, "conf.xml"), 322), (Path.Combine(level.FullName, "R0000C0000.bundle"), 512), (Path.Combine(level.FullName, "R0000C0000.bundlx"), 512) }) {
        Assert.That(FormatRegistry.DetectFromFile(new(name)), Is.EqualTo(ImageFormat.EsriCompactCache), name);
        Assert.That(FormatRegistry.Read(new FileInfo(name))!.Height, Is.EqualTo(height), name);
      }
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  public void OtherFilesUnderTheNames_AreNotTaken() {
    var directory = Directory.CreateTempSubdirectory("cache");
    try {
      ImageFormat Detect(string name, byte[] data) {
        var file = new FileInfo(Path.Combine(directory.FullName, name));
        File.WriteAllBytes(file.FullName, data);
        return FormatRegistry.DetectFromFile(file);
      }

      byte[] Package(string part) {
        using var result = new MemoryStream();
        using (var archive = new ZipArchive(result, ZipArchiveMode.Create, true)) {
          using var stream = archive.CreateEntry(part).Open();
          stream.Write(new byte[100]);
        }

        return result.ToArray();
      }

      Assert.That(Detect("a.bundle", "# v2 git bundle\n0123456789012345678901234567890123456789 HEAD\n\nPACK and so on, and on and on"u8.ToArray()), Is.EqualTo(ImageFormat.Unknown));
      Assert.That(Detect("a.tpk", Package("package.txt")), Is.Not.EqualTo(ImageFormat.EsriCompactCache));
      Assert.That(Detect("conf.xml", "<configuration><tile/></configuration>"u8.ToArray()), Is.Not.EqualTo(ImageFormat.EsriCompactCache));
      // Packages of vector tiles have the same kind of bundles elsewhere.
      Assert.That(FormatRegistry.DetectFromBytes(Package("p12/tile/L00/R0000C0000.bundle")), Is.Not.EqualTo(ImageFormat.EsriCompactCache));

      var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 192).Select(static i => (byte)(i * 5)).ToArray() };
      foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp })
        foreach (var extension in new[] { ".tpkx", ".tpk", ".bundle", ".bundlx" })
          Assert.That(Detect(format + extension, FormatRegistry.Write(picture, format)!), Is.EqualTo(format), format + extension);
    } finally {
      directory.Delete(true);
    }
  }
}
