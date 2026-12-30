using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using FileFormat.Core;
using NUnit.Framework;

namespace FileFormat.Lottie.Tests;

[TestFixture]
public sealed class LottieWriterTests {

  private static RawImage _Picture(int width, int height, PixelFormat format = PixelFormat.Rgba32, int seed = 0, ImageMetadata? metadata = null) {
    var pixels = new byte[RawImage.BitsPerPixel(format) / 8 * width * height];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i * 37 + seed);
    return new() { Width = width, Height = height, Format = format, PixelData = pixels, Metadata = metadata };
  }

  [TestCase(1, 1, PixelFormat.Rgba32)]
  [TestCase(7, 3, PixelFormat.Rgba32)]
  [TestCase(300, 2, PixelFormat.Rgb24)]
  [TestCase(5, 5, PixelFormat.Gray8)]
  [TestCase(4, 9, PixelFormat.Rgba64)]
  [Category("Unit")]
  public void APicture_ComesBackAsItWas(int width, int height, PixelFormat format) {
    foreach (var extension in (string[])[".lottie", ".json"]) {
      var image = _Picture(width, height, format);
      var file = LottieReader.FromBytes(LottieWriter.ToBytes(LottieFile.FromRawImage(image, extension)));
      var back = LottieFile.ToRawImage(file);

      Assert.Multiple(() => {
        Assert.That(file.Kind, Is.EqualTo(extension == ".json" ? LottieKind.Json : LottieKind.Package));
        Assert.That((back.Width, back.Height, LottieFile.ImageCount(file)), Is.EqualTo((width, height, 1)));
        Assert.That(PixelConverter.Convert(back, format).PixelData, Is.EqualTo(image.PixelData));
        Assert.That(file.NotDrawn(), Is.Empty);
      });
    }
  }

  [Test]
  [Category("Unit")]
  public void Pictures_BecomeFramesOneAfterTheOther([Values] LottieKind kind) {
    RawImage[] images = [_Picture(6, 4), _Picture(3, 5, seed: 9), _Picture(6, 4)];
    var data = LottieWriter.ToBytes(LottieFile.FromRawImages(images, kind, 12.5));
    var file = LottieReader.FromBytes(data);

    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.FrameRate, LottieFile.ImageCount(file)), Is.EqualTo((6, 5, 12.5, 3)));

      // Smaller ones stand in the upper left corner.
      for (var i = 0; i < images.Length; ++i) {
        var (frame, image) = (LottieFile.ToRawImage(file, i).ToRgba32(), images[i]);
        for (var y = 0; y < 5; ++y)
          for (var x = 0; x < 6; ++x) {
            var drawn = frame.AsSpan((y * 6 + x) * 4, 4);
            var wanted = x < image.Width && y < image.Height ? image.PixelData.AsSpan((y * image.Width + x) * 4, 4) : new byte[4];
            Assert.That(drawn[3], Is.EqualTo(wanted[3]), $"{i}: {x}, {y}");
            for (var c = 0; c < 3; ++c)
              Assert.That(drawn[c] * drawn[3] / 255.0, Is.EqualTo(wanted[c] * wanted[3] / 255.0).Within(1), $"{i}: {x}, {y}");
          }
      }

      // The first and the last are the same and stored once.
      if (kind == LottieKind.Json)
        Assert.That(JsonDocument.Parse(data).RootElement.GetProperty("assets").GetArrayLength(), Is.EqualTo(2));
      else
        Assert.That(new ZipArchive(new MemoryStream(data)).Entries.Select(static entry => entry.FullName), Is.EqualTo(["manifest.json", "a/animation.json", "i/image_0.png", "i/image_1.png"]));
    });
  }

  [Test]
  [Category("Unit")]
  public void ThePictureAndWhatIsSaidOfIt_MakeTheSameFileEachTime() {
    var image = _Picture(8, 8, metadata: new() { TextEntries = [new("Title", "Ein \"Bild\" <ä>"), new("Author", "Somebody"), new("Description", "of dots")] });
    var data = LottieWriter.ToBytes(LottieFile.FromRawImage(image));
    var texts = LottieReader.FromBytes(data).Texts.Select(static entry => (entry.Keyword, entry.Text));

    Assert.Multiple(() => {
      Assert.That(LottieWriter.ToBytes(LottieFile.FromRawImage(image)), Is.EqualTo(data));
      Assert.That(texts, Is.EqualTo([("Title", "Ein \"Bild\" <ä>"), ("Author", "Somebody"), ("Description", "of dots"), ("FrameRate", "10")]));
    });
  }

  [TestCase("matte.json")]
  [TestCase("themed.lottie")]
  [Category("Unit")]
  public void AnAnimationThatWasRead_IsWrittenAsItWas(string name) {
    var data = File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "LottieFixtures", name));

    Assert.That(LottieWriter.ToBytes(LottieReader.FromBytes(data)), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    var image = _Picture(2, 2);
    Assert.Multiple(() => {
      Assert.Throws<ArgumentException>(() => LottieFile.FromRawImages([]));
      Assert.Throws<ArgumentException>(() => LottieFile.FromRawImage(image, ".gif"));
      Assert.Throws<ArgumentOutOfRangeException>(() => LottieFile.FromRawImages([image], frameRate: 0));
      Assert.Throws<ArgumentException>(() => LottieFile.FromRawImage(new() { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[3] }));
      Assert.Throws<ArgumentNullException>(() => LottieWriter.ToBytes(null!));
    });
  }
}
