using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class NokiaStartupLogoConversionTests {

  [Test]
  public void ConvertBatch_PngToNslAndBack_KeepsMonochromePixels() {
    using var scratch = new ScratchFolder("batch-nsl");
    var source = scratch.Sub("in");
    var middle = scratch.Sub("nsl");
    var destination = scratch.Sub("out");
    var png = ViewerTestPictures.WritePng(source, "logo.png", 84, 48, 0, 0, 0);

    var toNsl = ConversionService.ConvertBatch([png], FormatRegistry.GetEntry(ImageFormat.NokiaStartupLogo)!, middle, overwrite: true);
    Assert.That(toNsl.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var logo = middle.GetFiles("*.nsl").Single();

    var toPng = ConversionService.ConvertBatch([logo], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(toPng.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    Assert.That(FormatRegistry.Read(destination.GetFiles("*.png").Single())!.ToRgb24(),
      Is.EqualTo(FormatRegistry.Read(png)!.ToRgb24()));
  }
}
