using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Nuv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Nuv;

[TestFixture]
[Category("ExternalTool")]
public sealed class NuvExternalOracleTests {

  [Test]
  public void PcmMuxedSamplesAreReadBitExactlyByFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var pcm = new byte[128];
    for (var i = 0; i < pcm.Length; ++i)
      pcm[i] = (byte)(i * 13);
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("RAWA"),
      SampleRate = 44100, BitsPerSample = 16, Channels = 2, TimeBase = new Rational(1, 1000),
    };
    var scratch = Directory.CreateTempSubdirectory("nuv-pcm");
    try {
      var source = Path.Combine(scratch.FullName, "audio.nuv");
      var destination = Path.Combine(scratch.FullName, "audio.pcm");
      File.WriteAllBytes(source, VideoIO.Mux<NuvWriter>([stream], [new CodedPacket(0, pcm, 0, 0, IsKeyFrame: true)]));
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-f", "nuv", "-i", source,
        "-map", "0:a:0", "-c:a", "pcm_s16le", "-f", "s16le", destination);
      Assert.That(File.ReadAllBytes(destination), Is.EqualTo(pcm));
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  /// <summary>
  /// Opt-in real recordings from samples.ffmpeg.org/nuv/. Disable codec parsers so the
  /// comparison is against the demuxer's original packet boundaries, not reassembled MP3 frames.
  /// FFmpeg does not expose NUV text tracks; those are checked by our packet-copy round trip.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void EveryRealRecordingMatchesFFprobeAndRoundTrips() {
    var directory = Environment.GetEnvironmentVariable("NUV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set NUV_SAMPLES to a directory of real NuppelVideo/MythTV recordings.");
    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("ffprobe is not beside FFmpeg.");
    var files = Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(static path => Path.GetExtension(path).Equals(".nuv", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var file in files) {
      TestContext.Out.WriteLine(file);
      var container = NuvContainer.FromFile(new(file));
      var streams = NuvContainer.Streams(container);
      var packets = NuvContainer.ReadPackets(container).ToArray();
      using var probe = JsonDocument.Parse(_Run(ffprobe, "-v", "error", "-f", "nuv", "-fflags", "+noparse+nofillin",
        "-show_streams", "-show_packets", "-show_data_hash", "sha256", "-of", "json", file));
      var reported = probe.RootElement.GetProperty("streams").EnumerateArray().ToArray();
      var media = streams.Where(static stream => stream.Kind is MediaStreamKind.Video or MediaStreamKind.Audio).ToArray();
      Assert.That(reported, Has.Length.EqualTo(media.Length), file);
      foreach (var stream in media) {
        var theirs = reported.Single(s => s.GetProperty("index").GetInt32() == stream.Index);
        Assert.That(theirs.GetProperty("time_base").GetString(), Is.EqualTo("1/1000"), file);
        if (stream.Kind == MediaStreamKind.Video) {
          Assert.That(theirs.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width), file);
          Assert.That(theirs.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height), file);
          var rate = theirs.GetProperty("avg_frame_rate").GetString()!.Split('/');
          var numerator = double.Parse(rate[0], CultureInfo.InvariantCulture);
          var denominator = double.Parse(rate[1], CultureInfo.InvariantCulture);
          if (denominator != 0 && stream.FrameRate.IsKnown)
            Assert.That(stream.FrameRate.ToDouble(), Is.EqualTo(numerator / denominator).Within(0.001), file);
          if (stream.CodecId == "nuv")
            Assert.That(theirs.GetProperty("codec_name").GetString(), Is.EqualTo("nuv"), file);
        } else {
          Assert.That(int.Parse(theirs.GetProperty("sample_rate").GetString()!, CultureInfo.InvariantCulture), Is.EqualTo(stream.SampleRate), file);
          Assert.That(theirs.GetProperty("channels").GetInt32(), Is.EqualTo(stream.Channels), file);
        }
      }

      var ours = packets.Where(p => streams[p.StreamIndex].Kind is MediaStreamKind.Video or MediaStreamKind.Audio).ToArray();
      var expected = probe.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      Assert.That(ours, Has.Length.EqualTo(expected.Length), file);
      for (var i = 0; i < ours.Length; ++i) {
        var packet = ours[i];
        var reference = expected[i];
        var message = $"{file}: packet {i}";
        Assert.That(packet.StreamIndex, Is.EqualTo(reference.GetProperty("stream_index").GetInt32()), message);
        Assert.That(packet.Data.Length, Is.EqualTo(int.Parse(reference.GetProperty("size").GetString()!, CultureInfo.InvariantCulture)), message);
        if (reference.TryGetProperty("pts", out var pts))
          Assert.That(packet.PresentationTimestamp, Is.EqualTo(pts.GetInt64()), message);
        if (reference.TryGetProperty("dts", out var dts))
          Assert.That(packet.DecodeTimestamp, Is.EqualTo(dts.GetInt64()), message);
        var hash = "SHA256:" + Convert.ToHexString(SHA256.HashData(packet.Data.Span)).ToLowerInvariant();
        Assert.That(hash, Is.EqualTo(reference.GetProperty("data_hash").GetString()).IgnoreCase, message);
        // FFmpeg exposes the wire key bit, while the managed decoder may need to replay quantizers.
        var wireKey = streams[packet.StreamIndex].Kind == MediaStreamKind.Audio
          || (streams[packet.StreamIndex].CodecId == "nuv" ? packet.Data.Span[2] == 0 : packet.ContainerPrivateData.Span[2] == 0);
        Assert.That(wireKey, Is.EqualTo(reference.GetProperty("flags").GetString()!.Contains('K')), message);
      }

      var copy = NuvContainer.FromBytes(VideoIO.Mux<NuvWriter>(streams, packets));
      var copied = NuvContainer.ReadPackets(copy).ToArray();
      Assert.That(copied, Has.Length.EqualTo(packets.Length), file);
      for (var i = 0; i < packets.Length; ++i) {
        Assert.That(copied[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()), $"{file}: copied packet {i}");
        Assert.That(copied[i].StreamIndex, Is.EqualTo(packets[i].StreamIndex));
        Assert.That(copied[i].PresentationTimestamp, Is.EqualTo(packets[i].PresentationTimestamp));
        Assert.That(copied[i].IsKeyFrame, Is.EqualTo(packets[i].IsKeyFrame));
      }
    }
  }

  private static string _Run(string executable, params string[] arguments) {
    var info = new ProcessStartInfo(executable) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in arguments)
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not launch {executable}.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120000)) {
      process.Kill(entireProcessTree: true);
      throw new TimeoutException($"{executable} timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
    return stdout.GetAwaiter().GetResult();
  }
}
