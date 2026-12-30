using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using NUnit.Framework;

namespace FileFormat.Procreate.Tests;

[TestFixture]
public sealed class ProcreateWriterTests {

  private static RawImage _Picture(int width, int height, bool isOpaque, ImageMetadata? metadata = null) {
    var pixels = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = (y * width + x) * 4;
        (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)(x * 3), (byte)(y * 5), (byte)(x ^ y), (byte)(isOpaque ? 255 : 255 - (x + y) % 256));
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = pixels, Metadata = metadata };
  }

  [TestCase(1, 1)]
  [TestCase(255, 3)]
  [TestCase(256, 256)]
  [TestCase(257, 513)]
  [TestCase(3000, 7)]
  [Category("Unit")]
  public void AnOpaquePicture_ComesBackAsItWas(int width, int height) {
    var image = _Picture(width, height, true);
    var file = ProcreateReader.FromBytes(ProcreateWriter.ToBytes(ProcreateFile.FromRawImage(image)));

    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height), Is.EqualTo((width, height)));
      Assert.That(ProcreateFile.ToRawImage(file).PixelData, Is.EqualTo(image.PixelData));
      Assert.That(file.Flatten().PixelData, Is.EqualTo(image.PixelData));
      Assert.That(Math.Max(file.Thumbnail!.Width, file.Thumbnail.Height), Is.EqualTo(Math.Min(1024, Math.Max(width, height))));
      Assert.That(ProcreateFile.ReadImageInfo(ProcreateWriter.ToBytes(file)), Is.EqualTo(new ImageInfo(width, height, 32, "Rgba32", "LZO1X", 1)));
    });
  }

  [Test]
  [Category("Unit")]
  public void AClearPicture_KeepsItsOpacityAndTheColoursThatShow() {
    var image = _Picture(300, 200, false);
    var back = ProcreateFile.ToRawImage(ProcreateFile.FromRawImage(image)).PixelData;

    for (var i = 0; i < back.Length; i += 4) {
      int alpha = image.PixelData[i + 3];
      Assert.That(back[i + 3], Is.EqualTo(alpha));
      for (var c = 0; c < 3; ++c)
        if (Math.Abs(back[i + c] - image.PixelData[i + c]) * alpha > 255)
          Assert.Fail($"The dot {i / 4} has {back[i + c]} instead of {image.PixelData[i + c]} at an opacity of {alpha}.");
    }
  }

  [Test]
  [Category("Unit")]
  public void ACanvasWithNothingOnIt_HasNoTiles() {
    var file = ProcreateFile.FromRawImage(new() { Width = 9, Height = 4, Format = PixelFormat.Rgba32, PixelData = new byte[9 * 4 * 4] });

    Assert.That(ProcreateFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[9 * 4 * 4]));
    Assert.That(ProcreateFile.ReadImageInfo(ProcreateWriter.ToBytes(file))?.Compression, Is.EqualTo("none"));
  }

  [Test]
  [Category("Unit")]
  public void WhatAPictureSaysAboutItself_IsKept() {
    var icc = Enumerable.Range(0, 200).Select(static i => (byte)i).ToArray();
    var metadata = new ImageMetadata { DpiX = 240, IccProfile = icc, IccProfileName = "Mine", TextEntries = [new("Title", "Bäume und 木"), new("Author", "Somebody")] };
    var file = ProcreateReader.FromBytes(ProcreateWriter.ToBytes(ProcreateFile.FromRawImage(_Picture(4, 4, true, metadata))));
    var back = ProcreateFile.ToRawImage(file).Metadata!;

    Assert.Multiple(() => {
      Assert.That(file.Name, Is.EqualTo("Bäume und 木"));
      Assert.That(file.Author, Is.EqualTo("Somebody"));
      Assert.That(back.DpiX, Is.EqualTo(240));
      Assert.That(back.IccProfile, Is.EqualTo(icc));
      Assert.That(back.IccProfileName, Is.EqualTo("Mine"));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheSamePicture_AlwaysMakesTheSameFile() {
    var first = ProcreateWriter.ToBytes(ProcreateFile.FromRawImage(_Picture(20, 20, false)));
    var second = ProcreateWriter.ToBytes(ProcreateFile.FromRawImage(_Picture(20, 20, false)));

    Assert.That(second, Is.EqualTo(first));
  }

  [Test]
  [Category("Unit")]
  public void AFileThatWasRead_IsWrittenAsItWas() {
    var data = File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "ProcreateFixtures", "Mask_Test_File.procreate"));

    Assert.That(ProcreateWriter.ToBytes(ProcreateReader.FromBytes(data)), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void PicturesThatCannotBe_AreRefused() {
    Assert.That(() => ProcreateFile.FromRawImage(null!), Throws.ArgumentNullException);
    Assert.That(() => ProcreateFile.FromRawImage(new() { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[3] }), Throws.ArgumentException);
  }
}
