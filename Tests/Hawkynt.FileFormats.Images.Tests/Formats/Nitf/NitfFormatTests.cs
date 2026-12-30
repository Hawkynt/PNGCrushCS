using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Nitf.Tests;

/// <summary>NITF among all other formats.</summary>
[TestFixture]
public sealed class NitfFormatTests {

  private static T _Under<T>(string extension, byte[] data, Func<FileInfo, T> look) {
    var file = new FileInfo(Path.Combine(TestContext.CurrentContext.WorkDirectory, $"nitf-{Guid.NewGuid():N}{extension}"));
    try {
      File.WriteAllBytes(file.FullName, data);
      return look(file);
    } finally {
      file.Delete();
    }
  }

  [Test]
  public void EveryFixture_IsDetected_WhateverItIsCalled() {
    foreach (var path in NitfTests.Fixtures) {
      var data = File.ReadAllBytes(path);
      Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.Nitf), path);
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Nitf), path);
      Assert.That(_Under(".bin", data, FormatRegistry.DetectFromFile), Is.EqualTo(ImageFormat.Nitf), path);
    }
  }

  [Test]
  public void EveryImage_IsAPicture()
    => Assert.That(FormatRegistry.GetEntry(ImageFormat.Nitf)!.LoadAllRawImages!(new(NitfTests.Fixture("two_images_jp2.ntf")))!, Has.Count.EqualTo(2));

  /// <summary>Version, bits, blocks, packing, place, texts and extensions return from any format that keeps text.</summary>
  [TestCase("SENSRB_TRE.ntf", NitfCompression.None)]
  [TestCase("i_3034f.ntf", NitfCompression.None)]
  [TestCase("U_1036a.ntf", NitfCompression.Bilevel)]
  [TestCase("U_4017A.ntf", NitfCompression.Jpeg2000)]
  [TestCase("two_images_jp2.ntf", NitfCompression.None)]
  [TestCase("test_jp2_ecw33.ntf", NitfCompression.Jpeg2000)]
  [TestCase("gdal-blocka.ntf", NitfCompression.None)]
  [TestCase("gdal-blocks.ntf", NitfCompression.None)]
  [TestCase("gdal-sample-i2.ntf", NitfCompression.None)]
  [TestCase("gdal-utm-south.ntf", NitfCompression.None)]
  [TestCase("made-geoC20.ntf", NitfCompression.None)]
  [TestCase("made-u7m.ntf", NitfCompression.None)]
  [TestCase("made-iPixel3_16m.ntf", NitfCompression.None)]
  public void ImagesSurviveAPng(string name, NitfCompression compression) {
    var png = FormatRegistry.Write(FormatRegistry.Read(new FileInfo(NitfTests.Fixture(name)))!, ImageFormat.Png)!;
    var (file, again) = (NitfTests.Read(name), NitfFile.FromRawImage(FormatRegistry.Read(png)!));
    var (before, after) = (file.Images[0], again.Images[0]);
    Assert.Multiple(() => {
      Assert.That((again.Version, again.Title, again.Date, again.OriginatingStation), Is.EqualTo((file.Version, file.Title, file.Date, file.OriginatingStation)));
      Assert.That((after.Id, after.Title, after.Source, after.Category, after.Classification), Is.EqualTo((before.Id, before.Title, before.Source, before.Category, before.Classification)));
      Assert.That(after.Comments, Is.EqualTo(before.Comments.Where(static c => c.Length > 0)));
      Assert.That(after.Compression, Is.EqualTo(compression));
      Assert.That((after.CornerSystem, after.CornerText), Is.EqualTo((before.CornerSystem, before.CornerText)));
      Assert.That((after.GeoTransform, after.CoordinateSystem), Is.EqualTo((before.GeoTransform, before.CoordinateSystem)));
      Assert.That(after.Extensions.Select(static e => (e.Name, Convert.ToHexString(e.Data.Span))), Is.EqualTo(before.Extensions.Select(static e => (e.Name, Convert.ToHexString(e.Data.Span)))));

      // A picture shows a band at a time, unless these are colours.
      if (before.Bands.Count is 1 or 3)
        for (var b = 0; b < before.Bands.Count; ++b)
          Assert.That(after.ReadBand(b), Is.EqualTo(before.ReadBand(b)).Within(before.SampleType == NitfSampleType.Signed ? 0.51 : 0), $"band {b}");
      if (before.Bands[0].LookupTables.Count == 0)
        Assert.That((after.BitsPerSample, after.SignificantBits, after.SampleType), Is.EqualTo((before.BitsPerSample, before.SignificantBits, before.SampleType)));
    });
  }

  /// <summary>The writer oracle asks for one kind of picture; GDAL also has to find the others.</summary>
  [Test]
  public void Pictures_AreWhatGdalReads([Values(PixelFormat.Gray8, PixelFormat.Rgb24)] PixelFormat format) {
    if (!WriterOracleTool.IsAvailable(ConformanceOracle.Gdal))
      Assert.Ignore("GDAL is not on this machine.");

    var picture = NitfTests.Picture(9, 6, format, static i => (byte)(i * 41));
    var (verdict, detail) = _Under(".ntf", NitfWriter.ToBytes(NitfFile.FromRawImage(picture)), f => WriterOracleTool.Ask(ConformanceOracle.Gdal, f.FullName, FormatRegistry.GetEntry(ImageFormat.Nitf)!, picture));
    Assert.That(verdict, Is.EqualTo(WriterOracleTool.Verdict.Accepted), detail);
  }
}
