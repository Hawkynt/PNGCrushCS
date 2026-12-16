using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.J2v;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.J2v;

/// <summary>Optional independent decoder checks; no game assets or external source are vendored.</summary>
[TestFixture]
[Category("Conformance")]
[Category("Slow")]
public sealed class J2vNihavOracle {

  [Test]
  public void EverySuppliedSampleMatchesNihav() {
    var directory = Environment.GetEnvironmentVariable("J2V_SAMPLE_DIR");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set J2V_SAMPLE_DIR to the extracted dexvert J2V sample corpus.");
    var files = Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(static path => string.Equals(Path.GetExtension(path), ".j2v", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var file in files)
      Compare(File.ReadAllBytes(file));
  }

  internal static void Compare(byte[] bytes) {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrEmpty(executable) || !File.Exists(executable))
      Assert.Inconclusive("Set NA_GAME_TOOL to the NihAV game-tool executable.");
    FFmpegOracle.RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("j2v-oracle-");
    try {
      var input = Path.Combine(directory.FullName, "input.j2v");
      var avi = Path.Combine(directory.FullName, "oracle.avi");
      var raw = Path.Combine(directory.FullName, "oracle.rgb");
      File.WriteAllBytes(input, bytes);
      _Run(executable!, "-f", "jazz2", input, avi);
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y", "-i", avi,
        "-map", "0:v:0", "-an", "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "rgb24", raw);

      var container = J2vContainer.FromBytes(bytes);
      var stream = J2vContainer.Streams(container).Single();
      var decoder = VideoFormatRegistry.CreateDecoder(stream);
      var expected = new byte[checked(stream.Width * stream.Height * 3)];
      using var oracle = File.OpenRead(raw);
      long frame = 0;
      foreach (var packet in J2vContainer.ReadPackets(container)) {
        oracle.ReadExactly(expected);
        Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
        Assert.That(picture.ToRgb24(), Is.EqualTo(expected), $"J2V oracle frame {frame}");
        ++frame;
      }
      Assert.That(frame, Is.EqualTo(stream.DeclaredFrameCount));
      Assert.That(oracle.ReadByte(), Is.EqualTo(-1), "Oracle produced extra frames.");
    } finally {
      directory.Delete(true);
    }
  }

  private static void _Run(string executable, params string[] arguments) {
    var start = new ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Oracle failed to start.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(300_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("J2V oracle timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
  }
}
