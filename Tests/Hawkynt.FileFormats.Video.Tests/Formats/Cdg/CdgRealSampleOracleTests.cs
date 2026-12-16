using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Cdg;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cdg;

[TestFixture]
public sealed class CdgRealSampleOracleTests {

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void EverySampleMatchesFFprobeAndRemuxesByteForByte() {
    var directory = Environment.GetEnvironmentVariable("CDG_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set CDG_SAMPLES to the CD+G files from https://samples.ffmpeg.org/karaoke/.");

    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("No ffprobe beside ffmpeg.");

    var files = Directory.GetFiles(directory!, "*.cdg");
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var data = File.ReadAllBytes(path);
      var container = CdgContainer.FromBytes(data);
      var streams = CdgContainer.Streams(container);
      var stream = streams.Single();
      var completeLength = data.Length / 24 * 24;
      var packets = CdgContainer.ReadPackets(container).Take(completeLength / 24).ToArray();
      Assert.That(CdgContainer.MatchesSignature(data), Is.True, path);
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Cdg), path);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.EqualTo(VideoFormat.Cdg), path);
      var mutated = (byte[])data.Clone();
      mutated[0] ^= 1;
      Assert.That(CdgContainer.MatchesSignature(mutated), Is.Not.True, path);

      var info = new ProcessStartInfo(ffprobe) {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
      };
      foreach (var arg in new[] {
        "-v", "error", "-f", "cdg", "-show_streams", "-show_packets", "-show_data_hash", "sha256", "-of", "json", path,
      })
        info.ArgumentList.Add(arg);
      using var process = Process.Start(info)!;
      var output = process.StandardOutput.ReadToEndAsync();
      var errors = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("ffprobe timed out.");
      }

      Assert.That(process.ExitCode, Is.Zero, errors.Result);
      using var json = JsonDocument.Parse(output.Result);
      var expectedStream = json.RootElement.GetProperty("streams").EnumerateArray().Single();
      var expectedPackets = json.RootElement.GetProperty("packets");
      Assert.Multiple(() => {
        Assert.That(expectedStream.GetProperty("codec_name").GetString(), Is.EqualTo(stream.CodecId), path);
        Assert.That(expectedStream.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width), path);
        Assert.That(expectedStream.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height), path);
        Assert.That(expectedStream.GetProperty("time_base").GetString(), Is.EqualTo(stream.TimeBase.ToString()), path);
        Assert.That(expectedStream.GetProperty("duration_ts").GetInt64(), Is.EqualTo(packets.Length), path);
        // FFmpeg can return the incomplete final packet; this reader reports truncation instead.
        Assert.That(expectedPackets.GetArrayLength(), Is.EqualTo(packets.Length + (data.Length == completeLength ? 0 : 1)), path);
      });

      for (var i = 0; i < packets.Length; ++i) {
        var actual = packets[i];
        var expected = expectedPackets[i];
        var context = $"{Path.GetFileName(path)}, packet {i}";
        Assert.Multiple(() => {
          Assert.That(actual.StreamIndex, Is.EqualTo(expected.GetProperty("stream_index").GetInt32()), context);
          Assert.That(actual.Data.Length, Is.EqualTo(int.Parse(expected.GetProperty("size").GetString()!, CultureInfo.InvariantCulture)), context);
          Assert.That(actual.PresentationTimestamp, Is.EqualTo(expected.GetProperty("pts").GetInt64()), context);
          Assert.That(actual.DecodeTimestamp, Is.EqualTo(expected.GetProperty("dts").GetInt64()), context);
          Assert.That(actual.IsKeyFrame, Is.EqualTo(expected.GetProperty("flags").GetString()!.Contains('K')), context);
          Assert.That("SHA256:" + Convert.ToHexString(SHA256.HashData(actual.Data.Span)),
            Is.EqualTo(expected.GetProperty("data_hash").GetString()).IgnoreCase, context);
        });
      }

      if (completeLength != data.Length)
        Assert.Throws<InvalidDataException>(() => CdgContainer.ReadPackets(container).ToArray(), path);
      var remuxed = VideoIO.Mux<CdgWriter>(streams, packets, CdgContainer.Metadata(container));
      Assert.That(remuxed, Is.EqualTo(data[..completeLength]), path);
    }
  }

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void EverySampleMatchesFFmpegRgbFrameHashes() {
    var directory = Environment.GetEnvironmentVariable("CDG_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set CDG_SAMPLES to the CD+G files from the FFmpeg karaoke corpus.");
    FFmpegOracle.RequireAvailable();

    var files = Directory.GetFiles(directory!, "*.cdg");
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var data = File.ReadAllBytes(path);
      var complete = data.Length / 24 * 24;
      // Do not hand FFmpeg the partial tail that the managed demuxer explicitly refuses.
      var source = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".cdg");
      var hashes = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".framemd5");
      try {
        File.WriteAllBytes(source, data[..complete]);
        var info = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
          UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in new[] {
          "-hide_banner", "-loglevel", "error", "-f", "cdg", "-i", source,
          "-map", "0:v:0", "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "framemd5", hashes,
        })
          info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(300000)) {
          process.Kill(entireProcessTree: true);
          Assert.Fail("FFmpeg frame hash comparison timed out.");
        }
        Assert.That(process.ExitCode, Is.Zero, errors.Result);
        _ = output.Result;

        using var reference = File.ReadLines(hashes).Where(l => !l.StartsWith('#') && !string.IsNullOrWhiteSpace(l)).GetEnumerator();
        var container = CdgContainer.FromBytes(data);
        var decoder = FileFormat.Codecs.CdgVideoDecoder.Create(CdgContainer.Streams(container).Single());
        var count = 0;
        foreach (var packet in CdgContainer.ReadPackets(container).Take(complete / 24)) {
          if (!decoder.TryDecode(packet, out var frame))
            continue;
          Assert.That(reference.MoveNext(), Is.True, $"{path}: managed decoder produced extra frame {count}.");
          var fields = reference.Current.Split(',', StringSplitOptions.TrimEntries);
          Assert.That(fields.Length, Is.GreaterThanOrEqualTo(6));
          Assert.That(frame.Width, Is.EqualTo(300));
          Assert.That(frame.Height, Is.EqualTo(216));
          Assert.That(Convert.ToHexString(MD5.HashData(frame.ToRgb24())), Is.EqualTo(fields[5]).IgnoreCase, $"{path}, frame {count}, packet {packet.PresentationTimestamp}");
          ++count;
        }
        Assert.That(reference.MoveNext(), Is.False, $"{path}: FFmpeg produced more than {count} frames.");
        Assert.That(count, Is.GreaterThan(0), path);
      } finally {
        File.Delete(source);
        File.Delete(hashes);
      }
    }
  }

}
