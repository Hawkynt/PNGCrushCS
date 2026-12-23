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
    var failures = new List<string>();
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
      var theirStreams = _CodecNames(file);
      var truncated = _IsTruncated(bytes);
      foreach (var stream in streams) {
        var (format, codecs) = stream.Kind switch {
          MediaStreamKind.Video => ("mpeg2video", new[] { "mpeg1video", "mpeg2video" }),
          MediaStreamKind.Audio when stream.Codec.Value == 0x0050 => ("mp2", ["mp2", "mp3"]),
          MediaStreamKind.Audio when stream.Codec.Value == 0x2000 => ("ac3", ["ac3"]),
          _ => (null, []),
        };
        if (format == null)
          continue;

        // FFmpeg numbers every stream, an attached cover picture included; pair by codec, in order.
        var index = Array.FindIndex(theirStreams, codecs.Contains);
        if (index < 0) {
          failures.Add($"{Path.GetFileName(file)} stream {stream.Index} ({format}): FFmpeg has no such stream");
          continue;
        }
        theirStreams[index] = "";

        var ours = packets.Where(p => p.StreamIndex == stream.Index).SelectMany(static p => p.Data.ToArray()).ToArray();
        var theirs = _OracleBytes(file, $"0:{index}", format);
        var first = ours.AsSpan().CommonPrefixLength(theirs);
        var identical = first == ours.Length && first == theirs.Length;
        // A recording cut short ends inside a media object: FFmpeg hands out the part it has, this
        // reader stops after the last complete one.
        var cutShort = truncated && first == ours.Length && theirs.Length > ours.Length;
        var line = $"{Path.GetFileName(file)} stream {stream.Index} ({format}): {ours.Length} bytes here, {theirs.Length} from ffmpeg"
                   + (identical ? ", identical" : cutShort ? ", identical up to the incomplete last object of the truncated file" : $", first difference at {first}");
        TestContext.Out.WriteLine(line);
        if (!identical && !cutShort)
          failures.Add(line);
        ++compared;
      }

      var remux = VideoFormatRegistry.Mux(VideoFormat.DvrMs, streams, packets, VideoFormatRegistry.ReadMetadata(bytes));
      var again = VideoFormatRegistry.ReadPackets(remux).ToArray();
      foreach (var stream in streams) {
        var before = packets.Where(p => p.StreamIndex == stream.Index).Select(_Fingerprint).ToArray();
        var after = again.Where(p => p.StreamIndex == stream.Index).Select(_Fingerprint).ToArray();
        if (!after.SequenceEqual(before))
          failures.Add($"{Path.GetFileName(file)} stream {stream.Index}: native remux changed {Enumerable.Range(0, Math.Min(before.Length, after.Length)).Count(i => before[i] != after[i]) + Math.Abs(before.Length - after.Length)} of {before.Length} packets");
      }
    }

    Assert.That(compared, Is.GreaterThan(0), "No unprotected MPEG video or audio stream was compared.");
    Assert.That(failures, Is.Empty, string.Join("\n", failures));
  }

  private static (long? Pts, bool Key, string Hash) _Fingerprint(CodedPacket packet)
    => (packet.PresentationTimestamp, packet.IsKeyFrame, Convert.ToHexString(SHA256.HashData(packet.Data.Span)));

  private static string[] _CodecNames(string path) {
    var info = new ProcessStartInfo(Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe")) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in new[] { "-v", "quiet", "-show_entries", "stream=codec_name", "-of", "csv=p=0", path })
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return output.TrimEnd().Split('\n').Select(static l => l.Trim()).ToArray();
  }

  // Cut short when the File Properties object or the Data object states more bytes than the file
  // holds; one of the corpus cuts was trimmed to 50 MiB with only its file size patched.
  private static bool _IsTruncated(byte[] file) {
    var head = file.AsSpan(0, Math.Min(file.Length, 1 << 20));
    var properties = head.IndexOf(Convert.FromHexString("A1DCAB8C47A9CF118EE400C00C205365"));
    if (properties >= 0 && properties + 48 <= file.Length
        && System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(file.AsSpan(properties + 40)) > file.Length)
      return true;
    var data = head.IndexOf(Convert.FromHexString("3626B2758E66CF11A6D900AA0062CE6C"));
    return data >= 0 && data + 24 <= file.Length
           && data + System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(file.AsSpan(data + 16)) > file.Length;
  }

  private static byte[] _OracleBytes(string path, string map, string format) {
    var info = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in new[] {
      "-hide_banner", "-loglevel", "error", "-i", path, "-map", map, "-c", "copy", "-copyinkf", "-f", format, "pipe:1",
    })
      info.ArgumentList.Add(argument);

    using var process = Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    using var output = new MemoryStream();
    process.StandardOutput.BaseStream.CopyTo(output);
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult());
    return output.ToArray();
  }
}
