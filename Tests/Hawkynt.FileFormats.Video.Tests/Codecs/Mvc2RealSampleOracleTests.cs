using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares every packet in the public FATE MVC2 movie against FFmpeg's BGRA decode.</summary>
/// <remarks>
/// Until the native SGI Movie container is available, ffprobe supplies packet offsets and stream
/// metadata. The decoder reads the compressed bytes from the original sample, not a transcoded file.
/// Set MVC2_SAMPLE to the local copy of https://fate-suite.ffmpeg.org/mv/12345.mv.
/// </remarks>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class Mvc2RealSampleOracleTests {

  [Test]
  [Explicit("Needs the FATE MVC2 sample; set MVC2_SAMPLE to 12345.mv.")]
  public void EveryPictureMatchesFFmpeg() {
    var path = Environment.GetEnvironmentVariable("MVC2_SAMPLE");
    if (string.IsNullOrEmpty(path) || !File.Exists(path))
      Assert.Inconclusive("Set MVC2_SAMPLE to the path of FATE mv/12345.mv.");
    FFmpegOracle.RequireAvailable();

    using var metadata = _Probe(path!);
    var root = metadata.RootElement;
    var stream = root.GetProperty("streams")[0];
    Assert.That(stream.GetProperty("codec_name").GetString(), Is.EqualTo("mvc2"));
    var width = stream.GetProperty("width").GetInt32();
    var height = stream.GetProperty("height").GetInt32();
    var extra = stream.TryGetProperty("extradata", out var value)
      && value.GetString()!.Contains("426f 7474 6f6d 5570 00", StringComparison.OrdinalIgnoreCase)
      ? "BottomUp\0"u8.ToArray() : Array.Empty<byte>();
    var decoder = Mvc2VideoDecoder.Create(Mvc2VideoDecoderTests.Stream(width, height, extra));
    var bytes = File.ReadAllBytes(path!);
    var (decoded, detail, reference) = FFmpegOracle.TryDecodeUnscaled(path!, "bgra");
    Assert.That(decoded, Is.True, detail);

    var at = 0;
    var frames = 0;
    foreach (var packet in root.GetProperty("packets").EnumerateArray()) {
      var offset = int.Parse(packet.GetProperty("pos").GetString()!, CultureInfo.InvariantCulture);
      var length = int.Parse(packet.GetProperty("size").GetString()!, CultureInfo.InvariantCulture);
      if (length == 0)
        continue;
      Assert.That(offset, Is.InRange(0, bytes.Length));
      Assert.That(length, Is.InRange(1, bytes.Length - offset));
      Assert.That(decoder.TryDecode(new(0, bytes.AsMemory(offset, length)), out var frame), Is.True);
      Assert.That(frame.PixelData.Length, Is.LessThanOrEqualTo(reference.Length - at));
      Assert.That(frame.PixelData.AsSpan().SequenceEqual(reference.AsSpan(at, frame.PixelData.Length)), Is.True,
        $"MVC2 frame {frames} differs from FFmpeg");
      at += frame.PixelData.Length;
      ++frames;
    }
    Assert.That(frames, Is.GreaterThan(0));
    Assert.That(at, Is.EqualTo(reference.Length), "FFmpeg produced a different number of picture bytes.");
    TestContext.Out.WriteLine($"{frames} pictures identical to FFmpeg");
  }

  private static JsonDocument _Probe(string path) {
    var ffmpeg = FFmpegOracle.ExecutablePath!;
    var directory = Path.GetDirectoryName(ffmpeg);
    var probeName = "ffprobe" + Path.GetExtension(ffmpeg);
    var sibling = string.IsNullOrEmpty(directory) ? probeName : Path.Combine(directory, probeName);
    var probe = File.Exists(sibling) ? sibling : probeName;
    var info = new ProcessStartInfo(probe) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in new[] {
      "-v", "error", "-select_streams", "v:0", "-show_streams", "-show_packets", "-show_data",
      "-show_entries", "stream=codec_name,width,height,extradata:packet=pos,size", "-of", "json", path,
    })
      info.ArgumentList.Add(argument);

    try {
      using var process = Process.Start(info) ?? throw new InvalidOperationException("ffprobe could not start.");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        throw new TimeoutException("ffprobe did not finish within one minute.");
      }
      Assert.That(process.ExitCode, Is.Zero, stderr.Result);
      return JsonDocument.Parse(stdout.Result);
    } catch (System.ComponentModel.Win32Exception) {
      Assert.Inconclusive("ffprobe is required to locate the compressed sample packets.");
      throw;
    }
  }
}
