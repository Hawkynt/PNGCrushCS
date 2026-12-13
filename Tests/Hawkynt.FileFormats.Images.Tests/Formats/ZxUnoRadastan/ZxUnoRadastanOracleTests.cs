using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.ZxUnoRadastan.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class ZxUnoRadastanOracleTests {
  private static void _Compare(string input, RawImage expected) {
    var scratch = Directory.CreateTempSubdirectory("recoil-884");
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
    var indices = new byte[128 * 96];
    for (var i = 0; i < indices.Length; ++i)
      indices[i] = (byte)((i + i / 128) % 16);
    var codes = new byte[16];
    for (var i = 0; i < codes.Length; ++i)
      codes[i] = (byte)(i * 17);
    var file = new ZxUnoRadastanFile { PixelData = indices, PaletteCodes = codes };
    var scratch = Directory.CreateTempSubdirectory("writer-884");
    try {
      var input = Path.Combine(scratch.FullName, "writer.rad");
      File.WriteAllBytes(input, ZxUnoRadastanFile.ToBytes(file));
      _Compare(input, ZxUnoRadastanFile.ToRawImage(file));
    } finally { scratch.Delete(recursive: true); }
  }
  [Test]
  public void ArchivedSamplesAgreeWithRecoil() {
    var root = Environment.GetEnvironmentVariable("ZXUNORADASTAN_CORPUS");
    if (string.IsNullOrWhiteSpace(root)) Assert.Ignore("Set the corpus directory to run archived sample tests.");
    var samples = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories).Where(p => Path.GetExtension(p).Equals(".rad", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      var data = File.ReadAllBytes(sample);
      var file = ZxUnoRadastanFile.FromSpan(data);
      _Compare(sample, ZxUnoRadastanFile.ToRawImage(file));
      Assert.That(ZxUnoRadastanFile.ToBytes(file), Is.EqualTo(data));
    }
  }
}
