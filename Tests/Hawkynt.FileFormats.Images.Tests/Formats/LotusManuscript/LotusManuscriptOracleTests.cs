using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.LotusManuscript.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class LotusManuscriptOracleTests {

  private static void _Compare(string input, RawImage expected) {
    var scratch = Directory.CreateTempSubdirectory("deark-837");
    try {
      using var process = ExternalTool.StartOrIgnore("deark", $"-m lotus_mscr -od \"{scratch.FullName}\" \"{input}\"");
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
      Assert.That((actual!.Width, actual.Height), Is.EqualTo((expected.Width, expected.Height)));
      Assert.That(actual.ToRgb24(), Is.EqualTo(expected.ToRgb24()));
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  [Test]
  public void ExternalDecoderReadsWriterPixels() {
    var pixels = new byte[24 * 3 * 3];
    for (var y = 0; y < 3; ++y)
      for (var x = 0; x < 24; ++x) {
        var at = (y * 24 + x) * 3;
        pixels[at] = pixels[at + 1] = pixels[at + 2] = (byte)((x * 3 + y * 5 + x * y) % 7 < 3 ? 0 : 255);
      }
    var expected = new RawImage { Width = 24, Height = 3, Format = PixelFormat.Rgb24, PixelData = pixels };
    var scratch = Directory.CreateTempSubdirectory("writer-837");
    try {
      var input = Path.Combine(scratch.FullName, "writer.bit");
      File.WriteAllBytes(input, LotusManuscriptFile.ToBytes(LotusManuscriptFile.FromRawImage(expected)));
      _Compare(input, expected);
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  [Test]
  public void ArchivedSamplesAgreeWithDeark() {
    var root = Environment.GetEnvironmentVariable("LOTUSMANUSCRIPT_CORPUS");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Ignore("Set LOTUSMANUSCRIPT_CORPUS to the extracted sample corpus.");
    var samples = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(path => new[] { ".bit", ".rle" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)).ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      var bytes = File.ReadAllBytes(sample);
      var file = LotusManuscriptFile.FromSpan(bytes);
      var raw = LotusManuscriptFile.ToRawImage(file);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.LotusManuscript), sample);
      Assert.That((LotusManuscriptFile.ReadImageInfo(bytes)!.Value.Width, LotusManuscriptFile.ReadImageInfo(bytes)!.Value.Height), Is.EqualTo((raw.Width, raw.Height)), sample);
      _Compare(sample, raw);
      Assert.That(LotusManuscriptFile.ToRawImage(LotusManuscriptFile.FromSpan(LotusManuscriptFile.ToBytes(file))).ToRgb24(), Is.EqualTo(raw.ToRgb24()), sample);
    }
  }
}
