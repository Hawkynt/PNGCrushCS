using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.NokiaStartupLogo.Tests;

/// <summary>Independent pixel comparisons against Deark, optionally including the archived NSL corpus.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class NokiaStartupLogoOracleTests {

  private static void _CompareWithDeark(string input, RawImage expected) {
    var output = Directory.CreateTempSubdirectory("nsl-deark");
    try {
      using var process = ExternalTool.StartOrIgnore("deark", $"-m nsl -od \"{output.FullName}\" \"{input}\"");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(30000)) {
        process.Kill();
        Assert.Fail("Deark did not finish within 30 seconds.");
      }

      Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
      var pngs = output.GetFiles("*.png");
      Assert.That(pngs, Has.Length.EqualTo(1));
      var actual = FormatRegistry.Read(pngs.Single());
      Assert.That(actual, Is.Not.Null);
      Assert.Multiple(() => {
        Assert.That((actual!.Width, actual.Height), Is.EqualTo((84, 48)));
        Assert.That(actual.ToRgb24(), Is.EqualTo(expected.ToRgb24()));
      });
    } finally {
      output.Delete(recursive: true);
    }
  }

  [Test]
  public void DearkReadsTheWriterOutput() {
    var pixels = new byte[84 * 48 * 3];
    for (var y = 0; y < 48; ++y)
      for (var x = 0; x < 84; ++x) {
        var offset = (y * 84 + x) * 3;
        pixels[offset] = pixels[offset + 1] = pixels[offset + 2] =
          (byte)((x * 3 + y * 5 + x * y) % 17 < 7 ? 0 : 255);
      }

    var expected = new RawImage { Width = 84, Height = 48, Format = PixelFormat.Rgb24, PixelData = pixels };
    var scratch = Directory.CreateTempSubdirectory("nsl-writer");
    try {
      var input = Path.Combine(scratch.FullName, "writer.nsl");
      File.WriteAllBytes(input, NokiaStartupLogoFile.ToBytes(NokiaStartupLogoFile.FromRawImage(expected)));
      _CompareWithDeark(input, expected);
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  [TestCase("frau2.nsl")]
  [TestCase("garfield.nsl")]
  [TestCase("gillian.nsl")]
  [TestCase("girl.nsl")]
  [TestCase("karer001.nsl")]
  [TestCase("karer002.nsl")]
  [TestCase("lamu.nsl")]
  [TestCase("newstartrek.nsl")]
  [TestCase("orignal.nsl")]
  [TestCase("puma.nsl")]
  [TestCase("salmahayek.nsl")]
  public void ReadsArchivedLogoExactlyAsDearkDoes(string name) {
    var corpus = Environment.GetEnvironmentVariable("NOKIA_NSL_CORPUS");
    if (string.IsNullOrWhiteSpace(corpus))
      Assert.Ignore("Set NOKIA_NSL_CORPUS to the downloaded dexvert NSL sample directory.");

    var input = Path.Combine(corpus!, name);
    Assert.That(File.Exists(input), Is.True, $"Missing corpus file: {input}");
    var data = File.ReadAllBytes(input);
    var file = NokiaStartupLogoFile.FromSpan(data);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.NokiaStartupLogo));
    Assert.That(NokiaStartupLogoFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(84, 48, 1, "Monochrome", "None")));
    Assert.That(NokiaStartupLogoFile.ToBytes(file), Is.EqualTo(data), "ancillary chunk preservation");
    _CompareWithDeark(input, NokiaStartupLogoFile.ToRawImage(file));
  }
}
