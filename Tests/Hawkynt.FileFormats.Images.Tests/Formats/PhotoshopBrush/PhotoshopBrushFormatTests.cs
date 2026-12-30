using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.PhotoshopBrush.Tests;

[TestFixture]
public sealed class PhotoshopBrushFormatTests {

  private static IEnumerable<string> _Names() => PhotoshopBrushTests.FixtureNames();

  [TestCaseSource(nameof(_Names))]
  [Category("Unit")]
  public void ASetOfBrushes_IsKnownByItsBytes(string name)
    => Assert.That(FormatRegistry.DetectFromBytes(PhotoshopBrushTests.Bytes(name)), Is.EqualTo(ImageFormat.PhotoshopBrush));

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  [Category("Unit")]
  public void APictureNamedAbr_IsNoSetOfBrushes(ImageFormat format) {
    var picture = new RawImage { Width = 40, Height = 30, Format = PixelFormat.Rgb24, PixelData = new byte[40 * 30 * 3] };
    var file = new FileInfo(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".abr"));
    try {
      File.WriteAllBytes(file.FullName, FormatRegistry.GetEntry(format)!.ConvertFromRawImage!(picture));
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format));
      Assert.That(() => PhotoshopBrushReader.FromFile(file), Throws.InstanceOf<InvalidDataException>());
    } finally {
      file.Delete();
    }
  }
}
