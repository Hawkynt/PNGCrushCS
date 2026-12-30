using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.YanagisawaPic.Tests;

[TestFixture]
public sealed class YanagisawaPicFormatTests {

  private static IEnumerable<string> _Names() => YanagisawaPicTests.FixtureNames();

  [TestCaseSource(nameof(_Names))]
  [Category("Unit")]
  public void APic_IsKnownByItsBytes_AndAmongTheOthersOfItsName(string name) {
    Assert.That(FormatRegistry.DetectFromBytes(YanagisawaPicTests.Bytes(name)), Is.EqualTo(ImageFormat.YanagisawaPic));
    Assert.That(FormatRegistry.DetectFromFile(new(Path.Combine(YanagisawaPicTests.Folder, name))), Is.EqualTo(ImageFormat.YanagisawaPic));
  }

  [Test]
  [Category("Unit")]
  public void ALongComment_DoesNotHideAPic() {
    var picture = new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgb24, PixelData = new byte[48] };
    foreach (var opening in new[] { "/MM/AU somebody/:", "" }) {
      var data = YanagisawaPicWriter.ToBytes(YanagisawaPicFile.FromRawImage(picture) with { Comment = [.. System.Text.Encoding.ASCII.GetBytes(opening + new string('x', 5000))] });
      _WithFile(data, static file => Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.YanagisawaPic)));
    }
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  [TestCase(ImageFormat.PsionPic)]
  [Category("Unit")]
  public void AnotherPictureNamedPic_IsNoPic(ImageFormat format) {
    var picture = new RawImage { Width = 40, Height = 30, Format = PixelFormat.Rgb24, PixelData = new byte[40 * 30 * 3] };
    _WithFile(FormatRegistry.GetEntry(format)!.ConvertFromRawImage!(picture), file => {
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format));
      Assert.That(() => YanagisawaPicReader.FromFile(file), Throws.InstanceOf<InvalidDataException>());
    });
  }

  private static void _WithFile(byte[] data, System.Action<FileInfo> check) {
    var file = new FileInfo(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".pic"));
    try {
      File.WriteAllBytes(file.FullName, data);
      check(file);
    } finally {
      file.Delete();
    }
  }
}
