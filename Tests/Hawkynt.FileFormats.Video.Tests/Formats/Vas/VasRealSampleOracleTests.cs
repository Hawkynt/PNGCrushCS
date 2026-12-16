using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Vas.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class VasRealSampleOracleTests {

  [Test]
  public void RealFilesMatchNihavFrameForFrame() {
    var root = Environment.GetEnvironmentVariable("VAS_SAMPLES");
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)
        || string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
      Assert.Inconclusive("Set VAS_SAMPLES and NA_GAME_TOOL to the game corpus and NihAV Game Tool 0.6.0.");
    FFmpegOracle.RequireAvailable();

    var paths = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(p => Path.GetExtension(p).Equals(".vas", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(paths, Is.Not.Empty);
    foreach (var path in paths) {
      var input = Path.GetFullPath(path);
      var container = VasContainer.FromFile(new(input));
      var stream = VasContainer.Streams(container).Single();
      var pictures = VideoIO.Decode(VasContainer.ReadPackets(container), stream, VideoFormatRegistry.CreateDecoder)
        .Select(f => f.Image.ToRgb24()).ToArray();
      Assert.That(pictures.Length, Is.EqualTo(stream.DeclaredFrameCount), input);
      var output = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
      try {
        var info = new ProcessStartInfo(Path.GetFullPath(executable!)) {
          WorkingDirectory = Path.GetDirectoryName(input)!,
          RedirectStandardOutput = true,
          RedirectStandardError = true,
          UseShellExecute = false,
        };
        foreach (var arg in new[] { "-f", "vas", input, output })
          info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000)) {
          process.Kill(entireProcessTree: true);
          Assert.Fail($"{input}: NihAV timed out.");
        }
        Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
        Assert.That(File.Exists(output), Is.True, input);
        var oracleStream = AviContainer.Streams(AviContainer.FromFile(new(output))).First(s => s.Kind == MediaStreamKind.Video);
        Assert.That(oracleStream.Width, Is.EqualTo(stream.Width), input);
        Assert.That(oracleStream.Height, Is.EqualTo(stream.Height), input);
        var (decoded, diagnostic, rgb) = FFmpegOracle.TryDecodePictures(output, stream.Width, stream.Height, pictures.Length);
        Assert.That(decoded, Is.True, $"{input}: {diagnostic}");
        Assert.That(rgb, Is.EqualTo(pictures.SelectMany(p => p).ToArray()), input);
      } finally {
        File.Delete(output);
      }
    }
  }
}
