using System;
using System.IO;
using FileFormat.Core;
using FileFormat.MagickText;
using Hawkynt.FileFormats.Images;

namespace Hawkynt.FileFormats.Images.Tests.Formats.MagickText;

[TestFixture]
public sealed class MagickTextDetectionTests {

  [TestCase("modes.txt")]
  [TestCase("spaces.txt")]
  [TestCase("netscape16.txt")]
  public void Real_IsFoundByItsFirstLine(string name) {
    var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "MagickTextFixtures", name));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.MagickText));
  }

  [Test]
  public void OtherFilesNamedTxt_AreNotTaken() {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
      var bytes = FormatRegistry.GetEntry(format)!.ConvertFromRawImage!(picture);
      Assert.That(MagickTextFile.MatchesSignature(bytes), Is.False);
      Assert.Throws<InvalidDataException>(() => MagickTextReader.FromBytes(bytes));
    }

    Assert.That(MagickTextFile.MatchesSignature("Dear reader, this is a letter and not a picture."u8), Is.False);
    Assert.That(MagickTextFile.MatchesSignature("# ImageM"u8), Is.Null);
  }
}
