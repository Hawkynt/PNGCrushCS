using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using FileFormat.Core;
using FileFormat.Mv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mv;

/// <summary>Compares real SGI Movie stream and packet data against the independent FFmpeg demuxer.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class MvRealSampleOracleTests {
  [Test]
  [Explicit("Set MV_SAMPLES to a copy of https://samples.ffmpeg.org/sgi/ or of the SGI movies in the sembiance.com fileFormatSamples collection.")]
  public void RealMovieStreamsAndPacketsMatchFFprobe() {
    var directory = Environment.GetEnvironmentVariable("MV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set MV_SAMPLES to the SGI movie corpus directory.");
    // Extensions vary in the wild (.mv, .movie, .qt, none); select by the MOVI magic instead.
    var files = Directory.GetFiles(directory!).Where(_StartsWithMovi).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var name = Path.GetFileName(path);
      var bytes = File.ReadAllBytes(path);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Mv), name);
      var movie = MvContainer.FromBytes(bytes);
      var streams = MvContainer.Streams(movie);
      using var oracle = _Probe(path);
      var expectedStreams = oracle.RootElement.GetProperty("streams").EnumerateArray().ToArray();
      var expectedPackets = oracle.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      Assert.That(streams.Count, Is.EqualTo(expectedStreams.Length), name);
      foreach (var stream in streams) {
        var reference = expectedStreams[stream.Index];
        var context = $"{name}, stream {stream.Index}";
        var kind = stream.Kind == MediaStreamKind.Video ? "video" : "audio";
        Assert.That(reference.GetProperty("codec_type").GetString(), Is.EqualTo(kind), context);
        var ratio = reference.GetProperty("time_base").GetString()!.Split('/');
        Assert.That(stream.TimeBase.Numerator * long.Parse(ratio[1]),
          Is.EqualTo(stream.TimeBase.Denominator * long.Parse(ratio[0])), context);
        if (stream.Kind == MediaStreamKind.Video) {
          // ffprobe reports what FFmpeg's decoder made of the size: MVC1 rounds it up to a multiple
          // of four and MVC2 down. The container's own value is the one in the file.
          var (width, height) = stream.Codec == CodecTag.FromCharacters("MVC1") ? ((stream.Width + 3) & ~3, (stream.Height + 3) & ~3)
            : stream.Codec == CodecTag.FromCharacters("MVC2") ? (stream.Width & ~3, stream.Height & ~3)
            : (stream.Width, stream.Height);
          Assert.That(width, Is.EqualTo(reference.GetProperty("width").GetInt32()), context);
          Assert.That(height, Is.EqualTo(reference.GetProperty("height").GetInt32()), context);
        } else {
          Assert.That(stream.SampleRate, Is.EqualTo(int.Parse(reference.GetProperty("sample_rate").GetString()!)), context);
          Assert.That(stream.Channels, Is.EqualTo(reference.GetProperty("channels").GetInt32()), context);
        }
        var packets = MvContainer.ReadPackets(movie, stream.Index).Where(packet => !packet.Data.IsEmpty).ToArray();
        var expected = expectedPackets.Where(packet => packet.GetProperty("stream_index").GetInt32() == stream.Index).ToArray();
        // FFmpeg's mv_read_packet stops the whole file once one stream's directory runs out (it
        // returns EAGAIN without moving to the next stream), so in 12345.mv it hands out 60 of the
        // 225 pictures, as many as there are sound packets. Every directory entry is read here; the
        // ones FFmpeg does reach must agree.
        Assert.That(packets.Length, Is.EqualTo(stream.DeclaredFrameCount), context);
        Assert.That(packets.Length, Is.GreaterThanOrEqualTo(expected.Length), context);
        for (var i = 0; i < expected.Length; ++i) {
          var packet = packets[i];
          var entry = expected[i];
          var detail = $"{context}, packet {i}";
          Assert.That(packet.Data.Length, Is.EqualTo(int.Parse(entry.GetProperty("size").GetString()!)), detail);
          Assert.That("SHA256:" + Convert.ToHexString(SHA256.HashData(packet.Data.Span)),
            Is.EqualTo(entry.GetProperty("data_hash").GetString()).IgnoreCase, detail);
          if (entry.TryGetProperty("pts", out var pts))
            Assert.That(packet.PresentationTimestamp, Is.EqualTo(pts.GetInt64()), detail);
          if (entry.TryGetProperty("dts", out var dts))
            Assert.That(packet.DecodeTimestamp, Is.EqualTo(dts.GetInt64()), detail);
          Assert.That(packet.IsKeyFrame, Is.EqualTo(entry.GetProperty("flags").GetString()!.Contains('K')), detail);
        }
      }
      bytes[0] ^= 1;
      Assert.That(MvContainer.MatchesSignature(bytes), Is.False, name);
    }
  }

  private static JsonDocument _Probe(string path) {
    var executable = Environment.GetEnvironmentVariable("FFPROBE");
    var start = new ProcessStartInfo(string.IsNullOrWhiteSpace(executable) ? "ffprobe" : executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
    };
    foreach (var argument in new[] { "-v", "error", "-f", "mv", "-show_streams", "-show_packets", "-show_data_hash", "sha256", "-of", "json", path })
      start.ArgumentList.Add(argument);
    Process? launched = null;
    try {
      launched = Process.Start(start);
    } catch (System.ComponentModel.Win32Exception) {
      Assert.Inconclusive("ffprobe is unavailable; set FFPROBE or add it to PATH.");
    }
    using var process = launched ?? throw new InvalidOperationException("ffprobe did not start.");
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"ffprobe timed out on {path}.");
    }
    Task.WaitAll(output, error);
    Assert.That(process.ExitCode, Is.Zero, error.Result);
    return JsonDocument.Parse(output.Result);
  }

  private static bool _StartsWithMovi(string path) {
    using var file = File.OpenRead(path);
    Span<byte> magic = stackalloc byte[4];
    return file.Read(magic) == 4 && magic.SequenceEqual("MOVI"u8);
  }
}
