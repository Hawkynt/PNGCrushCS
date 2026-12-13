using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.YoungPicasso.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class YoungPicassoOracleTests {

  private static void _Compare(string input, RawImage expected) {
    var scratch = Directory.CreateTempSubdirectory("deark-882");
    try {
      using var process = ExternalTool.StartOrIgnore("deark", $"-m young_picasso -od \"{scratch.FullName}\" \"{input}\"");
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
    var pixels = new byte[19 * 3 * 3];
    for (var y = 0; y < 3; ++y)
      for (var x = 0; x < 19; ++x) {
        var at = (y * 19 + x) * 3;
        pixels[at] = pixels[at + 1] = pixels[at + 2] = (byte)((x * 3 + y * 5 + x * y) % 7 < 3 ? 0 : 255);
      }
    var expected = new RawImage { Width = 19, Height = 3, Format = PixelFormat.Rgb24, PixelData = pixels };
    var scratch = Directory.CreateTempSubdirectory("writer-882");
    try {
      var input = Path.Combine(scratch.FullName, "writer.yp");
      File.WriteAllBytes(input, YoungPicassoFile.ToBytes(YoungPicassoFile.FromRawImage(expected)));
      _Compare(input, expected);
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  [Test]
  public void ArchivedSamplesAgreeWithDeark() {
    var root = Environment.GetEnvironmentVariable("YOUNGPICASSO_CORPUS");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Ignore("Set YOUNGPICASSO_CORPUS to the extracted sample corpus.");
    var samples = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(path => new[] { ".yp" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)).ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      var bytes = File.ReadAllBytes(sample);
      var file = YoungPicassoFile.FromSpan(bytes);
      var raw = YoungPicassoFile.ToRawImage(file);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.YoungPicasso), sample);
      Assert.That((YoungPicassoFile.ReadImageInfo(bytes)!.Value.Width, YoungPicassoFile.ReadImageInfo(bytes)!.Value.Height), Is.EqualTo((raw.Width, raw.Height)), sample);
      _Compare(sample, raw);
      Assert.That(YoungPicassoFile.ToRawImage(YoungPicassoFile.FromSpan(YoungPicassoFile.ToBytes(file))).ToRgb24(), Is.EqualTo(raw.ToRgb24()), sample);
    }
  }
}
