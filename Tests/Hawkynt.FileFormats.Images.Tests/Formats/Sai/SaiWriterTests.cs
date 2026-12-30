using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using NUnit.Framework;

namespace FileFormat.Sai.Tests;

[TestFixture]
public sealed class SaiWriterTests {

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
  [TestCase(16, 48)]
  [TestCase(17, 49)]
  [TestCase(257, 300)]
  [TestCase(3000, 7)]
  [Category("Unit")]
  public void AnOpaquePicture_ComesBackAsItWas(int width, int height) {
    var image = _Picture(width, height, true);
    var data = SaiWriter.ToBytes(SaiFile.FromRawImage(image));
    var file = SaiReader.FromBytes(data);

    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height), Is.EqualTo((width, height)));
      Assert.That(SaiFile.ToRawImage(file).PixelData, Is.EqualTo(image.PixelData));
      Assert.That(file.Layers.Single().Name, Is.EqualTo("Layer1"));
      Assert.That(file.Draw(file.Layers[0]).PixelData, Is.EqualTo(image.PixelData));
      Assert.That(SaiFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(width, height, 32, "Rgba32", "RLE", 1)));
      Assert.That(SaiVolume.HasSignature(data.AsSpan(0, 16)), Is.True);
      Assert.That(data.Length % 4096, Is.Zero);
    });
  }

  [Test]
  [Category("Unit")]
  public void AClearPicture_KeepsItsOpacityAndTheColoursThatShow() {
    var image = _Picture(300, 200, false);
    var back = SaiFile.ToRawImage(SaiFile.FromRawImage(image)).PixelData;

    for (var i = 0; i < back.Length; i += 4) {
      int alpha = image.PixelData[i + 3];
      Assert.That(back[i + 3], Is.EqualTo(alpha));
      for (var c = 0; c < 3; ++c)
        if (Math.Abs(back[i + c] - image.PixelData[i + c]) > alpha switch { 0 => 255, < 5 => 2, _ => 0 })
          Assert.Fail($"The dot {i / 4} has {back[i + c]} instead of {image.PixelData[i + c]} at an opacity of {alpha}.");
    }
  }

  [Test]
  [Category("Unit")]
  public void TheSmallPicture_IsOnWhite() {
    var pixels = new byte[400 * 200 * 4];
    for (var i = 0; i < pixels.Length / 2; i += 4)
      (pixels[i], pixels[i + 3]) = (200, 255);
    var small = SaiFile.FromRawImage(new() { Width = 400, Height = 200, Format = PixelFormat.Rgba32, PixelData = pixels }).Thumbnail!;

    Assert.That((small.Width, small.Height), Is.EqualTo((100, 50)));
    Assert.That(small.PixelData[..4], Is.EqualTo(new byte[] { 0, 0, 200, 255 }));
    Assert.That(small.PixelData[^4..], Is.EqualTo(new byte[] { 255, 255, 255, 255 }));
  }

  /// <summary>Above 511 blocks there is a second table, and a file goes on behind it.</summary>
  [Test]
  [Category("Unit")]
  public void ALargePicture_NeedsSeveralTables() {
    var pixels = new byte[1000 * 900 * 4];
    new Random(1).NextBytes(pixels);
    for (var i = 3; i < pixels.Length; i += 4)
      pixels[i] = 255;
    var data = SaiWriter.ToBytes(SaiFile.FromRawImage(new() { Width = 1000, Height = 900, Format = PixelFormat.Rgba32, PixelData = pixels }));

    Assert.That(data.Length, Is.GreaterThan(2 * 512 * 4096));
    Assert.That(SaiFile.ToRawImage(SaiReader.FromBytes(data)).PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void TheResolution_IsKept_AndTheSamePictureMakesTheSameFile() {
    var image = _Picture(20, 20, false, new() { DpiX = 240 });
    var first = SaiWriter.ToBytes(SaiFile.FromRawImage(image));

    Assert.That(SaiWriter.ToBytes(SaiFile.FromRawImage(image)), Is.EqualTo(first));
    Assert.That(SaiFile.ToRawImage(SaiReader.FromBytes(first)).Metadata?.DpiX, Is.EqualTo(240));
  }

  [Test]
  [Category("Unit")]
  public void AFileThatWasRead_IsWrittenAsItWas() {
    var data = SaiBuilder.Build(9, 9, [new(2, "A") { Paint = SaiBuilder.Fill(1, 2, 3) }, new(3, "B") { Kind = SaiLayerKind.Linework }]);

    Assert.That(SaiWriter.ToBytes(SaiReader.FromBytes(data)), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void PicturesThatCannotBe_AreRefused() {
    Assert.That(() => SaiFile.FromRawImage(null!), Throws.ArgumentNullException);
    Assert.That(() => SaiFile.FromRawImage(new() { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[3] }), Throws.ArgumentException);
    Assert.That(() => SaiFile.FromRawImage(new() { Width = 65521, Height = 1, Format = PixelFormat.Gray8, PixelData = new byte[65521] }), Throws.ArgumentException);
  }

  /// <summary>A real document taken apart and put together anew differs only in the numbers of its header and in its times.</summary>
  [TestCase("Eve")]
  [TestCase("MeltAwayYourSorrowsFIN")]
  [TestCase("tower")]
  [Category("Integration")]
  public void ARealDocumentPutTogetherAnew_IsTheSame(string name) {
    var path = Path.Combine(Environment.GetEnvironmentVariable("SAI_SAMPLES") ?? string.Empty, name + ".sai");
    if (!File.Exists(path))
      Assert.Ignore("SAI_SAMPLES does not name the folder of the samples.");

    var data = File.ReadAllBytes(path);
    var volume = new SaiVolume(data);
    var files = new List<(string Path, byte[] Data)>();
    foreach (var file in volume.Paths) {
      var folder = file[..(file.LastIndexOf('/') + 1)];
      if (folder != "/" && files.All(known => known.Path != folder))
        files.Add((folder, []));
      files.Add((file, volume.Read(file)!));
    }

    var made = SaiVolumeWriter.Write(files, 1, 1);

    Assert.That(made, Has.Length.EqualTo(data.Length));
    var different = Enumerable.Range(0, data.Length / 4096).Count(i => !data.AsSpan(i * 4096, 4096).SequenceEqual(made.AsSpan(i * 4096, 4096)));

    // The first table, the header, and one or two blocks for each of the folders.
    Assert.That(different, Is.LessThanOrEqualTo(6));
  }
}
