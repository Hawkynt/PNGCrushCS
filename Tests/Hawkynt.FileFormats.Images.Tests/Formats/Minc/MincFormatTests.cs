using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Minc.Tests;

/// <summary>MINC among all other formats.</summary>
[TestFixture]
public sealed class MincFormatTests {

  private static readonly string _folder = Path.Combine(AppContext.BaseDirectory, "MincFixtures");

  [Test]
  public void EveryFixture_IsDetected_WhateverItIsCalled() {
    foreach (var path in Directory.GetFiles(_folder, "*.mnc")) {
      Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.Minc), path);
      Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(path)), Is.EqualTo(ImageFormat.Minc), path);
    }

    var file = new FileInfo(Path.Combine(TestContext.CurrentContext.WorkDirectory, $"minc-{Guid.NewGuid():N}.nc"));
    try {
      File.WriteAllBytes(file.FullName, MincTests.Bytes("tiny.mnc"));
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.Minc));
    } finally {
      file.Delete();
    }
  }

  [Test]
  public void OtherNetCdfAndHdf5Files_StayWhatTheyAre() {
    foreach (var (folder, pattern, format) in new[] { ("NetCdfFixtures", "*.nc", ImageFormat.NetCdf), ("Hdf5Fixtures", "*.h5", ImageFormat.Hdf5) }) {
      var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, folder), pattern);
      Assert.That(files, Is.Not.Empty);
      foreach (var path in files)
        Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.Not.EqualTo(ImageFormat.Minc), path);
    }

    var picture = MincWrittenFiles.Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 7));
    foreach (var format in new[] { ImageFormat.NetCdf, ImageFormat.Hdf5 })
      Assert.That(FormatRegistry.DetectFromBytes(FormatRegistry.Write(picture, format)!), Is.EqualTo(format));
  }

  [Test]
  public void PicturesOfOtherFormats_UnderTheNamesOfVolumes_AreNoVolumes([Values(ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp)] ImageFormat format) {
    var data = FormatRegistry.Write(MincWrittenFiles.Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 7)), format)!;
    Assert.That(() => MincReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
    foreach (var extension in new[] { ".mnc", ".mnc2", ".mnc.gz" }) {
      var file = new FileInfo(Path.Combine(TestContext.CurrentContext.WorkDirectory, $"minc-{Guid.NewGuid():N}{extension}"));
      try {
        File.WriteAllBytes(file.FullName, data);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), extension);
      } finally {
        file.Delete();
      }
    }
  }

  [Test]
  public void EverySlice_IsAPicture()
    => Assert.That(FormatRegistry.GetEntry(ImageFormat.Minc)!.LoadAllRawImages!(new(Path.Combine(_folder, "minc2_4d.mnc")))!, Has.Count.EqualTo(20));

  [Test]
  public void PlaceAndValues_SurviveAPng([Values("v1-oblique.mnc", "v2-coronal.mnc")] string name) {
    var file = new FileInfo(Path.Combine(_folder, name));
    var png = FormatRegistry.Write(FormatRegistry.Read(file)!, ImageFormat.Png)!;
    var (before, after) = (MincReader.FromFile(file), MincFile.FromRawImage(FormatRegistry.Read(png)!));
    Assert.That(after.Version, Is.EqualTo(before.Version));
    Assert.That(after.Images[0].VoxelToWorld(), Is.EqualTo(before.Images[0].VoxelToWorld()).Within(1e-12));
    var values = before.Images[0].ReadValues();
    Assert.That(after.Images[0].ReadValues(), Is.EqualTo(values[..after.Images[0].Count]).Within((values.Max() - values.Min()) / 65535 * 0.51));
  }

  /// <summary>nibabel reads no colours in MINC 1, so the common check of its claim sees MINC 2 only, and greys are asked for here.</summary>
  [Test]
  public void GreyPictures_InBothVersions_AreWhatNibabelReads([Values(".mnc", ".mnc2")] string extension, [Values(PixelFormat.Gray8, PixelFormat.Gray16)] PixelFormat format) {
    if (!WriterOracleTool.IsAvailable(ConformanceOracle.Nibabel))
      Assert.Ignore("nibabel is not on this machine.");

    var picture = MincWrittenFiles.Picture(9, 6, format, format == PixelFormat.Gray8 ? 1 : 2, static i => (byte)(i * 41));
    var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"minc-{Guid.NewGuid():N}{extension}");
    try {
      File.WriteAllBytes(path, MincWriter.ToBytes(MincWrittenFiles.From(picture, extension)));
      var (verdict, detail) = WriterOracleTool.Ask(ConformanceOracle.Nibabel, path, FormatRegistry.GetEntry(ImageFormat.Minc)!, picture);
      Assert.That(verdict, Is.EqualTo(WriterOracleTool.Verdict.Accepted), detail);
    } finally {
      File.Delete(path);
    }
  }
}
