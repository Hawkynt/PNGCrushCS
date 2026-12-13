using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.FunnyPaint.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class FunnyPaintOracleTests {
  private static RawImage _Fixture() {
    var pixels = new byte[16 * 3 * 3];
    for (var i = 0; i < pixels.Length; ++i) pixels[i] = (byte)((i / 3 % 5 == 0) ? 255 : 0);
    return new() { Width = 16, Height = 3, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static void _Compare(string input, RawImage expected) {
    var folder = Directory.CreateTempSubdirectory("recoil-814-");
    try {
      var output = Path.Combine(folder.FullName, "decoded.png");
      using var process = ExternalTool.StartOrIgnore("recoil2png", $"-o \"{output}\" \"{input}\"");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(30000)) { process.Kill(); Assert.Fail("RECOIL timed out."); }
      Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
      var actual = FormatRegistry.Read(new FileInfo(output));
      Assert.That(actual, Is.Not.Null);
      Assert.That((actual!.Width, actual.Height), Is.EqualTo((expected.Width, expected.Height)));
      Assert.That(actual.ToRgb24(), Is.EqualTo(expected.ToRgb24()));
    } finally { folder.Delete(recursive: true); }
  }
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(4)]
  [TestCase(8)]
  [TestCase(16)]
  public void ExternalDecoderReadsWriterPixels(int depth) {
    var file = FunnyPaintFile.FromRawImage(_Fixture(), (byte)depth);
    var folder = Directory.CreateTempSubdirectory("writer-814-");
    try {
      var path = Path.Combine(folder.FullName, "writer.fun");
      File.WriteAllBytes(path, FunnyPaintFile.ToBytes(file));
      _Compare(path, FunnyPaintFile.ToRawImage(file));
    } finally { folder.Delete(recursive: true); }
  }
  [Test]
  public void ArchivedSamplesAgreeWithRecoil() {
    var root = Environment.GetEnvironmentVariable("FUNNYPAINT_CORPUS");
    if (string.IsNullOrWhiteSpace(root)) Assert.Ignore("Set the archived sample directory.");
    var samples = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories).Where(p => Path.GetExtension(p).Equals(".fun", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      var data = File.ReadAllBytes(sample);
      var file = FunnyPaintFile.FromSpan(data);
      _Compare(sample, FunnyPaintFile.ToRawImage(file));
      Assert.That(FunnyPaintFile.ToBytes(file), Is.EqualTo(data));
    }
  }
}
