using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Cine;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cine;

/// <summary>Checks complete, independently readable camera recordings, not synthetic round trips.</summary>
/// <remarks>Point CINE_SAMPLES at the complete .cine files from samples.ffmpeg.org/V-codecs/Phantom_Cine.
/// FFprobe's demuxer does not support every Cine variant; those files still exercise packet-copy
/// preservation, and its refusal is reported rather than counted as an external pass.</remarks>
[TestFixture]
[Category("Conformance")]
public sealed class CineRealSampleOracleTests {

  [Test]
  public void CameraFilesMatchFFprobeAndRoundTrip() {
    var root = Environment.GetEnvironmentVariable("CINE_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set CINE_SAMPLES to a directory of complete Phantom Cine recordings.");
    FFmpegOracle.RequireAvailable();
    var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(probe))
      Assert.Inconclusive("ffprobe is not beside ffmpeg.");
    var files = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(p => Path.GetExtension(p).Equals(".cine", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    var externallyChecked = 0;
    foreach (var path in files) {
      var name = Path.GetFileName(path);
      var bytes = File.ReadAllBytes(path);
      var cine = CineContainer.FromBytes(bytes);
      var stream = CineContainer.Streams(cine).Single();
      var packets = CineContainer.ReadPackets(cine).ToArray();
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Cine), name);
      Assert.That(packets.Length, Is.EqualTo(cine.FrameCount), name);
      var output = VideoIO.Mux<CineWriter>([stream], packets, CineContainer.Metadata(cine));
      var copy = CineContainer.FromBytes(output);
      Assert.That(CineContainer.Streams(copy).Single().ContainerPrivateData.ToArray(),
        Is.EqualTo(stream.ContainerPrivateData.ToArray()), name);
      for (var i = 0; i < packets.Length; ++i) {
        var a = packets[i];
        var b = copy.ReadFrame(i);
        Assert.That(b.Data.Span.SequenceEqual(a.Data.Span), Is.True, $"{name}: packet {i}");
        Assert.That(b.ContainerPrivateData.Span.SequenceEqual(a.ContainerPrivateData.Span), Is.True, $"{name}: annotation {i}");
        Assert.That(copy.ReadTimestamp(i), Is.EqualTo(cine.ReadTimestamp(i)), $"{name}: time {i}");
        Assert.That(copy.ReadExposureFraction(i), Is.EqualTo(cine.ReadExposureFraction(i)), $"{name}: exposure {i}");
      }

      var info = new ProcessStartInfo(probe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
      foreach (var arg in new[] {
        "-v", "error", "-f", "cine", "-show_streams", "-show_packets", "-show_data_hash", "SHA256",
        "-show_entries", "stream=codec_name,width,height,time_base,r_frame_rate,duration_ts,nb_frames:packet=pts,dts,size,flags,data_hash",
        "-of", "json", path,
      })
        info.ArgumentList.Add(arg);
      using var process = Process.Start(info)!;
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(120_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail($"{name}: ffprobe timed out");
      }
      var json = stdout.GetAwaiter().GetResult();
      var error = stderr.GetAwaiter().GetResult();
      if (process.ExitCode != 0 && (cine.Version == 0 || cine.Compression == 1
          || cine.BitmapCompression == 0x400 || (cine.Compression == 2 && (cine.ColorFilterArray & 0xFFFFFF) is not (3 or 4 or 5 or 6)))) {
        TestContext.Out.WriteLine($"{name}: packet copy checked; ffprobe refused this variant: {error}");
        continue;
      }
      Assert.That(process.ExitCode, Is.Zero, $"{name}: {error}");
      using var doc = JsonDocument.Parse(json);
      var otherStream = doc.RootElement.GetProperty("streams").EnumerateArray().Single();
      Assert.That(otherStream.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width), name);
      Assert.That(otherStream.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height), name);
      Assert.That(otherStream.GetProperty("time_base").GetString(),
        Is.EqualTo($"{stream.TimeBase.Numerator}/{stream.TimeBase.Denominator}"), name);
      if (otherStream.TryGetProperty("duration_ts", out var duration))
        Assert.That(_Long(duration), Is.EqualTo(cine.FrameCount), name);
      if (otherStream.TryGetProperty("nb_frames", out var count) && count.ToString() != "N/A")
        Assert.That(_Long(count), Is.EqualTo(cine.FrameCount), name);
      var otherPackets = doc.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      Assert.That(otherPackets.Length, Is.EqualTo(packets.Length), name);
      for (var i = 0; i < packets.Length; ++i) {
        var expected = otherPackets[i];
        var actual = packets[i];
        Assert.That(_Long(expected.GetProperty("size")), Is.EqualTo(actual.Data.Length), $"{name}: size {i}");
        Assert.That(_Long(expected.GetProperty("pts")), Is.EqualTo(actual.PresentationTimestamp), $"{name}: PTS {i}");
        Assert.That(_Long(expected.GetProperty("dts")), Is.EqualTo(actual.DecodeTimestamp), $"{name}: DTS {i}");
        Assert.That(expected.GetProperty("flags").GetString()!.Contains('K'), Is.EqualTo(actual.IsKeyFrame), $"{name}: key {i}");
        Assert.That(expected.GetProperty("data_hash").GetString(),
          Is.EqualTo("SHA256:" + Convert.ToHexString(SHA256.HashData(actual.Data.Span))).IgnoreCase, $"{name}: payload {i}");
      }

      ++externallyChecked;
      TestContext.Out.WriteLine($"{name}: {packets.Length} packets match ffprobe and remux identically.");
    }
    Assert.That(externallyChecked, Is.GreaterThan(0), "No file could be independently checked by ffprobe.");
  }

  private static long _Long(JsonElement element)
    => long.Parse(element.ToString(), CultureInfo.InvariantCulture);
}
