using System;
using System.IO;
using FileFormat.Core;
using FileFormat.XFace;
using Hawkynt.FileFormats.Images;

namespace Hawkynt.FileFormats.Images.Tests.Formats.XFace;

[TestFixture]
public sealed class XFaceDetectionTests {

  private static FileInfo _Fixture(string name) => new(Path.Combine(AppContext.BaseDirectory, "XFaceFixtures", name));

  [Test]
  public void Field_IsFoundByItsName()
    => Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(_Fixture("fields.xface").FullName)), Is.EqualTo(ImageFormat.XFace));

  [TestCase("smiley.xface")]
  [TestCase("ffmpeg-smiley.xface")]
  public void Digits_AreFoundByTheirExtensionOnly(string name) {
    Assert.That(FormatRegistry.DetectFromFile(_Fixture(name)), Is.EqualTo(ImageFormat.XFace));
    Assert.That(XFaceFile.MatchesSignature(File.ReadAllBytes(_Fixture(name).FullName)), Is.Null);
  }

  [Test]
  public void OtherPicturesNamedXface_AreNotTaken() {
    var picture = new RawImage { Width = 48, Height = 48, Format = PixelFormat.Rgb24, PixelData = new byte[48 * 48 * 3] };
    foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
      var bytes = FormatRegistry.GetEntry(format)!.ConvertFromRawImage!(picture);
      Assert.That(XFaceFile.MatchesSignature(bytes), Is.False);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(format));
      Assert.Throws<InvalidDataException>(() => XFaceReader.FromBytes(bytes));
    }
  }
}
