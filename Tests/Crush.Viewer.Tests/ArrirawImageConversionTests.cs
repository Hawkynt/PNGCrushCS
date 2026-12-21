using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class ArrirawImageConversionTests {
  [Test]
  public void ConvertBatch_ArgbPictureToAriAndBack_AndPreserveCfaInAriCopy() {
    using var scratch = new ScratchFolder("batch-606");
    var source = scratch.Sub("in");
    var middle = scratch.Sub("native");
    var destination = scratch.Sub("out");
    var copy = scratch.Sub("copy");
    var png = ViewerTestPictures.WritePng(source, "frame.png", 16, 12, 255, 255, 255);
    var ariEntry = FormatRegistry.GetEntry(ImageFormat.Arriraw)!;
    Assert.That(ConversionService.ConvertBatch([png], ariEntry, middle, overwrite: true).Single().Succeeded, Is.True);
    var ari = middle.GetFiles("*.ari").Single();
    Assert.That(FolderModel.IsReadable(ari), Is.True);
    var raw = FormatRegistry.Read(ari)!;
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.Cfa16));
    Assert.That(ImageBridge.ToThumbnailArgb(raw, 16), Has.Length.EqualTo(16 * 16));
    Assert.That(ConversionService.ConvertBatch([ari], ariEntry, copy, overwrite: true).Single().Succeeded, Is.True);
    Assert.That(FormatRegistry.Read(copy.GetFiles("*.ari").Single())!.PixelData, Is.EqualTo(raw.PixelData));
    Assert.That(ConversionService.ConvertBatch([ari], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true).Single().Succeeded, Is.True);
    Assert.That(FormatRegistry.Read(destination.GetFiles("*.png").Single())!.Width, Is.EqualTo(16));
  }
}
