using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class XFaceConversionTests {

  [Test]
  public void ConvertBatch_XFaceToAndFromPngTiffAndJpeg() {
    using var scratch = new ScratchFolder("batch-xface");
    var entry = FormatRegistry.GetEntry(ImageFormat.XFace)!;
    Assert.That(FormatRegistry.SupportedWriteFormats, Does.Contain(entry));

    // Given two header fields, which are listed and open as two pictures.
    var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fields.xface"));
    Assert.That(FolderModel.IsReadable(file), Is.True);
    Assert.That(entry.LoadAllRawImages!(file), Has.Count.EqualTo(2));
    var picture = FormatRegistry.Read(file)!;

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      // When the face is converted to a picture and back, then no pixel has changed.
      var target = scratch.Sub("to-" + format);
      var results = ConversionService.ConvertBatch([file], FormatRegistry.GetEntry(format)!, target, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());
      var middle = target.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).First();
      var back = scratch.Sub("from-" + format);
      results = ConversionService.ConvertBatch([middle], entry, back, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty, format.ToString());

      var written = back.GetFiles("*.xface").Single();
      Assert.That(FormatRegistry.DetectFromFile(written), Is.EqualTo(ImageFormat.XFace));
      Assert.That(FormatRegistry.Read(written)!.ToRgb24(), Is.EqualTo(picture.ToRgb24()), format.ToString());
    }
  }
}
