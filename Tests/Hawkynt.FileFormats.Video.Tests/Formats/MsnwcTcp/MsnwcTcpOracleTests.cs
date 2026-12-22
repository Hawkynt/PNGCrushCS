using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.MsnwcTcp;

[TestFixture]
public sealed class MsnwcTcpOracleTests {

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void PublicCamCorpus_MatchesFFprobePackets() {
    var directory = Environment.GetEnvironmentVariable("MSNWC_TCP_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set MSNWC_TCP_SAMPLES to the ML20 corpus directory (https://samples.ffmpeg.org/V-codecs/ML20/).");

    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("ffprobe is not installed beside ffmpeg.");

    var files = Directory.GetFiles(directory!, "*.cam");
    Assert.That(files, Is.Not.Empty);
    foreach (var file in files) {
      var data = File.ReadAllBytes(file);
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.MsnwcTcp), file);
      var stream = VideoFormatRegistry.ReadStreams(data).Single();
      var packets = VideoFormatRegistry.ReadPackets(data).ToArray();

      var info = new ProcessStartInfo(ffprobe) {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
      };
      foreach (var arg in new[] {
        "-v", "error", "-f", "msnwctcp", "-show_packets", "-show_streams", "-show_data_hash", "sha256", "-of", "json", file,
      })
        info.ArgumentList.Add(arg);

      using var process = Process.Start(info)!;
      var errors = process.StandardError.ReadToEndAsync();
      var output = process.StandardOutput.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult());
      using var document = JsonDocument.Parse(output);
      var expectedStream = document.RootElement.GetProperty("streams").EnumerateArray().Single();
      Assert.Multiple(() => {
        Assert.That(expectedStream.GetProperty("codec_tag_string").GetString(), Is.EqualTo("ML20"), file);
        Assert.That(expectedStream.GetProperty("time_base").GetString(), Is.EqualTo("1/1000"), file);
        Assert.That(expectedStream.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width), file);
        Assert.That(expectedStream.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height), file);
      });

      var expected = document.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      // A capture cut off inside its last record: ffprobe hands out the partial payload flagged
      // corrupt, while the reader omits an incomplete tail rather than publishing it.
      if (expected.Length != 0 && expected[^1].GetProperty("flags").GetString()!.Contains('C'))
        expected = expected[..^1];
      Assert.That(packets.Length, Is.EqualTo(expected.Length), file);
      for (var i = 0; i < packets.Length; ++i) {
        var packet = packets[i];
        var oracle = expected[i];
        var context = $"{file}, packet {i}";
        Assert.Multiple(() => {
          Assert.That(packet.StreamIndex, Is.EqualTo(oracle.GetProperty("stream_index").GetInt32()), context);
          Assert.That(packet.PresentationTimestamp, Is.EqualTo(oracle.GetProperty("pts").GetInt64()), context);
          Assert.That(packet.DecodeTimestamp, Is.EqualTo(oracle.GetProperty("dts").GetInt64()), context);
          Assert.That(packet.IsKeyFrame, Is.EqualTo(oracle.GetProperty("flags").GetString()!.Contains('K')), context);
          Assert.That(packet.Data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(oracle.GetProperty("size").GetString()), context);
          Assert.That("SHA256:" + Convert.ToHexString(SHA256.HashData(packet.Data.Span)),
            Is.EqualTo(oracle.GetProperty("data_hash").GetString()).IgnoreCase, context);
        });
      }
    }
  }
}
