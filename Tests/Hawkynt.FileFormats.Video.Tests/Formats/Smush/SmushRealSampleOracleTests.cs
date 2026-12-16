using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Smush;

/// <summary>Compare the real SAN/SNM corpus with ffprobe, including every coded packet's bytes.</summary>
/// <remarks>
/// Set SMUSH_SAMPLES to a directory containing the extracted trees from
/// https://samples.ffmpeg.org/game-formats/la-san/ and la-snm/. The gzip envelope is removed
/// separately for ffprobe, which probes the uncompressed SMUSH layout.
/// </remarks>
[TestFixture]
public sealed class SmushRealSampleOracleTests {

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  [Category("Slow")]
  public void EverySample_MatchesFFprobeAndRemuxPreservesPackets() {
    var directory = Environment.GetEnvironmentVariable("SMUSH_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set SMUSH_SAMPLES to the directory containing the real SMUSH corpus.");
    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("ffprobe is not installed next to ffmpeg.");

    var files = Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(path => Path.GetExtension(path).ToLowerInvariant() is ".san" or ".snm" or ".nut" or ".znm" or ".anm")
      .OrderBy(path => path, StringComparer.Ordinal).ToArray();
    Assert.That(files, Is.Not.Empty);
    var scratch = Directory.CreateTempSubdirectory("smush-corpus");
    try {
      foreach (var path in files) {
        var name = Path.GetRelativePath(directory!, path);
        var original = File.ReadAllBytes(path);
        Assert.That(VideoFormatRegistry.Detect(original), Is.EqualTo(VideoFormat.Smush), name);
        var streams = VideoFormatRegistry.ReadStreams(original);
        var packets = VideoFormatRegistry.ReadPackets(original).ToArray();
        var remux = VideoFormatRegistry.Mux(VideoFormat.Smush, streams, packets, VideoFormatRegistry.ReadMetadata(original));
        var again = VideoFormatRegistry.ReadPackets(remux).ToArray();
        Assert.That(again.Length, Is.EqualTo(packets.Length), name);
        for (var i = 0; i < packets.Length; ++i) {
          var expected = packets[i];
          var actual = again[i];
          Assert.Multiple(() => {
            Assert.That(actual.StreamIndex, Is.EqualTo(expected.StreamIndex), $"{name}, packet {i}");
            Assert.That(actual.PresentationTimestamp, Is.EqualTo(expected.PresentationTimestamp));
            Assert.That(actual.DecodeTimestamp, Is.EqualTo(expected.DecodeTimestamp));
            Assert.That(actual.Duration, Is.EqualTo(expected.Duration));
            Assert.That(actual.IsKeyFrame, Is.EqualTo(expected.IsKeyFrame));
            Assert.That(actual.Data.Span.SequenceEqual(expected.Data.Span), Is.True);
          });
        }

        var source = Path.Combine(scratch.FullName, "source.snm");
        var target = Path.Combine(scratch.FullName, "remux.snm");
        if (original.AsSpan().StartsWith(new byte[] { 0x1f, 0x8b })) {
          using var compressed = new MemoryStream(original);
          using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
          using var output = File.Create(source);
          gzip.CopyTo(output);
        } else
          File.WriteAllBytes(source, original);
        File.WriteAllBytes(target, remux);

        using var oracle = _Probe(ffprobe, source);
        using var reread = _Probe(ffprobe, target);
        var oracleStreams = oracle.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        Assert.That(oracleStreams.Length, Is.EqualTo(streams.Count), name);
        for (var i = 0; i < streams.Count; ++i) {
          var stream = streams[i];
          var theirs = oracleStreams[i];
          Assert.That(theirs.GetProperty("codec_name").GetString(),
            Is.EqualTo(stream.Kind == MediaStreamKind.Video ? "sanm" : "adpcm_vima"), name);
          Assert.That(theirs.GetProperty("time_base").GetString(),
            Is.EqualTo($"{stream.TimeBase.Numerator}/{stream.TimeBase.Denominator}"), name);
          if (stream.Width > 0) {
            Assert.That(theirs.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width), name);
            Assert.That(theirs.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height), name);
          }
          if (stream.Kind == MediaStreamKind.Audio) {
            Assert.That(theirs.GetProperty("channels").GetInt32(), Is.EqualTo(stream.Channels), name);
            Assert.That(theirs.GetProperty("sample_rate").GetString(), Is.EqualTo(stream.SampleRate.ToString(CultureInfo.InvariantCulture)), name);
          }
        }

        var oraclePackets = oracle.RootElement.GetProperty("packets").EnumerateArray().ToArray();
        Assert.That(oraclePackets.Length, Is.EqualTo(packets.Length), name);
        for (var i = 0; i < packets.Length; ++i) {
          var packet = packets[i];
          var theirs = oraclePackets[i];
          Assert.That(theirs.GetProperty("stream_index").GetInt32(), Is.EqualTo(packet.StreamIndex), $"{name}, packet {i}");
          var hash = "SHA256:" + Convert.ToHexString(SHA256.HashData(packet.Data.Span));
          Assert.That(theirs.GetProperty("data_hash").GetString(), Is.EqualTo(hash).IgnoreCase, $"{name}, packet {i}");
          if (theirs.TryGetProperty("pts", out var pts))
            Assert.That(packet.PresentationTimestamp, Is.EqualTo(pts.GetInt64()), $"{name}, packet {i} PTS");
          if (theirs.TryGetProperty("dts", out var dts))
            Assert.That(packet.DecodeTimestamp, Is.EqualTo(dts.GetInt64()), $"{name}, packet {i} DTS");
          if (theirs.TryGetProperty("duration", out var duration))
            Assert.That(packet.Duration, Is.EqualTo(duration.GetInt64()), $"{name}, packet {i} duration");
        }

        // The demuxer's key flags are not independently populated for ANIM in FFmpeg.
        // Compare FFmpeg's own flags and stream metadata before/after packet copy regardless.
        Assert.That(reread.RootElement.GetProperty("packets").GetRawText(),
          Is.EqualTo(oracle.RootElement.GetProperty("packets").GetRawText()), name);
        Assert.That(reread.RootElement.GetProperty("streams").GetRawText(),
          Is.EqualTo(oracle.RootElement.GetProperty("streams").GetRawText()), name);
        TestContext.Out.WriteLine($"{name}: {packets.Length} packets, {streams.Count} streams");
      }
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  private static JsonDocument _Probe(string executable, string path) {
    var info = new ProcessStartInfo(executable) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in new[] {
      "-hide_banner", "-loglevel", "error", "-f", "smush", "-show_packets", "-show_streams",
      "-show_data_hash", "sha256", "-show_entries",
      "packet=stream_index,size,pts,dts,duration,flags,data_hash:stream=index,codec_name,width,height,channels,sample_rate,time_base,avg_frame_rate,nb_frames",
      "-of", "json", path,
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
