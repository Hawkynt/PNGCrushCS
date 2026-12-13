using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class LotusManuscriptConversionTests {

  [Test]
  public void ConvertBatch_PngToNativeAndBack() {
    using var scratch = new ScratchFolder("batch-837");
    var source = scratch.Sub("in");
    var middle = scratch.Sub("native");
    var destination = scratch.Sub("out");
    var png = ViewerTestPictures.WritePng(source, "source.png", 24, 3, 255, 255, 255);
    var toNative = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(ImageFormat.LotusManuscript)!, middle, overwrite: true);
    Assert.That(toNative.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var native = middle.GetFiles().Single();
    var toPng = ConversionService.ConvertBatch([native], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(toPng.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    Assert.That(FormatRegistry.Read(destination.GetFiles("*.png").Single())!.ToRgb24(),
      Is.EqualTo(FormatRegistry.Read(png)!.ToRgb24()));
  }
}
