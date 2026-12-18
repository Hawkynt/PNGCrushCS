using System;
using System.Diagnostics;
using System.IO;
using FileFormat.Core;
using FileFormat.Mux;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mux;

[TestFixture]
public sealed class MuxEncoderOracleTests {

  [Test]
  [Category("ExternalTool")]
  public void NihavReadsNativePacketCopy() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Ignore("Set NA_GAME_TOOL to the NihAV na_game_tool executable.");
    FFmpegOracle.RequireAvailable();

    var original = MuxContainerTests.CreateFixture(0, canonical: true);
    var container = MuxContainer.FromBytes(original);
    var directory = Directory.CreateTempSubdirectory("mux-oracle");
    try {
      var input = Path.Combine(directory.FullName, "copy.mux");
      var output = Path.Combine(directory.FullName, "decoded.avi");
      File.WriteAllBytes(input, VideoIO.Mux<MuxWriter>(MuxContainer.Streams(container), MuxContainer.ReadPackets(container)));
      _Run(executable!, "-ifmt", "mux", input, "-ofmt", "avi", output);

      var (decoded, diagnostics, pixels) = FFmpegOracle.TryDecodePictures(output, 2, 2, 2);
      Assert.That(decoded, Is.True, diagnostics);
      var expected = new byte[] { 10, 0, 0, 10, 0, 0, 10, 0, 0, 10, 0, 0,
        20, 0, 0, 20, 0, 0, 20, 0, 0, 20, 0, 0 };
      Assert.That(pixels, Is.EqualTo(expected), "Palette changes must take effect at the matching sync.");

      var audio = Path.Combine(directory.FullName, "decoded.pcm");
      _Run(FFmpegOracle.ExecutablePath!, "-v", "error", "-y", "-i", output, "-map", "0:a:0", "-c:a", "pcm_u8", "-f", "u8", audio);
      Assert.That(File.ReadAllBytes(audio), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5 }));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static void _Run(string executable, params string[] arguments) {
    var info = new ProcessStartInfo(executable) {
      UseShellExecute = false,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    foreach (var argument in arguments)
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info) ?? throw new InvalidOperationException("Oracle could not start.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("Oracle timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
  }
}
