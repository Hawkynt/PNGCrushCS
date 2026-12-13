using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.AppleVolumeLabel.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class AppleVolumeLabelOracleTests {

  [Test]
  public void ExternalDecoderReadsWriterPixels() {
    var pixels = new byte[16 * 12];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)((i * 13 + i / 16) % 7 < 3 ? 0 : 255);
    var raw = new RawImage { Width = 16, Height = 12, Format = PixelFormat.Gray8, PixelData = pixels };
    var scratch = Directory.CreateTempSubdirectory("oracle-789");
    try {
      var input = Path.Combine(scratch.FullName, "writer.disk_label");
      File.WriteAllBytes(input, AppleVolumeLabelFile.ToBytes(AppleVolumeLabelFile.FromRawImage(raw)));
      using var process = ExternalTool.StartOrIgnore("deark", $"-m applevol -od \"{scratch.FullName}\" \"{input}\"");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(30000)) {
        process.Kill();
        Assert.Fail("Deark timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
      var output = scratch.GetFiles("*.png").Single();
      var actual = FormatRegistry.Read(output);
      Assert.That(actual, Is.Not.Null);
      Assert.That((actual!.Width, actual.Height), Is.EqualTo((raw.Width, raw.Height)));
      Assert.That(actual.ToRgb24(), Is.EqualTo(raw.ToRgb24()));
    } finally {
      scratch.Delete(recursive: true);
    }
  }
}
