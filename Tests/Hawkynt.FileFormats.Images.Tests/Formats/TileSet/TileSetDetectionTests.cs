using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Sqlite;
using Hawkynt.FileFormats.Images;

namespace FileFormat.TileSet.Tests;

/// <summary>Both kinds are SQLite databases, as many other files are, and the packages of Gentoo share a name with GeoPackage.</summary>
[TestFixture]
[Category("Unit")]
public sealed class TileSetDetectionTests {

  private static FileInfo _Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "TileSetFixtures", name));

  [TestCase("gdal-byte.mbtiles", ImageFormat.MbTiles, 19)]
  [TestCase("made-view.mbtiles", ImageFormat.MbTiles, 1024)]
  [TestCase("written-rgb.mbtiles", ImageFormat.MbTiles, 300)]
  [TestCase("made-colours.gpkg", ImageFormat.GeoPackage, 150)]
  [TestCase("written-gray16.gpkg", ImageFormat.GeoPackage, 30)]
  public void TileSets_AreDetected(string name, ImageFormat expected, int width) {
    var file = _Fixture(name);
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(expected));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName)), Is.EqualTo(expected));
    Assert.That(FormatRegistry.Read(file)!.Width, Is.EqualTo(width));
  }

  [Test]
  public void OtherFilesUnderTheNames_AreNotTaken() {
    var directory = Directory.CreateTempSubdirectory("tiles");
    try {
      ImageFormat Detect(string name, byte[] data) {
        var file = new FileInfo(Path.Combine(directory.FullName, name));
        File.WriteAllBytes(file.FullName, data);
        return FormatRegistry.DetectFromFile(file);
      }

      // A package of Gentoo is a tar archive.
      var archive = new byte[2048];
      "sys-apps/gpkg-1\0"u8.CopyTo(archive);
      "ustar"u8.CopyTo(archive.AsSpan(257));
      Assert.That(Detect("a.gpkg", archive), Is.EqualTo(ImageFormat.Unknown));

      var writer = new SqliteWriter();
      writer.AddTable("CREATE TABLE notes (words TEXT)");
      Assert.That(Detect("a.gpkg", writer.ToBytes()), Is.EqualTo(ImageFormat.Unknown));
      Assert.That(FormatRegistry.DetectFromBytes(writer.ToBytes()), Is.Not.EqualTo(ImageFormat.MbTiles).And.Not.EqualTo(ImageFormat.GeoPackage));

      var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 192).Select(static i => (byte)(i * 5)).ToArray() };
      foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp })
        foreach (var extension in new[] { ".gpkg", ".mbtiles" })
          Assert.That(Detect(format + extension, FormatRegistry.Write(picture, format)!), Is.EqualTo(format), format + extension);
    } finally {
      directory.Delete(true);
    }
  }
}
