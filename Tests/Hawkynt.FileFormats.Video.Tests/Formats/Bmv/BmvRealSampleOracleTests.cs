using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Bmv;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Bmv;

/// <summary>Opt-in packet and decoded-output comparisons against FFmpeg's Discworld II corpus.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class BmvRealSampleOracleTests {

  [Test]
  public void DiscworldIIFilesMatchFFprobeAndRemuxWithoutChangingPicturesOrSound() {
    var root = Environment.GetEnvironmentVariable("BMV_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set BMV_SAMPLES to samples.ffmpeg.org/game-formats/bmv/ recordings.");
    FFmpegOracle.RequireAvailable();
    var ffmpeg = FFmpegOracle.ExecutablePath!;
    var ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("ffprobe is not beside ffmpeg.");

    var files = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(p => Path.GetExtension(p).Equals(".bmv", StringComparison.OrdinalIgnoreCase))
      .Where(p => !Path.GetFileName(p).StartsWith("DW3-", StringComparison.OrdinalIgnoreCase))
      .ToArray();
    Assert.That(files, Is.Not.Empty);
    var scratch = Directory.CreateTempSubdirectory("bmv");
    try {
      foreach (var path in files) {
        var name = Path.GetFileName(path);
        var container = BmvContainer.FromBytes(File.ReadAllBytes(path));
        var streams = BmvContainer.Streams(container);
        var packets = BmvContainer.ReadPackets(container).ToArray();
        using var oracle = JsonDocument.Parse(_Probe(ffprobe, path));
        var otherStreams = oracle.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        Assert.That(otherStreams.Length, Is.EqualTo(streams.Count), name);
        for (var i = 0; i < streams.Count; ++i) {
          var stream = streams[i];
          var expected = otherStreams[i];
          Assert.That(expected.GetProperty("codec_name").GetString(), Is.EqualTo(stream.CodecId), name);
          Assert.That(expected.GetProperty("time_base").GetString(), Is.EqualTo(stream.TimeBase.ToString()), name);
          if (stream.Kind == MediaStreamKind.Video) {
            Assert.That(expected.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width), name);
            Assert.That(expected.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height), name);
          } else {
            Assert.That(expected.GetProperty("sample_rate").ToString(), Is.EqualTo("22050"), name);
            Assert.That(expected.GetProperty("channels").GetInt32(), Is.EqualTo(stream.Channels), name);
          }
        }

        var otherPackets = oracle.RootElement.GetProperty("packets").EnumerateArray().ToArray();
        Assert.That(packets.Length, Is.EqualTo(otherPackets.Length), name);
        for (var i = 0; i < packets.Length; ++i) {
          var actual = packets[i];
          var expected = otherPackets[i];
          var context = $"{name}: packet {i}";
          Assert.That(expected.GetProperty("stream_index").GetInt32(), Is.EqualTo(actual.StreamIndex), context);
          Assert.That(expected.GetProperty("size").ToString(), Is.EqualTo(actual.Data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)), context);
          Assert.That(expected.GetProperty("data_hash").GetString(),
            Is.EqualTo("SHA256:" + Convert.ToHexString(SHA256.HashData(actual.Data.Span))).IgnoreCase, context);
          if (expected.TryGetProperty("pts", out var pts) && pts.TryGetInt64(out var presentation))
            Assert.That(actual.PresentationTimestamp, Is.EqualTo(presentation), context);
          if (expected.TryGetProperty("dts", out var dts) && dts.TryGetInt64(out var decode))
            Assert.That(actual.DecodeTimestamp, Is.EqualTo(decode), context);
        }

        var output = Path.Combine(scratch.FullName, name);
        File.WriteAllBytes(output, VideoIO.Mux<BmvWriter>(streams, packets, BmvContainer.Metadata(container)));
        var again = BmvContainer.ReadPackets(BmvContainer.FromFile(new(output))).ToArray();
        Assert.That(again.Length, Is.EqualTo(packets.Length), name);
        for (var i = 0; i < again.Length; ++i)
          Assert.That(again[i].Data.Span.SequenceEqual(packets[i].Data.Span), Is.True, $"{name}: remux packet {i}");
        // FFmpeg is the decoder on both sides: this proves the muxer has not altered the
        // decoded picture sequence or PCM, not that a native BMV codec is implemented.
        Assert.That(_Frames(ffmpeg, output), Is.EqualTo(_Frames(ffmpeg, path)), name);
        if (packets.Any(p => p.StreamIndex == 1))
          Assert.That(_Sound(ffmpeg, output), Is.EqualTo(_Sound(ffmpeg, path)), name);
      }
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  private static string _Probe(string executable, string path)
    => _Run(executable, "-v", "error", "-f", "bmv", "-show_streams", "-show_packets",
      "-show_data_hash", "SHA256", "-of", "json", path);

  private static string _Frames(string executable, string path)
    => _Run(executable, "-v", "error", "-f", "bmv", "-i", path, "-map", "0:v:0",
      "-pix_fmt", "rgb24", "-f", "framemd5", "-");

  private static string _Sound(string executable, string path)
    => _Run(executable, "-v", "error", "-f", "bmv", "-i", path, "-map", "0:a:0",
      "-c:a", "pcm_s16le", "-f", "hash", "-hash", "sha256", "-");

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
      Assert.Fail($"Oracle timed out: {executable}");
    }
    var result = stdout.GetAwaiter().GetResult();
    Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
    return result;
  }
}
