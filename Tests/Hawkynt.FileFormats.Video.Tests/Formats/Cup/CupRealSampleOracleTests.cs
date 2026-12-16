using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Cup;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cup;

/// <summary>Compares real CUP pictures and a packet-copy output against an independent decoder.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class CupRealSampleOracleTests {

  [Test]
  public void RealPicturesMatchNihav() => CheckCorpus(false);

  internal static void CheckCorpus(bool remux) {
    var root = Environment.GetEnvironmentVariable("CUP_SAMPLES");
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set CUP_SAMPLES to the CUP sample corpus from samples.ffmpeg.org/game-formats/cup.");
    if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
      Assert.Inconclusive("Set NIHAV_GAME_TOOL to the built na_game_tool 0.6.0 executable.");
    FFmpegOracle.RequireAvailable();

    var paths = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(path => Path.GetExtension(path).Equals(".cup", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(paths, Is.Not.Empty);
    foreach (var path in paths) {
      var bytes = File.ReadAllBytes(path);
      var container = CupContainer.FromBytes(bytes);
      var stream = CupContainer.Streams(container)[0];
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Cup), path);
      var decoder = VideoFormatRegistry.CreateDecoder(stream);
      var packets = CupContainer.ReadPackets(container, 0).ToArray();
      using var expected = new MemoryStream();
      foreach (var packet in packets) {
        Assert.That(decoder.TryDecode(packet, out var image), Is.True, path);
        Assert.That(image.Width, Is.EqualTo(stream.Width), path);
        Assert.That(image.Height, Is.EqualTo(stream.Height), path);
        expected.Write(image.ToRgb24());
      }
      var directory = Directory.CreateTempSubdirectory("cup-oracle-");
      try {
        var input = path;
        if (remux) {
          input = Path.Combine(directory.FullName, "copy.cup");
          var output = VideoIO.Mux<CupWriter>(CupContainer.Streams(container), CupContainer.ReadPackets(container), CupContainer.Metadata(container));
          Assert.That(output, Is.EqualTo(bytes), path);
          File.WriteAllBytes(input, output);
        }

        var avi = Path.Combine(directory.FullName, "output.avi");
        var start = new ProcessStartInfo(executable!) {
          UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-f", "cup", input, avi })
          start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("NihAV did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000)) {
          process.Kill(entireProcessTree: true);
          Assert.Fail("NihAV timed out: " + path);
        }
        Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
        var (decoded, diagnostic, pixels) = FFmpegOracle.TryDecodePictures(avi, stream.Width, stream.Height, packets.Length);
        Assert.That(decoded, Is.True, path + ": " + diagnostic);
        Assert.That(pixels, Is.EqualTo(expected.ToArray()), path);
      } finally {
        directory.Delete(recursive: true);
      }
    }
  }
}
