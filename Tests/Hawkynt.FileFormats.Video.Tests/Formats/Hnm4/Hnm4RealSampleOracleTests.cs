using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Hnm4;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Hnm4;

[TestFixture]
public sealed class Hnm4RealSampleOracleTests {

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void RealCorpusPreservesPacketsAndExternalDecodedFrames() {
    var root = Environment.GetEnvironmentVariable("HNM4_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set HNM4_SAMPLES to extracted HNM4 files from https://samples.ffmpeg.org/game-formats/hnm/.");
    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("ffprobe is not beside ffmpeg.");
    var files = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(path => Path.GetExtension(path).Equals(".hnm", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    var scratch = Directory.CreateTempSubdirectory("hnm4-oracle");
    try {
      foreach (var path in files) {
        var data = File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Hnm4), name);
        var wrongMagic = (byte[])data.Clone();
        wrongMagic[0] ^= 1;
        Assert.That(VideoFormatRegistry.Detect(wrongMagic), Is.Not.EqualTo(VideoFormat.Hnm4), name);
        var container = Hnm4Container.FromBytes(data);
        var streams = Hnm4Container.Streams(container);
        var streamProbe = _Run(ffprobe, "-v", "error", "-f", "hnm", "-select_streams", "v:0",
          "-show_entries", "stream=codec_name,width,height,time_base", "-of", "json", path);
        using var description = JsonDocument.Parse(streamProbe);
        var video = description.RootElement.GetProperty("streams")[0];
        Assert.Multiple(() => {
          Assert.That(video.GetProperty("codec_name").GetString(), Is.EqualTo(streams[0].CodecId), name);
          Assert.That(video.GetProperty("width").GetInt32(), Is.EqualTo(streams[0].Width), name);
          Assert.That(video.GetProperty("height").GetInt32(), Is.EqualTo(streams[0].Height), name);
          Assert.That(video.GetProperty("time_base").GetString(), Is.EqualTo(streams[0].TimeBase.ToString()), name);
        });
        var packets = Hnm4Container.ReadPackets(container).ToArray();
        var remux = VideoFormatRegistry.Mux(VideoFormat.Hnm4, streams, packets, Hnm4Container.Metadata(container));
        var again = VideoFormatRegistry.ReadPackets(remux).ToArray();
        Assert.That(again.Length, Is.EqualTo(packets.Length), name);
        for (var i = 0; i < packets.Length; ++i) {
          Assert.That(again[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()), $"{name}, packet {i}");
          Assert.That(again[i].StreamIndex, Is.EqualTo(packets[i].StreamIndex));
          Assert.That(again[i].PresentationTimestamp, Is.EqualTo(packets[i].PresentationTimestamp));
          Assert.That(again[i].DecodeTimestamp, Is.EqualTo(packets[i].DecodeTimestamp));
          Assert.That(again[i].IsKeyFrame, Is.EqualTo(packets[i].IsKeyFrame));
          Assert.That(again[i].ContainerPrivateData.ToArray(), Is.EqualTo(packets[i].ContainerPrivateData.ToArray()));
        }

        // FFmpeg exposes PL/IZ/IU but skips SD and IV. Compare only the shared packet types.
        var expected = packets.Where(p => p.StreamIndex == 0 && p.Data.Span[5] != (byte)'V')
          .Select(p => "SHA256:" + Convert.ToHexString(SHA256.HashData(p.Data.Span))).ToArray();
        var probe = _Run(ffprobe, "-v", "error", "-f", "hnm", "-select_streams", "v:0",
          "-show_packets", "-show_data_hash", "sha256", "-show_entries", "packet=data_hash", "-of", "csv=p=0", path);
        var hashes = probe.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.That(hashes, Is.EqualTo(expected).IgnoreCase, name);

        var destination = Path.Combine(scratch.FullName, "remux.hnm");
        File.WriteAllBytes(destination, remux);
        // Compare FFmpeg's RGB24 frame digests before and after packet copying. This verifies
        // the muxer, not an in-package pixel decoder. IV and SD are outside FFmpeg's coverage.
        var originalFrames = _FrameHashes(path);
        var copiedFrames = _FrameHashes(destination);
        Assert.That(originalFrames, Is.Not.Empty, name);
        Assert.That(copiedFrames, Is.EqualTo(originalFrames), name);
        if (!packets.Any(p => p.StreamIndex == 0 && p.Data.Span[5] == (byte)'V'))
          Assert.That(originalFrames.Length, Is.EqualTo(container.DeclaredFrameCount), name);
      }
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  private static string[] _FrameHashes(string path)
    => _Run(FFmpegOracle.ExecutablePath!, "-v", "error", "-f", "hnm", "-i", path,
      "-map", "0:v:0", "-pix_fmt", "rgb24", "-fps_mode", "passthrough", "-f", "framemd5", "-")
      .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Where(line => !line.StartsWith('#')).Select(line => line.Split(',')[^1].Trim()).ToArray();

  private static string _Run(string executable, params string[] arguments) {
    var info = new ProcessStartInfo(executable) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in arguments)
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      throw new TimeoutException("HNM4 oracle timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stderr.Result);
    Assert.That(stderr.Result, Is.Empty, "Oracle diagnostics");
    return stdout.Result;
  }
}
