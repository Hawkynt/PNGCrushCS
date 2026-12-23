using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Kro.Tests;

/// <summary>GDAL's KRO driver, where it is installed, agrees with the reader and the writer sample for sample.</summary>
/// <remarks>
/// <c>gdal_translate</c> turns each file the writer makes into pixel-interleaved ENVI, whose data file is the raw
/// samples in little-endian order, and turns that back into KRO with its own writer, which must give the same
/// bytes. Without GDAL on the machine these are ignored; CI installs only FFmpeg.
/// </remarks>
[TestFixture]
[Category("Oracle")]
public sealed class KroGdalTests {

  private static string _Tool(string name) {
    var configured = Environment.GetEnvironmentVariable("GDAL_TRANSLATE");
    return !string.IsNullOrWhiteSpace(configured) && File.Exists(configured)
      ? Path.Combine(Path.GetDirectoryName(configured)!, name)
      : name;
  }

  private static void _Translate(params string[] arguments) {
    using var process = ExternalTool.StartOrIgnore(_Tool("gdal_translate"), string.Join(" ", arguments.Select(static a => "\"" + a + "\"")));
    var error = process.StandardError.ReadToEndAsync();
    process.StandardOutput.ReadToEnd();
    if (!process.WaitForExit(120_000)) {
      process.Kill();
      Assert.Fail("gdal_translate did not finish");
    }

    Assert.That(process.ExitCode, Is.EqualTo(0), error.Result);
  }

  private static IEnumerable<TestCaseData> Layouts() {
    foreach (var depth in new[] { 8, 16, 32 })
    foreach (var channels in new[] { 1, 2, 3, 4, 6 })
      yield return new TestCaseData(depth, channels).SetName($"Gdal_AgreesWithReaderAndWriter_{depth}bit_{channels}bands");
  }

  [TestCaseSource(nameof(Layouts))]
  public void Gdal_AgreesWithReaderAndWriter(int depth, int channels) {
    const int width = 7;
    const int height = 5;
    var bytes = depth / 8;
    var random = new Random(depth * 31 + channels);
    var payload = new byte[width * height * channels * bytes];
    random.NextBytes(payload);
    if (depth == 32)
      for (var i = 0; i < payload.Length; i += 4)
        payload[i] &= 0x7F; // keep the floats finite, so GDAL has no NaN to canonicalise

    var ours = KroWriter.ToBytes(new KroFile { Width = width, Height = height, Depth = depth, Channels = channels, PixelData = payload });

    var directory = Directory.CreateTempSubdirectory("kro-gdal-");
    try {
      var kro = Path.Combine(directory.FullName, "ours.kro");
      var envi = Path.Combine(directory.FullName, "gdal.bin");
      var back = Path.Combine(directory.FullName, "gdal.kro");
      File.WriteAllBytes(kro, ours);

      _Translate("-q", "--config", "GDAL_PAM_ENABLED", "NO", "-of", "ENVI", "-co", "INTERLEAVE=BIP", kro, envi);
      var samples = File.ReadAllBytes(envi);
      Assert.That(samples.Length, Is.EqualTo(payload.Length));
      for (var i = 0; i < payload.Length; i += bytes)
        Assert.That(samples.AsSpan(i, bytes).ToArray().Reverse(), Is.EqualTo(payload.AsSpan(i, bytes).ToArray()), $"sample {i / bytes}");

      _Translate("-q", "--config", "GDAL_PAM_ENABLED", "NO", "-of", "KRO", envi, back);
      var theirs = File.ReadAllBytes(back);
      Assert.That(theirs, Is.EqualTo(ours), "GDAL's writer gives the same file");
      Assert.That(KroReader.FromBytes(theirs).PixelData, Is.EqualTo(payload));
    } finally {
      directory.Delete(true);
    }
  }
}
