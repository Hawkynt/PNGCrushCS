using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Ivr;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ivr;

/// <summary>Independent decoded-stream comparison of the public recordings and their packet copies.</summary>
[TestFixture]
[Category("ExternalTool")]
[Category("Slow")]
public sealed class IvrCorpusTests {

  [TestCase("GallatinForest.com2.ivr")]
  [TestCase("Opener_rm_hi.ivr")]
  [TestCase("SherwinWilliamsCommercial.ivr")]
  public void PacketCopyPreservesDecodedVideoAndAudio(string name) {
    var samples = Environment.GetEnvironmentVariable("IVR_SAMPLES");
    if (string.IsNullOrWhiteSpace(samples))
      Assert.Inconclusive("Set IVR_SAMPLES to the corpus from https://samples.mplayerhq.hu/real/ivr/.");
    FFmpegOracle.RequireAvailable();

    var path = Path.Combine(samples!, name);
    Assert.That(File.Exists(path), Is.True, path);
    var file = File.ReadAllBytes(path);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Ivr));
    var container = IvrContainer.FromBytes(file);
    var streams = IvrContainer.Streams(container);
    var writer = IvrWriter.Create(container);
    foreach (var packet in IvrContainer.ReadPackets(container))
      writer.WritePacket(packet);

    var copy = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".ivr");
    try {
      File.WriteAllBytes(copy, writer.Finish());
      foreach (var stream in streams.Where(s => s.Kind is MediaStreamKind.Video or MediaStreamKind.Audio)) {
        var originalHashes = _FrameHashes(path, stream);
        var copiedHashes = _FrameHashes(copy, stream);
        Assert.That(originalHashes, Is.Not.Empty, $"stream {stream.Index}");
        Assert.That(copiedHashes, Is.EqualTo(originalHashes), $"stream {stream.Index} ({stream.Codec})");
      }
    } finally {
      File.Delete(copy);
    }
  }

  private static string[] _FrameHashes(string path, MediaStreamInfo stream) {
    var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-f", "ivr", "-i", path, "-map", $"0:{stream.Index}" })
      start.ArgumentList.Add(argument);
    if (stream.Kind == MediaStreamKind.Video) {
      start.ArgumentList.Add("-pix_fmt");
      start.ArgumentList.Add("rgb24");
    } else {
      start.ArgumentList.Add("-c:a");
      start.ArgumentList.Add("pcm_s16le");
    }
    foreach (var argument in new[] { "-f", "framemd5", "-" })
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg did not start.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"FFmpeg timed out reading {path}.");
    }

    Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
    return stdout.GetAwaiter().GetResult().Split('\n')
      .Select(static line => line.Trim())
      .Where(static line => line.Length != 0 && !line.StartsWith('#'))
      .ToArray();
  }
}
