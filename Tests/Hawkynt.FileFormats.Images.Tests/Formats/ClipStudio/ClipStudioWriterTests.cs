using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Sqlite;
using NUnit.Framework;

namespace FileFormat.ClipStudio.Tests;

[TestFixture]
public sealed class ClipStudioWriterTests {

  private static RawImage _Picture(int width, int height, bool isOpaque, ImageMetadata? metadata = null) {
    var pixels = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = (y * width + x) * 4;
        var alpha = isOpaque ? 255 : (x + y) % 256;
        if (alpha > 0)
          (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)(x * 3), (byte)(y * 5), (byte)(x ^ y), (byte)alpha);
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = pixels, Metadata = metadata };
  }

  [TestCase(1, 1, true)]
  [TestCase(255, 3, false)]
  [TestCase(256, 256, false)]
  [TestCase(257, 513, false)]
  [TestCase(3000, 7, false)]
  [Category("Unit")]
  public void APicture_ComesBackAsItWas(int width, int height, bool isOpaque) {
    var image = _Picture(width, height, isOpaque);
    var file = ClipStudioReader.FromBytes(ClipStudioWriter.ToBytes(ClipStudioFile.FromRawImage(image)));

    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height), Is.EqualTo((width, height)));
      Assert.That(ClipStudioFile.ToRawImage(file).PixelData, Is.EqualTo(image.PixelData));
      Assert.That(file.Flatten().PixelData, Is.EqualTo(image.PixelData));
      Assert.That(file.Draw(file.Layers.Single()).PixelData, Is.EqualTo(image.PixelData));
      Assert.That(file.Preview!.Width, Is.EqualTo(width > 2048 ? width / 2 : width));
      Assert.That(file.Layers.Single().Kind, Is.EqualTo(ClipStudioLayerKind.Raster));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheResolution_IsKept() {
    var file = ClipStudioReader.FromBytes(ClipStudioWriter.ToBytes(ClipStudioFile.FromRawImage(_Picture(4, 4, true, new() { DpiX = 240, DpiY = 240 }))));

    Assert.That(ClipStudioFile.ToRawImage(file).Metadata?.DpiX, Is.EqualTo(240));
  }

  [Test]
  [Category("Unit")]
  public void TheColourOfWhatCannotBeSeen_IsNotKept() {
    var file = ClipStudioFile.FromRawImage(new() { Width = 1, Height = 2, Format = PixelFormat.Rgba32, PixelData = [1, 2, 3, 0, 4, 5, 6, 7] });

    Assert.That(ClipStudioFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 0, 0, 0, 0, 4, 5, 6, 7 }));
  }

  [Test]
  [Category("Unit")]
  public void TheSamePicture_AlwaysMakesTheSameFile() {
    var first = ClipStudioWriter.ToBytes(ClipStudioFile.FromRawImage(_Picture(20, 20, false)));

    Assert.That(ClipStudioWriter.ToBytes(ClipStudioFile.FromRawImage(_Picture(20, 20, false))), Is.EqualTo(first));
  }

  [TestCase("layers.clip")]
  [TestCase("anim.clip")]
  [Category("Unit")]
  public void AFileThatWasRead_IsWrittenAsItWas(string name) {
    var data = File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "ClipStudioFixtures", name));

    Assert.That(ClipStudioWriter.ToBytes(ClipStudioReader.FromBytes(data)), Is.EqualTo(data));
  }

  /// <summary>A new file has the tables the application makes, with the same columns.</summary>
  [Test]
  [Category("Unit")]
  public void TheTables_AreThoseOfTheApplication() {
    var made = _Database(ClipStudioWriter.ToBytes(ClipStudioFile.FromRawImage(_Picture(300, 260, false))));
    var real = _Database(File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "ClipStudioFixtures", "layers.clip")));

    Assert.Multiple(() => {
      foreach (var table in new[] { "Project", "Canvas", "CanvasItemBank", "AnimationCutBank", "LayerCompManager", "ParamScheme", "ElemScheme", "ExternalTableAndColumnName" })
        Assert.That(made.Read(table), Has.Count.EqualTo(real.Read(table).Count), table);

      // The highest numbers given out are what the application counts on from.
      foreach (var row in made.Read("ElemScheme").Where(row => made.HasTable(row.Text("TableName")!) && row.Integer("MaxIndex") > 0 && row.Text("TableName") != "Project"))
        Assert.That(made.Read(row.Text("TableName")!).Max(static r => r.Integer("MainId")), Is.EqualTo(row.Integer("MaxIndex")), row.Text("TableName"));

      // Every size of a layer has its row, and the count beside the first tells how many there are.
      foreach (var mipmap in made.Read("Mipmap"))
        Assert.That(made.Read("MipmapInfo").Count(r => r.Integer("LayerId") == mipmap.Integer("LayerId")), Is.EqualTo(mipmap.Integer("MipmapCount")));
    });
  }

  private static SqliteDatabase _Database(byte[] data) => new(new ClipStudioContainer(data).Database);

  [Test]
  [Category("Unit")]
  public void PicturesThatCannotBe_AreRefused() {
    Assert.That(() => ClipStudioFile.FromRawImage(null!), Throws.ArgumentNullException);
    Assert.That(() => ClipStudioFile.FromRawImage(new() { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[3] }), Throws.ArgumentException);
  }
}
