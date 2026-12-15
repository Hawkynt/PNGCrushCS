using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Usm;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Usm;

/// <summary>Opt-in interoperability checks over independently obtained USM movies.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class UsmRealSampleOracleTests {
  [Test]
  public void UnmaskedPacketsAndStreamGeometryMatchFFprobe() {
    var root = Environment.GetEnvironmentVariable("USM_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set USM_SAMPLES to independently obtained, unmasked USM files.");
    FFmpegOracle.RequireAvailable();
    var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(probe))
      Assert.Inconclusive("ffprobe is not beside ffmpeg.");
    var files = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(path => Path.GetExtension(path).Equals(".usm", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var data = File.ReadAllBytes(path);
      var container = UsmContainer.FromBytes(data);
      var streams = UsmContainer.Streams(container);
      var packets = UsmContainer.ReadPackets(container).ToArray();
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Usm), path);

      var info = new ProcessStartInfo(probe) {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
      };
      // Disable elementary-stream parsing so chunk boundaries are compared, not parser re-packetization.
      foreach (var argument in new[] {
        "-v", "error", "-fflags", "+noparse+nofillin", "-f", "usm", "-show_streams", "-show_packets",
        "-show_data_hash", "SHA256", "-of", "json", path,
      })
        info.ArgumentList.Add(argument);
      using var process = Process.Start(info)!;
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(120_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail($"ffprobe timed out: {path}");
      }
      Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
      using var doc = JsonDocument.Parse(stdout.GetAwaiter().GetResult());
      var expectedStreams = doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();
      var expectedPackets = doc.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      Assert.That(streams.Count, Is.EqualTo(expectedStreams.Length), path);

      // FFmpeg assigns indices on first data; USM declares them in header order. Compare
      // complete per-stream hash sequences, allowing identical tracks to match interchangeably.
      var groups = expectedPackets.GroupBy(packet => packet.GetProperty("stream_index").GetInt32())
        .ToDictionary(group => group.Key, group => group.ToArray());
      var matched = new HashSet<int>();
      foreach (var stream in streams) {
        var actual = packets.Where(packet => packet.StreamIndex == stream.Index).ToArray();
        Assert.That(actual, Is.Not.Empty, $"{path}: stream {stream.Index}");
        var hashes = actual.Select(_Hash).ToArray();
        var candidates = groups.Where(group => !matched.Contains(group.Key)
          && hashes.SequenceEqual(group.Value.Select(packet => packet.GetProperty("data_hash").GetString()!),
            StringComparer.OrdinalIgnoreCase)).Select(group => group.Key).ToArray();
        Assert.That(candidates, Is.Not.Empty, $"{path}: stream {stream.Index} packet sequence");
        var oracleIndex = candidates[0];
        matched.Add(oracleIndex);
        var expected = groups[oracleIndex];
        var header = expectedStreams.Single(value => value.GetProperty("index").GetInt32() == oracleIndex);
        Assert.That(actual.Length, Is.EqualTo(expected.Length), path);
        for (var i = 0; i < actual.Length; ++i)
          Assert.That(_Hash(actual[i]), Is.EqualTo(expected[i].GetProperty("data_hash").GetString()).IgnoreCase, $"{path}: packet {i}");
        if (stream.Kind == MediaStreamKind.Video) {
          Assert.That(stream.Width, Is.EqualTo(header.GetProperty("width").GetInt32()), path);
          Assert.That(stream.Height, Is.EqualTo(header.GetProperty("height").GetInt32()), path);
        } else if (stream.Kind == MediaStreamKind.Audio) {
          Assert.That(stream.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Is.EqualTo(header.GetProperty("sample_rate").GetString()), path);
          Assert.That(stream.Channels, Is.EqualTo(header.GetProperty("channels").GetInt32()), path);
        }
      }
    }
  }

  private static string _Hash(CodedPacket packet) => "SHA256:" + Convert.ToHexString(SHA256.HashData(packet.Data.Span));
}
