using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.BethsoftVid;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.BethsoftVid;

[TestFixture]
public sealed class BethsoftVidCorpusTests {
  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void RealClipsPreservePacketTimingAndDecodedMediaAcrossRemux() {
    var directory = Environment.GetEnvironmentVariable("BETHSOFT_VID_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set BETHSOFT_VID_SAMPLES to the samples.ffmpeg.org/game-formats/bethsoft-vid corpus.");

    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("No ffprobe beside ffmpeg.");

    var files = Directory.GetFiles(directory!).Where(f => Path.GetExtension(f).Equals(".vid", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var bytes = File.ReadAllBytes(path);
      var clip = BethsoftVidContainer.FromBytes(bytes);
      var streams = BethsoftVidContainer.Streams(clip);
      var packets = BethsoftVidContainer.ReadPackets(clip).ToArray();
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.BethsoftVid), path);
      bytes[0] ^= 1;
      Assert.That(BethsoftVidContainer.MatchesSignature(bytes), Is.Not.True, path);
      bytes[0] ^= 1;

      using var oracle = JsonDocument.Parse(_Run(ffprobe, "-v", "error", "-f", "bethsoftvid",
        "-show_streams", "-show_packets", "-show_data_hash", "sha256", "-of", "json", path));
      var oracleStreams = oracle.RootElement.GetProperty("streams");
      var oraclePackets = oracle.RootElement.GetProperty("packets");
      Assert.That(streams.Count, Is.EqualTo(oracleStreams.GetArrayLength()), path);
      Assert.That(packets.Length, Is.EqualTo(oraclePackets.GetArrayLength()), path);
      foreach (var stream in streams) {
        var other = oracleStreams[stream.Index];
        var timeBase = other.GetProperty("time_base").GetString()!.Split('/');
        Assert.That(stream.TimeBase.Numerator * long.Parse(timeBase[1]),
          Is.EqualTo(stream.TimeBase.Denominator * long.Parse(timeBase[0])), path);
        Assert.That(stream.CodecId, Is.EqualTo(other.GetProperty("codec_name").GetString()), path);
        if (stream.Kind == MediaStreamKind.Video) {
          Assert.That(stream.Width, Is.EqualTo(other.GetProperty("width").GetInt32()), path);
          Assert.That(stream.Height, Is.EqualTo(other.GetProperty("height").GetInt32()), path);
        } else {
          Assert.That(stream.SampleRate.ToString(), Is.EqualTo(other.GetProperty("sample_rate").GetString()), path);
          Assert.That(stream.Channels, Is.EqualTo(other.GetProperty("channels").GetInt32()), path);
        }
      }

      for (var i = 0; i < packets.Length; ++i) {
        var packet = packets[i];
        var other = oraclePackets[i];
        var stream = streams[packet.StreamIndex];
        var label = $"{Path.GetFileName(path)} packet {i}";
        Assert.That(packet.StreamIndex, Is.EqualTo(other.GetProperty("stream_index").GetInt32()), label);
        Assert.That(packet.IsKeyFrame, Is.EqualTo(other.GetProperty("flags").GetString()!.Contains('K')), label);
        var payload = packet.Data.Span;
        if (stream.Kind == MediaStreamKind.Video) {
          // FFmpeg carries palettes as side data and omits the optional zero after a full run.
          if (payload[0] == 2)
            payload = payload[769..];
          var size = int.Parse(other.GetProperty("size").GetString()!);
          if (payload.Length == size + 1 && payload[^1] == 0)
            payload = payload[..^1];
        }
        Assert.That("SHA256:" + Convert.ToHexString(SHA256.HashData(payload)),
          Is.EqualTo(other.GetProperty("data_hash").GetString()).IgnoreCase, label);
        // FFmpeg may synthesize timestamps; compare those it publishes in its (reduced) time base.
        var ratio = oracleStreams[packet.StreamIndex].GetProperty("time_base").GetString()!.Split('/');
        var numerator = long.Parse(ratio[0]);
        var denominator = long.Parse(ratio[1]);
        _CompareTimestamp(other, "pts", packet.PresentationTimestamp);
        _CompareTimestamp(other, "dts", packet.DecodeTimestamp);
        _CompareTimestamp(other, "duration", packet.Duration);

        void _CompareTimestamp(JsonElement value, string name, long? actual) {
          if (actual is { } time && value.TryGetProperty(name, out var property) && property.TryGetInt64(out var expected))
            Assert.That((Int128)time * stream.TimeBase.Numerator * denominator,
              Is.EqualTo((Int128)expected * numerator * stream.TimeBase.Denominator), label + " " + name);
        }
      }

      var output = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".vid");
      var rawAudio = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".pcm");
      try {
        File.WriteAllBytes(output, VideoIO.Mux<BethsoftVidWriter>(streams, packets));
        var remux = BethsoftVidContainer.FromFile(new FileInfo(output));
        var copied = BethsoftVidContainer.ReadPackets(remux).ToArray();
        Assert.That(copied.Length, Is.EqualTo(packets.Length), path);
        for (var i = 0; i < packets.Length; ++i) {
          Assert.That(copied[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()), path);
          Assert.That(copied[i].Duration, Is.EqualTo(packets[i].Duration), path);
          Assert.That(copied[i].PresentationTimestamp, Is.EqualTo(packets[i].PresentationTimestamp), path);
        }

        var video = streams.Single(s => s.Kind == MediaStreamKind.Video);
        var frames = packets.Count(p => p.StreamIndex == video.Index);
        // The demuxer's explicit end block is reported as invalid data by some FFmpeg versions.
        // Compare every decoded byte and the total size rather than relying on that diagnostic.
        var original = FFmpegOracle.TryDecodeUnscaled(path, "rgb24", tolerateDiagnostics: true);
        var remuxed = FFmpegOracle.TryDecodeUnscaled(output, "rgb24", tolerateDiagnostics: true);
        Assert.That(original.Pictures.LongLength, Is.EqualTo((long)frames * video.Width * video.Height * 3), original.Output);
        Assert.That(remuxed.Pictures, Is.EqualTo(original.Pictures), remuxed.Output);

        var audio = streams.SingleOrDefault(s => s.Kind == MediaStreamKind.Audio);
        if (audio != null) {
          _Run(FFmpegOracle.ExecutablePath!, "-v", "error", "-y", "-f", "bethsoftvid", "-i", path,
            "-map", "0:a:0", "-c:a", "pcm_u8", "-f", "u8", rawAudio);
          Assert.That(File.ReadAllBytes(rawAudio),
            Is.EqualTo(packets.Where(p => p.StreamIndex == audio.Index).SelectMany(p => p.Data.ToArray()).ToArray()), path);
        }
      } finally {
        File.Delete(output);
        File.Delete(rawAudio);
      }
    }
  }

  private static string _Run(string executable, params string[] arguments) {
    var start = new ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("External media tool timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stderr.Result);
    return stdout.Result;
  }
}
