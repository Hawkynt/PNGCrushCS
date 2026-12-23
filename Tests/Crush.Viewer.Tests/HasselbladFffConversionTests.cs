using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class HasselbladFffConversionTests {

  [Test]
  public void ConvertBatch_FffToPngUsesSensorNotMaggiReader() {
    using var scratch = new ScratchFolder("batch-599");
    var input = scratch.Sub("in");
    var destination = scratch.Sub("out");
    // Classic TIFF, Make=Hasselblad, 2x2 CFA, uncompressed 16-bit strip.
    var source = new FileInfo(Path.Combine(input.FullName, "sensor.fff"));
    File.WriteAllBytes(source.FullName, Convert.FromHexString("49492A00080000000A000001040001000000020000000101040001000000020000000201030001000000100000000301030001000000010000000601030001000000238000000F0102000B000000860000001101040001000000920000001501030001000000010000001601040001000000020000001701040001000000080000000000000048617373656C626C6164000030751879007DE880"));
    Assert.That(FormatRegistry.DetectFromFile(source), Is.EqualTo(ImageFormat.HasselbladFff));
    var conversion = ConversionService.ConvertBatch([source], FormatRegistry.GetEntry(ImageFormat.Png)!, destination, overwrite: true);
    Assert.That(conversion.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
    var result = FormatRegistry.Read(destination.GetFiles("*.png").Single())!;
    Assert.That(result.ToRgb24(), Is.EqualTo(FormatRegistry.Read(source)!.ToRgb24()));
    Assert.That(result.Width, Is.EqualTo(2));
    Assert.That(result.Height, Is.EqualTo(2));
  }
}
