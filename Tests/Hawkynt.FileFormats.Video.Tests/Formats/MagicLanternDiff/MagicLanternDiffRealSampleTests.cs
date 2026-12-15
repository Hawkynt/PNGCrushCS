using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.MagicLanternDiff;

namespace Hawkynt.FileFormats.Video.Tests.Formats.MagicLanternDiff;

/// <summary>Checks extracted original Magic Lantern demos, without redistributing the artwork.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class MagicLanternDiffRealSampleTests {

  private static string[] _Samples() {
    var root = Environment.GetEnvironmentVariable("DIFF_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set DIFF_SAMPLES to the extracted Aminet Magic Lantern demo directory.");
    var paths = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(static p => Path.GetExtension(p).Equals(".diff", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(paths, Is.Not.Empty, "No DIFF files in the supplied sample directory.");
    return paths;
  }

  [Test]
  public void OriginalDemosProbeAndRetainCompleteFramesBeforeATruncatedChunk() {
    foreach (var path in _Samples()) {
      var file = File.ReadAllBytes(path);
      var container = MagicLanternDiffContainer.FromBytes(file);
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.MagicLanternDiff), path);
      var badSignature = (byte[])file.Clone();
      badSignature[0] ^= 1;
      Assert.That(VideoFormatRegistry.Detect(badSignature), Is.Not.EqualTo(VideoFormat.MagicLanternDiff), path);

      var packets = MagicLanternDiffContainer.ReadPackets(container).ToArray();
      Assert.That(packets, Is.Not.Empty, path);
      var frames = MagicLanternDiffContainer.ReadChunks(container)
        .Where(static c => c.Type is 11 or 12 or 22).ToArray();
      Assert.That(frames.Length, Is.EqualTo(packets.Length), path);
      var last = frames[^1];
      Assert.That(last.Data.Length, Is.GreaterThan(8), path);
      var cut = file[..(last.Offset + last.Data.Length - 1)];
      using var walk = VideoFormatRegistry.ReadPackets(cut).GetEnumerator();
      for (var i = 0; i < packets.Length - 1; ++i) {
        Assert.That(walk.MoveNext(), Is.True, $"{path}: packet {i}");
        Assert.That(walk.Current.Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()), $"{path}: packet {i}");
      }
      Assert.Throws<InvalidDataException>(() => walk.MoveNext(), path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void OriginalDemoPacketCountMatchesNihavPictures() {
    var exe = Environment.GetEnvironmentVariable("NA_EOFDEC");
    if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathFullyQualified(exe) || !File.Exists(exe))
      Assert.Inconclusive("Set NA_EOFDEC to the absolute path of the compiled na_eofdec executable.");
    foreach (var path in _Samples()) {
      var output = Path.Combine(Path.GetTempPath(), $"diff-{Guid.NewGuid():N}.avi");
      try {
        var info = new ProcessStartInfo(exe!) {
          UseShellExecute = false,
          RedirectStandardOutput = true,
          RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-f", "diff", Path.GetFullPath(path), output })
          info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000)) {
          process.Kill(entireProcessTree: true);
          Assert.Fail($"{path}: na_eofdec timed out.");
        }
        var diagnostic = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
        Assert.That(process.ExitCode, Is.Zero, $"{path}: {diagnostic}");
        Assert.That(File.Exists(output), Is.True, path);
        var avi = File.ReadAllBytes(output);
        Assert.That(VideoFormatRegistry.Detect(avi), Is.EqualTo(VideoFormat.Avi), path);
        var video = VideoFormatRegistry.ReadStreams(avi).Single(static s => s.Kind == MediaStreamKind.Video);
        var count = VideoFormatRegistry.ReadPackets(avi).Count(p => p.StreamIndex == video.Index);
        var packets = VideoFormatRegistry.ReadPackets(File.ReadAllBytes(path)).Count();
        Assert.That(count, Is.GreaterThan(0), path);
        Assert.That(packets, Is.EqualTo(count), $"{path}: DIFF packet count vs NihAV AVI pictures");
      } finally {
        File.Delete(output);
      }
    }
  }
}
