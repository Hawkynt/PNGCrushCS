using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Crm.Tests;

/// <summary>Opt-in camera-original CRM conformance, without redistributing evaluation footage.</summary>
[TestFixture]
public sealed class CrmRealSampleOracleTests {

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void CameraOriginalsMatchFFprobe() {
    var directory = Environment.GetEnvironmentVariable("CRM_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set CRM_SAMPLES to a directory of independently acquired Canon CRM clips.");

    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("No ffprobe beside ffmpeg.");

    var files = Directory.EnumerateFiles(directory!)
      .Where(path => string.Equals(Path.GetExtension(path), ".crm", StringComparison.OrdinalIgnoreCase))
      .OrderBy(path => path, StringComparer.Ordinal).ToArray();
    Assert.That(files, Is.Not.Empty, "CRM_SAMPLES contains no CRM files.");

    foreach (var path in files) {
      var container = CrmContainer.FromFile(new FileInfo(path));
      using var oracle = _Probe(ffprobe, path);
      var streams = CrmContainer.Streams(container);
      var expected = oracle.RootElement.GetProperty("streams").EnumerateArray().ToArray();
      Assert.That(streams.Count, Is.EqualTo(expected.Length), path);

      for (var index = 0; index < streams.Count; ++index) {
        var stream = streams[index];
        var theirs = expected[index];
        var label = $"{Path.GetFileName(path)} track {index}";
        Assert.That(_Number(theirs, "index"), Is.EqualTo(index), label);
        Assert.That(stream.Codec.ToString(), Is.EqualTo(theirs.GetProperty("codec_tag_string").GetString()), label);
        var scale = theirs.GetProperty("time_base").GetString()!.Split('/');
        Assert.That(stream.TimeBase, Is.EqualTo(new Rational(long.Parse(scale[0], CultureInfo.InvariantCulture),
          long.Parse(scale[1], CultureInfo.InvariantCulture))), label);
        if (stream.Kind == MediaStreamKind.Video) {
          Assert.That(stream.Width, Is.EqualTo(_Number(theirs, "width")), label);
          Assert.That(stream.Height, Is.EqualTo(_Number(theirs, "height")), label);
        } else if (stream.Kind == MediaStreamKind.Audio) {
          Assert.That(stream.Channels, Is.EqualTo(_Number(theirs, "channels")), label);
          Assert.That(stream.SampleRate, Is.EqualTo(_Number(theirs, "sample_rate")), label);
        }

        // FFmpeg groups consecutive PCM sample frames into larger packets.
        // Match its boundaries by concatenating our whole audio samples;
        // every other track is compared sample for sample.
        using var ours = CrmContainer.ReadPackets(container, index).GetEnumerator();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var packet in oracle.RootElement.GetProperty("packets").EnumerateArray()) {
          if (_Number(packet, "stream_index") != index)
            continue;

          var size = _Number(packet, "size") ?? throw new InvalidDataException("ffprobe packet has no size.");
          Assert.That(size, Is.GreaterThan(0), label);
          Assert.That(ours.MoveNext(), Is.True, $"{label}: missing packet");
          var first = ours.Current;
          var remaining = size;
          var duration = 0L;
          while (true) {
            var sample = ours.Current;
            Assert.That(sample.Data.Length, Is.GreaterThan(0).And.LessThanOrEqualTo(remaining), label);
            hash.AppendData(sample.Data.Span);
            remaining -= sample.Data.Length;
            duration += sample.Duration ?? 0;
            if (remaining == 0)
              break;

            Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Audio), $"{label}: non-audio packet split");
            Assert.That(ours.MoveNext(), Is.True, $"{label}: incomplete audio packet");
          }

          var digest = "SHA256:" + Convert.ToHexString(hash.GetHashAndReset());
          Assert.That(digest, Is.EqualTo(packet.GetProperty("data_hash").GetString()).IgnoreCase, label);
          if (_Number(packet, "pts") is { } pts)
            Assert.That(first.PresentationTimestamp, Is.EqualTo(pts), label);
          if (_Number(packet, "dts") is { } dts)
            Assert.That(first.DecodeTimestamp, Is.EqualTo(dts), label);
          if (_Number(packet, "duration") is { } expectedDuration)
            Assert.That(duration, Is.EqualTo(expectedDuration), label);
          if (stream.Kind == MediaStreamKind.Video)
            Assert.That(first.IsKeyFrame, Is.EqualTo(packet.GetProperty("flags").GetString()!.StartsWith('K')), label);
        }
        Assert.That(ours.MoveNext(), Is.False, $"{label}: extra packets");
      }
    }
  }

  private static long? _Number(JsonElement value, string name) {
    if (!value.TryGetProperty(name, out var property))
      return null;
    return property.ValueKind switch {
      JsonValueKind.Number => property.GetInt64(),
      JsonValueKind.String when long.TryParse(property.GetString(), NumberStyles.Integer,
        CultureInfo.InvariantCulture, out var number) => number,
      _ => null,
    };
  }

  private static JsonDocument _Probe(string ffprobe, string path) {
    var info = new ProcessStartInfo(ffprobe) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in new[] {
      "-v", "error", "-show_streams", "-show_packets", "-show_data_hash", "sha256", "-of", "json", path,
    })
      info.ArgumentList.Add(argument);

    using var process = Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult());
    return JsonDocument.Parse(output);
  }
}
