using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats;

/// <summary>Opt-in verification against the public FFmpeg DVR-MS sample corpus.</summary>
[TestFixture]
public sealed class DvrMsRealSampleOracleTests {

  [Test]
  [Category("ExternalTool")]
  public void RecordingStreams_MatchFFmpegAndSurviveRemux() {
    var directory = Environment.GetEnvironmentVariable("DVR_MS_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set DVR_MS_SAMPLES to recordings from https://samples.ffmpeg.org/dvr_ms/.");
    FFmpegOracle.RequireAvailable();

    var files = Directory.GetFiles(directory!, "*.dvr-ms");
    Assert.That(files, Is.Not.Empty);
    var compared = 0;
    foreach (var file in files) {
      var bytes = File.ReadAllBytes(file);
      IReadOnlyList<MediaStreamInfo> streams;
      try {
        streams = VideoFormatRegistry.ReadStreams(bytes);
      } catch (NotSupportedException ex) when (ex.Message.Contains("DRM", StringComparison.OrdinalIgnoreCase)) {
        TestContext.Out.WriteLine($"{Path.GetFileName(file)}: {ex.Message}");
        continue;
      }

      var packets = VideoFormatRegistry.ReadPackets(bytes).ToArray();
      var videoOrdinal = 0;
      var audioOrdinal = 0;
      foreach (var stream in streams) {
        string? format = null;
        string? map = null;
        if (stream.Kind == MediaStreamKind.Video) {
          format = "mpeg2video";
          map = $"0:v:{videoOrdinal++}";
        } else if (stream.Kind == MediaStreamKind.Audio) {
          map = $"0:a:{audioOrdinal++}";
          format = stream.Codec.Value switch { 0x0050 => "mp2", 0x2000 => "ac3", _ => null };
        }

        if (format == null)
          continue;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var packet in packets.Where(p => p.StreamIndex == stream.Index))
          hash.AppendData(packet.Data.Span);
        Assert.That(hash.GetHashAndReset(), Is.EqualTo(_OracleHash(file, map!, format)),
          $"{Path.GetFileName(file)} stream {stream.Index}: elementary stream bytes");
        ++compared;
      }

      var remux = VideoFormatRegistry.Mux(VideoFormat.DvrMs, streams, packets, VideoFormatRegistry.ReadMetadata(bytes));
      var again = VideoFormatRegistry.ReadPackets(remux).ToArray();
      foreach (var stream in streams) {
        var before = packets.Where(p => p.StreamIndex == stream.Index).Select(_Fingerprint).ToArray();
        var after = again.Where(p => p.StreamIndex == stream.Index).Select(_Fingerprint).ToArray();
        Assert.That(after, Is.EqualTo(before), $"{Path.GetFileName(file)} stream {stream.Index}: native remux");
      }
    }

    Assert.That(compared, Is.GreaterThan(0), "No unprotected MPEG video or audio stream was compared.");
  }

  private static (long? Pts, bool Key, string Hash) _Fingerprint(CodedPacket packet)
    => (packet.PresentationTimestamp, packet.IsKeyFrame, Convert.ToHexString(SHA256.HashData(packet.Data.Span)));

  private static byte[] _OracleHash(string path, string map, string format) {
    var info = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in new[] {
      "-hide_banner", "-loglevel", "error", "-i", path, "-map", map, "-c", "copy", "-f", format, "pipe:1",
    })
      info.ArgumentList.Add(argument);

    using var process = Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    var hash = SHA256.HashData(process.StandardOutput.BaseStream);
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult());
    return hash;
  }
}
