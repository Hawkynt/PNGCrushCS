using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Mxg.Tests;

[TestFixture]
public sealed class MxgRealSampleOracleTests {

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void RealClipsMatchFFprobePacketPayloadsAndTimestamps() {
    var directory = Environment.GetEnvironmentVariable("MXG_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set MXG_SAMPLES to a directory containing MXG clips, including FATE's mxpeg/m1.mxg.");

    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("No ffprobe beside ffmpeg.");

    var files = Directory.GetFiles(directory!, "*.mxg");
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var start = new ProcessStartInfo(ffprobe) {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
      };
      // Compare the demuxer, not timestamps/flags inferred by FFmpeg's codec parser.
      foreach (var argument in new[] {
        "-v", "error", "-fflags", "+noparse+nofillin", "-f", "mxg",
        "-show_streams", "-show_packets", "-show_data_hash", "sha256", "-of", "json", path,
      })
        start.ArgumentList.Add(argument);

      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEndAsync();
      var errors = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("ffprobe timed out.");
      }

      Assert.That(process.ExitCode, Is.Zero, errors.Result);
      using var json = JsonDocument.Parse(output.Result);
      var clip = MxgContainer.FromBytes(File.ReadAllBytes(path));
      var packets = MxgContainer.ReadPackets(clip).ToArray();
      var reference = json.RootElement.GetProperty("packets");
      Assert.That(packets.Length, Is.EqualTo(reference.GetArrayLength()), path);
      var streams = json.RootElement.GetProperty("streams");
      var ours = MxgContainer.Streams(clip);
      Assert.That(ours.Count, Is.EqualTo(streams.GetArrayLength()), path);
      for (var i = 0; i < ours.Count; ++i) {
        Assert.That(ours[i].CodecId, Is.EqualTo(streams[i].GetProperty("codec_name").GetString()), path);
        Assert.That(streams[i].GetProperty("time_base").GetString(), Is.EqualTo("1/1000000"), path);
      }

      for (var i = 0; i < packets.Length; ++i) {
        var actual = packets[i];
        var expected = reference[i];
        var context = $"{Path.GetFileName(path)}, packet {i}";
        Assert.Multiple(() => {
          Assert.That(actual.StreamIndex, Is.EqualTo(expected.GetProperty("stream_index").GetInt32()), context);
          Assert.That(actual.Data.Length, Is.EqualTo(int.Parse(expected.GetProperty("size").GetString()!, CultureInfo.InvariantCulture)), context);
          Assert.That(actual.PresentationTimestamp, Is.EqualTo(_Timestamp(expected, "pts")), context);
          Assert.That(actual.DecodeTimestamp, Is.EqualTo(_Timestamp(expected, "dts")), context);
          Assert.That("SHA256:" + Convert.ToHexString(SHA256.HashData(actual.Data.Span)),
            Is.EqualTo(expected.GetProperty("data_hash").GetString()).IgnoreCase, context);
        });
      }
    }
  }

  private static long? _Timestamp(JsonElement packet, string name)
    => packet.TryGetProperty(name, out var value) && value.TryGetInt64(out var timestamp) ? timestamp : null;
}
