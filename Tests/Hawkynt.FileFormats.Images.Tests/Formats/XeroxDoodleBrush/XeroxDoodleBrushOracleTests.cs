using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.XeroxDoodleBrush.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class XeroxDoodleBrushOracleTests {

  [Test]
  public void ExternalDecoderReadsWriterPixels() {
    var pixels = new byte[17 * 3];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)((i * 13 + i / 17) % 7 < 3 ? 0 : 255);
    var raw = new RawImage { Width = 17, Height = 3, Format = PixelFormat.Gray8, PixelData = pixels };
    var scratch = Directory.CreateTempSubdirectory("oracle-881");
    try {
      var input = Path.Combine(scratch.FullName, "writer.brush");
      File.WriteAllBytes(input, XeroxDoodleBrushFile.ToBytes(XeroxDoodleBrushFile.FromRawImage(raw)));
      using var process = ExternalTool.StartOrIgnore("brushtopbm", $"\"{input}\"");
      using var output = new MemoryStream();
      var copying = process.StandardOutput.BaseStream.CopyToAsync(output);
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(30000)) {
        process.Kill();
        Assert.Fail("brushtopbm timed out.");
      }
      copying.GetAwaiter().GetResult();
      Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
      var actual = FormatRegistry.Read(output.ToArray());
      Assert.That(actual, Is.Not.Null);
      Assert.That((actual!.Width, actual.Height), Is.EqualTo((raw.Width, raw.Height)));
      Assert.That(actual.ToRgb24(), Is.EqualTo(raw.ToRgb24()));
    } finally {
      scratch.Delete(recursive: true);
    }
  }
}
