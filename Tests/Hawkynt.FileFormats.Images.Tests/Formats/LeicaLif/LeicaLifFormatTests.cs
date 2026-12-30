using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.LeicaLif.Tests;

/// <summary>Leica's files among all other formats.</summary>
[TestFixture]
public sealed class LeicaLifFormatTests {

  [TestCase("version1.lif")]
  [TestCase("old.lof")]
  [TestCase("project/Whole.xlef")]
  [TestCase("project/Inner Folder.xlcf")]
  [TestCase("project/Metadata/bmp.xlif")]
  public void EveryKind_IsDetectedAndRead(string name) {
    var file = new FileInfo(Path.Combine(LeicaLifFixtureTests.Folder, name));
    Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.LeicaLif));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(file.FullName)), Is.EqualTo(ImageFormat.LeicaLif));
    Assert.That(FormatRegistry.Read(file)!.Width, Is.EqualTo(16));
  }

  [Test]
  public void EveryPageOfAProject_IsAPicture()
    => Assert.That(FormatRegistry.GetEntry(ImageFormat.LeicaLif)!.LoadAllRawImages!(new(Path.Combine(LeicaLifFixtureTests.Folder, "project", "Whole.xlef")))!, Has.Count.EqualTo(23));

  [Test]
  public void PicturesOfOtherFormats_UnderTheseNames_StayWhatTheyAre([Values(ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp)] ImageFormat format) {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 192).Select(static i => (byte)(i * 7)).ToArray() };
    var data = FormatRegistry.Write(picture, format)!;
    Assert.That(() => LeicaLifReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
    foreach (var extension in new[] { ".lif", ".lof", ".xlef", ".xlif", ".xlcf" }) {
      var file = new FileInfo(Path.Combine(TestContext.CurrentContext.WorkDirectory, $"leica-{Guid.NewGuid():N}{extension}"));
      try {
        File.WriteAllBytes(file.FullName, data);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), extension);
      } finally {
        file.Delete();
      }
    }
  }

  [Test]
  public void WrittenPictures_AreWhatLiffileReads([Values(".lif", ".lof", ".xlef", ".xlif", ".xlcf")] string extension, [Values(PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.Rgb24, PixelFormat.Rgb48)] PixelFormat format) {
    if (!WriterOracleTool.IsAvailable(ConformanceOracle.LifFile))
      Assert.Ignore("liffile is not on this machine.");

    var picture = new RawImage { Width = 9, Height = 6, Format = format, PixelData = Enumerable.Range(0, 54 * RawImage.BytesPerPixel(format)).Select(static i => (byte)(i * 41)).ToArray() };
    var folder = Directory.CreateDirectory(Path.Combine(TestContext.CurrentContext.WorkDirectory, "leica-" + Guid.NewGuid().ToString("N")));
    try {
      var target = new FileInfo(Path.Combine(folder.FullName, "a b" + extension));
      FormatIO.WriteToFile<LeicaLifFile>(picture, target);
      var (verdict, detail) = WriterOracleTool.Ask(ConformanceOracle.LifFile, target.FullName, FormatRegistry.GetEntry(ImageFormat.LeicaLif)!, picture);
      Assert.That(verdict, Is.EqualTo(WriterOracleTool.Verdict.Accepted), detail);
    } finally {
      folder.Delete(recursive: true);
    }
  }
}
