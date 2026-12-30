using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Grib.Tests;

/// <summary>GRIB among all other formats.</summary>
[TestFixture]
public sealed class GribFormatTests {

  private static T _Under<T>(string extension, byte[] data, Func<FileInfo, T> look) {
    var file = new FileInfo(Path.Combine(TestContext.CurrentContext.WorkDirectory, $"grib-{Guid.NewGuid():N}{extension}"));
    try {
      File.WriteAllBytes(file.FullName, data);
      return look(file);
    } finally {
      file.Delete();
    }
  }

  [Test]
  public void EveryFixture_IsDetected_WhateverItIsCalled() {
    foreach (var path in GribTests.Fixtures) {
      var data = File.ReadAllBytes(path);
      Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.Grib), path);
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Grib), path);
      Assert.That(_Under(".bin", data, FormatRegistry.DetectFromFile), Is.EqualTo(ImageFormat.Grib), path);
    }
  }

  /// <summary>Graphics of the HP 48 are called .grb as well.</summary>
  [Test]
  public void GraphicsOfTheHp48_KeepTheExtensionTheyShare() {
    var picture = GribTests.Picture(16, 8, PixelFormat.Gray8, 1, static i => (byte)(i % 3 == 0 ? 255 : 0));
    var graphic = FormatRegistry.Write(picture, ImageFormat.Hp48Grob)!;
    Assert.That(_Under(".grb", graphic, FormatRegistry.DetectFromFile), Is.EqualTo(ImageFormat.Hp48Grob));
    Assert.That(_Under(".grb", GribTests.Bytes("ecc-regular_latlon_surface.grib1"), FormatRegistry.DetectFromFile), Is.EqualTo(ImageFormat.Grib));
  }

  [Test]
  public void PicturesOfOtherFormats_UnderTheNamesOfFields_AreNoFields([Values(ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp)] ImageFormat format) {
    var data = FormatRegistry.Write(GribTests.Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 7)), format)!;
    Assert.That(() => GribReader.FromSpan(data), Throws.InstanceOf<InvalidDataException>());
    foreach (var extension in new[] { ".grib", ".grb", ".grib2", ".grb2" })
      Assert.That(_Under(extension, data, FormatRegistry.DetectFromFile), Is.EqualTo(format), extension);
  }

  [Test]
  public void EveryField_IsAPicture()
    => Assert.That(FormatRegistry.GetEntry(ImageFormat.Grib)!.LoadAllRawImages!(new(GribTests.Fixture("ecc-gts.grib")))!, Has.Count.EqualTo(4));

  /// <summary>Edition, packing, place, time and numbers of a field return from any format that keeps text.</summary>
  [TestCase("ecc-regular_latlon_surface.grib1")]
  [TestCase("ecc-simple_bitmap.grib")]
  [TestCase("made-scan-b0.grib2")]
  [TestCase("made-jpeg-gaps.grib2")]
  [TestCase("made-rotated.grib2")]
  public void FieldsSurviveAPng(string name) {
    var file = new FileInfo(GribTests.Fixture(name));
    var png = FormatRegistry.Write(FormatRegistry.Read(file)!, ImageFormat.Png)!;
    var (before, after) = (GribTests.Read(name).Fields[0], GribFile.FromRawImage(FormatRegistry.Read(png)!).Fields[0]);
    Assert.That(after.Message.Edition, Is.EqualTo(before.Message.Edition));
    Assert.That(after.Packing, Is.EqualTo(before.Packing));
    Assert.That(after.Product, Is.EqualTo(before.Product));
    Assert.That(after.Grid.Section.SequenceEqual(before.Grid.Section), Is.True);
    var (expected, actual) = (before.ReadValues(), after.ReadValues());
    var known = expected.Where(double.IsFinite).ToArray();
    Assert.That(actual.Select(double.IsNaN), Is.EqualTo(expected.Select(double.IsNaN)));
    Assert.That(actual.Where(double.IsFinite), Is.EqualTo(known).Within((known.Max() - known.Min()) / 65535 * 0.51));
  }

  /// <summary>The writer oracle asks for one kind of picture; GDAL also has to find the others.</summary>
  [Test]
  public void Pictures_AreWhatGdalReads([Values(PixelFormat.Gray8, PixelFormat.Rgb24)] PixelFormat format) {
    if (!WriterOracleTool.IsAvailable(ConformanceOracle.Gdal))
      Assert.Ignore("GDAL is not on this machine.");

    var picture = GribTests.Picture(9, 6, format, format == PixelFormat.Gray8 ? 1 : 3, static i => (byte)(i * 41));
    var (verdict, detail) = _Under(".grib2", GribWriter.ToBytes(GribFile.FromRawImage(picture)), f => WriterOracleTool.Ask(ConformanceOracle.Gdal, f.FullName, FormatRegistry.GetEntry(ImageFormat.Grib)!, picture));
    Assert.That(verdict, Is.EqualTo(WriterOracleTool.Verdict.Accepted), detail);
  }
}
