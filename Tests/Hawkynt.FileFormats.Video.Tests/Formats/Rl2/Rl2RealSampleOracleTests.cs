using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Rl2;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Rl2;

/// <summary>Set RL2_SAMPLES to the directory of complete recordings from samples.ffmpeg.org/game-formats/voyeur-rl2/.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class Rl2RealSampleOracleTests {
  [Test]
  public void RecordingsMatchFFprobeAndRemuxWithoutChangingPicturesOrSound() {
    var root = Environment.GetEnvironmentVariable("RL2_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set RL2_SAMPLES to the directory of complete RL2 recordings.");
    FFmpegOracle.RequireAvailable();
    var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(probe))
      Assert.Inconclusive("ffprobe is not beside ffmpeg.");
    var paths = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(p => Path.GetExtension(p).Equals(".rl2", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(paths, Is.Not.Empty);

    foreach (var path in paths) {
      var name = Path.GetFileName(path);
      var bytes = File.ReadAllBytes(path);
      Assert.That(VideoFormatRegistry.Detect(bytes).ToString(), Is.EqualTo("Rl2"), name);
      var container = Rl2Container.FromBytes(bytes);
      var streams = Rl2Container.Streams(container);
      var packets = Rl2Container.ReadPackets(container).ToArray();
      var json = _Run(probe, "-v", "error", "-f", "rl2", "-show_streams", "-show_packets",
        "-show_data_hash", "SHA256", "-of", "json", path);
      using var document = JsonDocument.Parse(json);
      var expectedStreams = document.RootElement.GetProperty("streams").EnumerateArray().ToArray();
      var expectedPackets = document.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      Assert.That(expectedStreams.Length, Is.EqualTo(streams.Count), name);
      Assert.That(expectedPackets.Length, Is.EqualTo(packets.Length), name);
      for (var i = 0; i < streams.Count; ++i) {
        var stream = streams[i];
        var expected = expectedStreams[i];
        Assert.That(expected.GetProperty("codec_name").GetString(), Is.EqualTo(stream.CodecId), name);
        var ratio = expected.GetProperty("time_base").GetString()!.Split('/');
        Assert.That(stream.TimeBase.Numerator * long.Parse(ratio[1], CultureInfo.InvariantCulture),
          Is.EqualTo(stream.TimeBase.Denominator * long.Parse(ratio[0], CultureInfo.InvariantCulture)), name);
        if (stream.Kind == MediaStreamKind.Video) {
          Assert.That(expected.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width), name);
          Assert.That(expected.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height), name);
        } else {
          Assert.That(_Long(expected.GetProperty("sample_rate")), Is.EqualTo(stream.SampleRate), name);
          Assert.That(expected.GetProperty("channels").GetInt32(), Is.EqualTo(stream.Channels), name);
        }
      }
      for (var i = 0; i < packets.Length; ++i) {
        var expected = expectedPackets[i];
        var packet = packets[i];
        Assert.That(expected.GetProperty("stream_index").GetInt32(), Is.EqualTo(packet.StreamIndex), $"{name}: stream {i}");
        Assert.That(_Long(expected.GetProperty("pts")), Is.EqualTo(packet.PresentationTimestamp), $"{name}: PTS {i}");
        Assert.That(_Long(expected.GetProperty("dts")), Is.EqualTo(packet.DecodeTimestamp), $"{name}: DTS {i}");
        Assert.That(_Long(expected.GetProperty("size")), Is.EqualTo(packet.Data.Length), $"{name}: size {i}");
        Assert.That(expected.GetProperty("flags").GetString()!.Contains('K'), Is.EqualTo(packet.IsKeyFrame), $"{name}: key {i}");
        Assert.That(expected.GetProperty("data_hash").GetString(),
          Is.EqualTo("SHA256:" + Convert.ToHexString(SHA256.HashData(packet.Data.Span))).IgnoreCase, $"{name}: packet {i}");
      }

      var remux = VideoIO.Mux<Rl2Writer>(streams, packets, Rl2Container.Metadata(container));
      var copy = Rl2Container.FromBytes(remux);
      var copiedPackets = Rl2Container.ReadPackets(copy).ToArray();
      Assert.That(copiedPackets.Length, Is.EqualTo(packets.Length), name);
      Assert.That(Rl2Container.Streams(copy)[0].CodecPrivateData.ToArray(), Is.EqualTo(streams[0].CodecPrivateData.ToArray()), name);
      for (var i = 0; i < packets.Length; ++i) {
        Assert.That(copiedPackets[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()), $"{name}: copied packet {i}");
        Assert.That(copiedPackets[i].PresentationTimestamp, Is.EqualTo(packets[i].PresentationTimestamp), name);
        Assert.That(copiedPackets[i].ContainerPrivateData.ToArray(), Is.EqualTo(packets[i].ContainerPrivateData.ToArray()), name);
      }
      var temp = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".rl2");
      try {
        File.WriteAllBytes(temp, remux);
        // Per-frame hashes avoid buffering decoded movies.
        string PictureHashes(string file) => _Run(FFmpegOracle.ExecutablePath!, "-v", "error", "-f", "rl2", "-i", file,
          "-map", "0:v:0", "-pix_fmt", "rgb24", "-f", "framemd5", "-");
        Assert.That(PictureHashes(temp), Is.EqualTo(PictureHashes(path)), $"{name}: RGB24 frames");
        var decoder = VideoFormatRegistry.CreateDecoder(streams[0]);
        var ours = packets.Where(static p => p.StreamIndex == 0).Select(p => {
          Assert.That(decoder.TryDecode(p, out var picture), Is.True);
          return Convert.ToHexString(MD5.HashData(picture.ToRgb24())).ToLowerInvariant();
        });
        var theirs = PictureHashes(path).Split('\n').Where(static l => l.Length > 0 && l[0] != '#').Select(static l => l.Split(',')[^1].Trim());
        Assert.That(ours, Is.EqualTo(theirs), $"{name}: pictures decoded here");
        if (streams.Count == 2) {
          string AudioHash(string file) => _Run(FFmpegOracle.ExecutablePath!, "-v", "error", "-f", "rl2", "-i", file,
            "-map", "0:a:0", "-c:a", "pcm_u8", "-f", "hash", "-hash", "sha256", "-");
          Assert.That(AudioHash(temp), Is.EqualTo(AudioHash(path)), $"{name}: PCM samples");
        }
      } finally {
        File.Delete(temp);
      }
    }
  }

  private static long _Long(JsonElement value) => long.Parse(value.ToString(), CultureInfo.InvariantCulture);

  private static string _Run(string executable, params string[] arguments) {
    var info = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in arguments)
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"{executable} timed out.");
    }
    var result = stdout.GetAwaiter().GetResult();
    Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
    return result;
  }
}
