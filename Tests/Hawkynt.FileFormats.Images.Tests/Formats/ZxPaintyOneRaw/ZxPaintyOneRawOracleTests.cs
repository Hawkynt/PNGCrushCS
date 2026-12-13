using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.ZxPaintyOneRaw.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class ZxPaintyOneRawOracleTests {
  private static void _Compare(string input, RawImage expected) {
    var scratch = Directory.CreateTempSubdirectory("recoil-885");
    try {
      var output = Path.Combine(scratch.FullName, "decoded.png");
      using var process = ExternalTool.StartOrIgnore("recoil2png", $"-o \"{output}\" \"{input}\"");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(30000)) { process.Kill(); Assert.Fail("RECOIL timed out."); }
      Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
      var actual = FormatRegistry.Read(new FileInfo(output));
      Assert.That(actual, Is.Not.Null);
      Assert.That((actual!.Width, actual.Height), Is.EqualTo((expected.Width, expected.Height)));
      Assert.That(actual.ToRgb24(), Is.EqualTo(expected.ToRgb24()));
    } finally { scratch.Delete(recursive: true); }
  }
  [Test]
  public void ExternalDecoderReadsWriterPixels() {
    var codes = new byte[768];
    for (var i = 0; i < codes.Length; ++i)
      codes[i] = (byte)((i % 64) | ((i & 1) << 7));
    var file = new ZxPaintyOneRawFile { Screen = codes };
    var scratch = Directory.CreateTempSubdirectory("writer-885");
    try {
      var input = Path.Combine(scratch.FullName, "writer.raw");
      File.WriteAllBytes(input, ZxPaintyOneRawFile.ToBytes(file));
      _Compare(input, ZxPaintyOneRawFile.ToRawImage(file));
    } finally { scratch.Delete(recursive: true); }
  }
  [Test]
  public void ArchivedSamplesAgreeWithRecoil() {
    var root = Environment.GetEnvironmentVariable("ZXPAINTYONERAW_CORPUS");
    if (string.IsNullOrWhiteSpace(root)) Assert.Ignore("Set the corpus directory to run archived sample tests.");
    var samples = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories).Where(p => Path.GetExtension(p).Equals(".raw", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      var data = File.ReadAllBytes(sample);
      var file = ZxPaintyOneRawFile.FromSpan(data);
      _Compare(sample, ZxPaintyOneRawFile.ToRawImage(file));
      Assert.That(ZxPaintyOneRawFile.ToBytes(file), Is.EqualTo(data));
    }
  }
}
