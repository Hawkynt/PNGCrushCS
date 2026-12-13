using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.MagicDraw.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class MagicDrawOracleTests {
  private static void _Compare(string input, RawImage expected) {
    var scratch = Directory.CreateTempSubdirectory("recoil-839");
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
    var bytes = new byte[19200];
    for (var i = 0; i < bytes.Length; ++i)
      bytes[i] = i % 512 < 256 ? (byte)42 : (byte)i;
    var file = new MagicDrawFile { RawData = bytes };
    var scratch = Directory.CreateTempSubdirectory("writer-839");
    try {
      var input = Path.Combine(scratch.FullName, "writer.shr");
      File.WriteAllBytes(input, MagicDrawFile.ToBytes(file));
      _Compare(input, MagicDrawFile.ToRawImage(file));
    } finally { scratch.Delete(recursive: true); }
  }
  [Test]
  public void ArchivedSamplesAgreeWithRecoil() {
    var root = Environment.GetEnvironmentVariable("MAGICDRAW_CORPUS");
    if (string.IsNullOrWhiteSpace(root)) Assert.Ignore("Set the corpus directory to run archived sample tests.");
    var samples = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories).Where(p => Path.GetExtension(p).Equals(".shr", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      var data = File.ReadAllBytes(sample);
      var file = MagicDrawFile.FromSpan(data);
      _Compare(sample, MagicDrawFile.ToRawImage(file));
      Assert.That(MagicDrawFile.FromSpan(MagicDrawFile.ToBytes(file)).RawData, Is.EqualTo(file.RawData));
    }
  }
}
