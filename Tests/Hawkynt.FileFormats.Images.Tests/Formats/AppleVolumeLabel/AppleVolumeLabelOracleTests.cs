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

  private static void _Compare(string input, RawImage expected) {
    var scratch = Directory.CreateTempSubdirectory("deark-789");
    try {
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
      Assert.That((actual!.Width, actual.Height), Is.EqualTo((expected.Width, expected.Height)));
      Assert.That(actual.ToRgb24(), Is.EqualTo(expected.ToRgb24()));
    } finally {
      scratch.Delete(recursive: true);
    }
  }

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
      _Compare(input, raw);
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  /// <summary>The archived labels are named <c>disk_label</c>, <c>.vollabel</c> or not at all, so every file is taken.</summary>
  [Test]
  public void ArchivedSamplesAgreeWithDeark() {
    var root = Environment.GetEnvironmentVariable("APPLEVOLUMELABEL_CORPUS");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Ignore("Set APPLEVOLUMELABEL_CORPUS to the downloaded dexvert sample directory.");
    var samples = Directory.GetFiles(root!, "*", SearchOption.AllDirectories);
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      var bytes = File.ReadAllBytes(sample);
      var file = AppleVolumeLabelFile.FromSpan(bytes);
      var raw = AppleVolumeLabelFile.ToRawImage(file);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.AppleVolumeLabel), sample);
      var info = AppleVolumeLabelFile.ReadImageInfo(bytes);
      Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((raw.Width, raw.Height)), sample);
      Assert.That(AppleVolumeLabelFile.ToBytes(file), Is.EqualTo(bytes), sample);
      _Compare(sample, raw);
    }
  }
}
