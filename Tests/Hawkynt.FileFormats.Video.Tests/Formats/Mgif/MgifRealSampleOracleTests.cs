using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Mgif;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mgif;

/// <summary>Independent comparison against NihAV 0.6.0; game data is supplied separately.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class MgifRealSampleOracleTests {

  [Test]
  public void RealCorpus_MatchesNihavAndRemuxesExactly() {
    var tool = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    var directory = Environment.GetEnvironmentVariable("MGIF_SAMPLE_DIR");
    if (string.IsNullOrWhiteSpace(tool) || string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set NA_GAME_TOOL and MGIF_SAMPLE_DIR to the NihAV executable and game MGF corpus.");
    FFmpegOracle.RequireAvailable();
    var samples = Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(f => string.Equals(Path.GetExtension(f), ".mgf", StringComparison.OrdinalIgnoreCase)).ToArray();
    if (samples.Length == 0)
      Assert.Inconclusive("No MGF files found in MGIF_SAMPLE_DIR.");

    var scratch = Directory.CreateTempSubdirectory("mgif-corpus");
    try {
      foreach (var sample in samples) {
        var file = File.ReadAllBytes(sample);
        Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Mgif), sample);
        var container = MgifContainer.FromBytes(file);
        var streams = MgifContainer.Streams(container);
        var packets = MgifContainer.ReadPackets(container).ToArray();
        Assert.That(VideoIO.Mux<MgifWriter>(streams, packets), Is.EqualTo(file), sample);
        var decoder = MgifVideoDecoder.Create(streams[0]);
        var rgb = packets.Where(p => p.StreamIndex == 0).SelectMany(p => {
          Assert.That(decoder.TryDecode(p, out var frame), Is.True, sample);
          return frame.ToRgb24();
        }).ToArray();
        var frames = rgb.Length / (320 * 180 * 3);
        var avi = Path.Combine(scratch.FullName, Guid.NewGuid() + ".avi");
        _Run(tool!, "-f", "mgif", sample, avi);
        var (ok, detail, expected) = FFmpegOracle.TryDecodePictures(avi, 320, 180, frames);
        Assert.That(ok, Is.True, sample + ": " + detail);
        Assert.That(rgb, Is.EqualTo(expected), sample);

        var audioPackets = packets.Where(p => p.StreamIndex == 1).ToArray();
        if (audioPackets.Length == 0)
          continue;
        var audio = MgifAudioDecoder.Create(streams[1]);
        var pcm = audioPackets.SelectMany(audio.Decode).ToArray();
        var raw = Path.Combine(scratch.FullName, Guid.NewGuid() + ".pcm");
        _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y", "-i", avi,
          "-map", "0:a:0", "-c:a", "pcm_s16le", "-f", "s16le", raw);
        var bytes = File.ReadAllBytes(raw);
        Assert.That(bytes.Length, Is.EqualTo(pcm.Length * 2), sample);
        var expectedPcm = new short[pcm.Length];
        for (var i = 0; i < expectedPcm.Length; ++i)
          expectedPcm[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2));
        Assert.That(pcm, Is.EqualTo(expectedPcm), sample);
      }
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  private static void _Run(string executable, params string[] arguments) {
    var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    if (!process.WaitForExit(120000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail(executable + " exceeded its time limit.");
    }
    Assert.That(process.ExitCode, Is.Zero, executable);
  }
}
