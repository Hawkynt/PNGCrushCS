using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Dxa;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Dxa;

/// <summary>Independent comparisons against the public FFmpeg DXA corpus.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class DxaRealSampleOracleTests {

  [TestCase("MUSOSP1.dxa")]
  [TestCase("OUTMIN~1.dxa")]
  [TestCase("epic.dxa")]
  [TestCase("meetsquid.dxa")]
  public void CorpusPacketsPixelsAndRemuxMatchFFmpeg(string name) {
    var root = Environment.GetEnvironmentVariable("DXA_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set DXA_SAMPLES to the four files at https://samples.ffmpeg.org/game-formats/dxa/.");
    var path = Path.Combine(root!, name);
    Assert.That(File.Exists(path), Is.True, $"Missing corpus file {name}.");
    FFmpegOracle.RequireAvailable();

    var bytes = File.ReadAllBytes(path);
    var container = DxaContainer.FromBytes(bytes);
    var streams = DxaContainer.Streams(container);
    var video = streams[0];
    var packets = DxaContainer.ReadPackets(container).ToArray();
    var videoPackets = packets.Where(p => p.StreamIndex == 0).ToArray();
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Dxa));
    Assert.That(VideoFormatRegistry.AllFormats.Count(f => f.MatchesSignature?.Invoke(bytes) == true), Is.EqualTo(1));
    var changed = (byte[])bytes.Clone();
    changed[0] ^= 1;
    Assert.That(DxaContainer.MatchesSignature(changed), Is.Not.EqualTo(true));
    Assert.That(videoPackets.Length, Is.EqualTo(video.DeclaredFrameCount));

    var copy = VideoIO.Mux<DxaWriter>(streams, packets, DxaContainer.Metadata(container));
    Assert.That(copy, Is.EqualTo(bytes), $"{name}: packet-copy remux");
    var remuxPackets = DxaContainer.ReadPackets(DxaContainer.FromBytes(copy)).ToArray();
    Assert.That(remuxPackets.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
    Assert.That(remuxPackets.Select(p => (p.StreamIndex, p.PresentationTimestamp, p.DecodeTimestamp, p.IsKeyFrame)),
      Is.EqualTo(packets.Select(p => (p.StreamIndex, p.PresentationTimestamp, p.DecodeTimestamp, p.IsKeyFrame))));

    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("ffprobe is not beside ffmpeg.");
    using var probe = JsonDocument.Parse(_Run(ffprobe, "-v", "error", "-f", "dxa",
      "-show_streams", "-show_packets", "-show_data_hash", "SHA256",
      "-show_entries", "stream=codec_name,codec_type,width,height,time_base,r_frame_rate,sample_rate,channels:packet=stream_index,pts,dts,size,flags,data_hash",
      "-of", "json", path));
    var oracleStreams = probe.RootElement.GetProperty("streams").EnumerateArray().ToArray();
    Assert.That(oracleStreams.Length, Is.EqualTo(streams.Count));
    var oracleVideo = oracleStreams[0];
    Assert.That(oracleVideo.GetProperty("codec_name").GetString(), Is.EqualTo("dxa"));
    Assert.That(oracleVideo.GetProperty("width").GetInt32(), Is.EqualTo(video.Width));
    Assert.That(oracleVideo.GetProperty("height").GetInt32(), Is.EqualTo(video.Height));
    Assert.That(oracleVideo.GetProperty("time_base").GetString(), Is.EqualTo(video.TimeBase.ToString()));
    Assert.That(oracleVideo.GetProperty("r_frame_rate").GetString(), Is.EqualTo(video.FrameRate.ToString()));
    if (streams.Count == 2) {
      Assert.That(oracleStreams[1].GetProperty("codec_type").GetString(), Is.EqualTo("audio"));
      Assert.That(_Long(oracleStreams[1].GetProperty("sample_rate")), Is.EqualTo(streams[1].SampleRate));
      Assert.That(oracleStreams[1].GetProperty("channels").GetInt32(), Is.EqualTo(streams[1].Channels));
    }
    var oraclePackets = probe.RootElement.GetProperty("packets").EnumerateArray().ToArray();
    Assert.That(oraclePackets.Length, Is.EqualTo(packets.Length));
    for (var i = 0; i < packets.Length; ++i) {
      var expected = oraclePackets[i];
      var actual = packets[i];
      Assert.That(expected.GetProperty("stream_index").GetInt32(), Is.EqualTo(actual.StreamIndex), $"stream {i}");
      Assert.That(_Long(expected.GetProperty("size")), Is.EqualTo(actual.Data.Length), $"size {i}");
      Assert.That(expected.GetProperty("data_hash").GetString(),
        Is.EqualTo("SHA256:" + Convert.ToHexString(SHA256.HashData(actual.Data.Span))).IgnoreCase, $"payload {i}");
      if (actual.PresentationTimestamp is { } pts)
        Assert.That(_Long(expected.GetProperty("pts")), Is.EqualTo(pts), $"PTS {i}");
      if (actual.DecodeTimestamp is { } dts)
        Assert.That(_Long(expected.GetProperty("dts")), Is.EqualTo(dts), $"DTS {i}");
      // FFmpeg's DXA demuxer does not set video packet key flags. The managed flag is
      // conservative for random access: intra pixels without a palette still need prior state.
      if (actual.StreamIndex != 0)
        Assert.That(expected.GetProperty("flags").GetString()!.Contains('K'), Is.EqualTo(actual.IsKeyFrame), $"audio key {i}");
    }

    var frameBytes = checked(video.Width * video.Height * 3);
    var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, video.Width, video.Height,
      videoPackets.Length, "rgb24", frameBytes, "dxa");
    Assert.That(decoded, Is.True, output);
    var index = 0;
    foreach (var frame in VideoFormatRegistry.DecodeFrames(bytes)) {
      Assert.That(frame.Image.Width, Is.EqualTo(video.Width));
      Assert.That(frame.Image.Height, Is.EqualTo(video.Height));
      Assert.That(frame.Image.ToRgb24().AsSpan().SequenceEqual(pixels.AsSpan(index * frameBytes, frameBytes)),
        Is.True, $"{name}: RGB frame {index}");
      ++index;
    }
    Assert.That(index, Is.EqualTo(videoPackets.Length));

    // The WAVE envelope and encoded audio are already byte-identical. Also compare
    // independent PCM decode of the input and the packet-copy remux when audio exists.
    if (streams.Count == 2) {
      var directory = Directory.CreateTempSubdirectory("dxa-audio");
      try {
        var copyPath = Path.Combine(directory.FullName, "copy.dxa");
        File.WriteAllBytes(copyPath, copy);
        var originalPcm = Path.Combine(directory.FullName, "original.wav");
        var copyPcm = Path.Combine(directory.FullName, "copy.wav");
        _Run(FFmpegOracle.ExecutablePath!, "-v", "error", "-f", "dxa", "-i", path, "-map", "0:a:0", "-c:a", "pcm_s16le", originalPcm);
        _Run(FFmpegOracle.ExecutablePath!, "-v", "error", "-f", "dxa", "-i", copyPath, "-map", "0:a:0", "-c:a", "pcm_s16le", copyPcm);
        Assert.That(File.ReadAllBytes(copyPcm), Is.EqualTo(File.ReadAllBytes(originalPcm)));
      } finally {
        directory.Delete(recursive: true);
      }
    }

    // Cut inside the final coded frame where possible, then compare the complete video prefix.
    var last = videoPackets[^1];
    if (last.Data.Length > 4) {
      var cut = bytes[..^1];
      var truncated = DxaContainer.FromBytes(cut);
      using var walk = DxaContainer.ReadPackets(truncated, 0).GetEnumerator();
      for (var i = 0; i < videoPackets.Length - 1; ++i) {
        Assert.That(walk.MoveNext(), Is.True);
        Assert.That(walk.Current.Data.ToArray(), Is.EqualTo(videoPackets[i].Data.ToArray()));
      }
      Assert.Throws<InvalidDataException>(() => walk.MoveNext());
    }
  }

  private static long _Long(JsonElement element) => long.Parse(element.ToString(), CultureInfo.InvariantCulture);

  private static string _Run(string executable, params string[] arguments) {
    var info = new ProcessStartInfo(executable) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var arg in arguments)
      info.ArgumentList.Add(arg);
    using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {executable}.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"{executable} timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
    return stdout.GetAwaiter().GetResult();
  }
}
