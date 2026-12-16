using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Moflex;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Moflex;

[TestFixture]
public sealed class MoflexRealSampleTests {

  [Test]
  [Category("Conformance")]
  public void EverySampleMatchesFFprobeStreamGeometryAndPacketHashes() {
    var directory = Environment.GetEnvironmentVariable("MOFLEX_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set MOFLEX_SAMPLES to the directory containing the FFmpeg MOFLEX corpus.");
    FFmpegOracle.RequireAvailable();
    var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(probe))
      Assert.Inconclusive("No ffprobe beside FFmpeg.");
    var files = Directory.GetFiles(directory!, "*.moflex");
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var bytes = File.ReadAllBytes(path);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Moflex), path);
      var altered = (byte[])bytes.Clone();
      altered[0] ^= 0x80;
      Assert.That(MoflexContainer.MatchesSignature(altered), Is.Not.True, path);
      var container = MoflexContainer.FromBytes(bytes);
      var streams = MoflexContainer.Streams(container);
      using var oracle = _Probe(probe, path);
      var expectedStreams = oracle.RootElement.GetProperty("streams").EnumerateArray().ToArray();
      Assert.That(streams.Count, Is.EqualTo(expectedStreams.Length), path);
      for (var i = 0; i < streams.Count; ++i) {
        var stream = streams[i];
        var expected = expectedStreams[i];
        Assert.That(stream.Index, Is.EqualTo(expected.GetProperty("index").GetInt32()), path);
        if (stream.Kind == MediaStreamKind.Video) {
          Assert.That(stream.Width, Is.EqualTo(expected.GetProperty("width").GetInt32()), path);
          Assert.That(stream.Height, Is.EqualTo(expected.GetProperty("height").GetInt32()), path);
        }
        if (stream.Kind == MediaStreamKind.Audio) {
          Assert.That(stream.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Is.EqualTo(expected.GetProperty("sample_rate").GetString()), path);
          Assert.That(stream.Channels, Is.EqualTo(expected.GetProperty("channels").GetInt32()), path);
        }
        if (stream.Kind != MediaStreamKind.Data)
          Assert.That(stream.CodecId, Is.EqualTo(expected.GetProperty("codec_name").GetString()), path);
      }

      var packets = MoflexContainer.ReadPackets(container).ToArray();
      var expectedPackets = oracle.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      Assert.That(packets.Length, Is.EqualTo(expectedPackets.Length), path);
      for (var i = 0; i < packets.Length; ++i) {
        var packet = packets[i];
        var expected = expectedPackets[i];
        Assert.That(packet.StreamIndex, Is.EqualTo(expected.GetProperty("stream_index").GetInt32()), $"packet {i}: {path}");
        Assert.That("SHA256:" + Convert.ToHexString(SHA256.HashData(packet.Data.Span)),
          Is.EqualTo(expected.GetProperty("data_hash").GetString()).IgnoreCase, $"packet {i}: {path}");
        Assert.That(packet.IsKeyFrame, Is.EqualTo(expected.GetProperty("flags").GetString()!.Contains('K')), $"packet {i}: {path}");
      }
    }
  }

  private static JsonDocument _Probe(string executable, string path) {
    var start = new ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in new[] {
      "-v", "error", "-f", "moflex", "-show_streams", "-show_packets", "-show_data_hash", "sha256", "-of", "json", path,
    })
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("ffprobe timed out reading the MOFLEX sample.");
    }
    var diagnostics = errors.GetAwaiter().GetResult();
    if (diagnostics.Contains("Unknown input format", StringComparison.OrdinalIgnoreCase))
      Assert.Inconclusive("This ffprobe build has no MOFLEX demuxer.");
    Assert.That(process.ExitCode, Is.Zero, diagnostics);
    return JsonDocument.Parse(output.GetAwaiter().GetResult());
  }
}
