using System;
using System.Linq;
using FileFormat.Core;
using NUnit.Framework;

namespace FileFormat.Sai2.Tests;

[TestFixture]
public sealed class Sai2WriterTests {

  private static RawImage _Picture(int width, int height, bool isOpaque, ImageMetadata? metadata = null) {
    var pixels = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = (y * width + x) * 4;
        (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)(x * 3), (byte)(y * 5), (byte)(x ^ y), (byte)(isOpaque ? 255 : 255 - (x + y) % 255));
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = pixels, Metadata = metadata };
  }

  [TestCase(1, 1, true)]
  [TestCase(1, 1, false)]
  [TestCase(32, 64, true)]
  [TestCase(33, 65, false)]
  [TestCase(256, 256, false)]
  [TestCase(257, 513, true)]
  [TestCase(3000, 7, false)]
  [Category("Unit")]
  public void APicture_ComesBackAsItWas(int width, int height, bool isOpaque) {
    var image = _Picture(width, height, isOpaque);
    var data = Sai2Writer.ToBytes(Sai2File.FromRawImage(image));
    var file = Sai2Reader.FromBytes(data);
    var isClear = image.PixelData.Where(static (_, i) => i % 4 == 3).Any(static opacity => opacity < 255);

    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height), Is.EqualTo((width, height)));
      Assert.That(file.HasClearCanvas, Is.EqualTo(isClear));
      Assert.That(Sai2File.ToRawImage(file).PixelData, Is.EqualTo(image.PixelData));
      Assert.That(file.Layers.Single().Name, Is.EqualTo("Layer1"));
      Assert.That(Sai2File.ReadImageInfo(data.AsSpan(0, 64)), Is.EqualTo(new ImageInfo(width, height, 32, "Rgba32", "DPCM", 1)));
      Assert.That(data.Length % 4, Is.Zero);
    });

    var layer = file.Draw(file.Layers[0]).PixelData;
    for (var i = 0; i < layer.Length; i += 4) {
      Assert.That(layer[i + 3], Is.EqualTo(image.PixelData[i + 3]));
      for (var c = 0; c < 3; ++c)
        if (Math.Abs(layer[i + c] - image.PixelData[i + c]) > (layer[i + 3] < 4 ? 2 : 0))
          Assert.Fail($"The dot {i / 4} of the layer has {layer[i + c]} instead of {image.PixelData[i + c]} at an opacity of {layer[i + 3]}.");
    }
  }

  [Test]
  [Category("Unit")]
  public void TheResolution_IsKept_AndTheSamePictureMakesTheSameFile() {
    var image = _Picture(20, 20, false, new() { DpiX = 240 });
    var first = Sai2Writer.ToBytes(Sai2File.FromRawImage(image));

    Assert.That(Sai2Writer.ToBytes(Sai2File.FromRawImage(image)), Is.EqualTo(first));
    Assert.That(Sai2File.ToRawImage(Sai2Reader.FromBytes(first)).Metadata?.DpiX, Is.EqualTo(240).Within(0.001));
  }

  [Test]
  [Category("Unit")]
  public void AFileThatWasRead_IsWrittenAsItWas() {
    byte[] data = [.. Sai2Writer.ToBytes(Sai2File.FromRawImage(_Picture(9, 9, true))), 1, 2, 3];

    Assert.That(Sai2Writer.ToBytes(Sai2Reader.FromBytes(data)), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void PicturesThatCannotBe_AreRefused() {
    Assert.That(() => Sai2File.FromRawImage(null!), Throws.ArgumentNullException);
    Assert.That(() => Sai2File.FromRawImage(new() { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[3] }), Throws.ArgumentException);
    Assert.That(() => Sai2File.FromRawImage(new() { Width = 65281, Height = 1, Format = PixelFormat.Gray8, PixelData = new byte[65281] }), Throws.ArgumentException);
  }
}
