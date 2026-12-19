using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Snow.Tests;

/// <summary>
/// Snow measured against FFmpeg live: streams FFmpeg's encoder writes now, with option sets the
/// committed fixtures do not hold, and streams this encoder writes with header values FFmpeg's
/// encoder never chooses.
/// </summary>
[TestFixture]
public sealed class SnowOracleTests {

  /// <summary>FFmpeg encodes a moving synthetic clip; every frame we decode must be FFmpeg's decode of it.</summary>
  [TestCase("97x61", "yuv420p", "-qscale 4 -flags +qpel -motion_est iter")]
  [TestCase("96x64", "yuv420p", "-qscale .001 -pred 1 -flags +mv4")]
  [TestCase("96x64", "yuv420p", "-qscale 3 -pred 1 -flags +qpel+mv4 -motion_est iter -refs 4 -g 5")]
  [TestCase("64x64", "yuv444p", "-qscale .001 -pred 1 -flags +qpel+mv4 -refs 2")]
  [TestCase("80x48", "yuv410p", "-qscale 2 -flags +mv4 -refs 3")]
  [TestCase("64x48", "gray", "-qscale 6 -flags +qpel+mv4 -motion_est iter -refs 8")]
  [TestCase("24x24", "yuv420p", "-b:v 100k")]
  [Category("ExternalTool")]
  public void FFmpegsSnowDecodesHereAsInFFmpeg(string size, string pixelFormat, string options) {
    FFmpegOracle.RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("snow-ffmpeg");
    try {
      var avi = Path.Combine(directory.FullName, "clip.avi");
      _Run([
        "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi",
        "-i", $"testsrc2=size={size}:rate=25,rotate=a=t*0.6:c=black", "-frames:v", "8",
        "-pix_fmt", pixelFormat, "-c:v", "snow", .. options.Split(' '), avi,
      ]);
      _CompareWithFFmpeg(avi, pixelFormat);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>
  /// Header values only this encoder chooses — another interpolation filter, the plain diagonal
  /// blend, a context reset every frame, fewer decompositions, quantised 5/3 — decode in FFmpeg as here.
  /// </summary>
  [TestCase(PixelFormat.Yuv420P8, "yuv420p", "filter4")]
  [TestCase(PixelFormat.Yuv420P8, "yuv420p", "filter2")]
  [TestCase(PixelFormat.Yuv444P8, "yuv444p", "filter6-plain-diagonal")]
  [TestCase(PixelFormat.Yuv410P8, "yuv410p", "reset")]
  [TestCase(PixelFormat.Gray8, "gray", "two-levels")]
  [TestCase(PixelFormat.Yuv420P8, "yuv420p", "lossy-53")]
  [TestCase(PixelFormat.Yuv420P8, "yuv420p", "keyframes-only")]
  [Category("ExternalTool")]
  public void RareHeaderChoicesDecodeInFFmpegAsHere(PixelFormat format, string pixelFormat, string choice) {
    FFmpegOracle.RequireAvailable();
    var options = choice switch {
      "filter4" => new SnowEncoderOptions { Lossless = false, MotionFilter = [-6] },
      "filter2" => new SnowEncoderOptions { Lossless = false, MotionFilter = [] },
      "filter6-plain-diagonal" => new SnowEncoderOptions { MotionFilter = [3, -14], DiagonalMotion = false },
      "reset" => new SnowEncoderOptions { Lossless = false, AlwaysReset = true },
      "two-levels" => new SnowEncoderOptions { Lossless = false, MaxDecompositions = 2 },
      "lossy-53" => new SnowEncoderOptions { Lossless = false, Wavelet97 = false, Quality = 5 },
      _ => new SnowEncoderOptions { Lossless = false, KeyFrameInterval = 1 },
    };
    const int width = 70, height = 46;
    var encoder = SnowVideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = SnowVideoEncoder.Codec,
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    }, format, options with { KeyFrameInterval = options.KeyFrameInterval == 1 ? 1 : 4 });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 6; ++i) {
      Assert.That(encoder.TryEncode(SnowTestPictures.Moving(width, height, format, i), i, out var packet), Is.True);
      packets.Add(packet);
    }

    var directory = Directory.CreateTempSubdirectory("snow-rare");
    try {
      var avi = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(avi, VideoIO.Mux<FileFormat.Avi.AviWriter>([encoder.DescribeStream()], packets));
      _CompareWithFFmpeg(avi, pixelFormat);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>
  /// Real Snow films, opt-in: <c>SNOW_SAMPLES</c> names a folder of them. Those FFmpeg decodes must
  /// decode here identically; those it refuses (the 2005 bitstream revision) must be refused here too.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  public void RealSnowFilmsDecodeOrAreRefusedAsInFFmpeg() {
    var folder = Environment.GetEnvironmentVariable("SNOW_SAMPLES");
    if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
      Assert.Inconclusive("Set SNOW_SAMPLES to a folder of real Snow films.");
    FFmpegOracle.RequireAvailable();

    var seen = 0;
    foreach (var film in Directory.GetFiles(folder!).Order(StringComparer.Ordinal)) {
      byte[] data = File.ReadAllBytes(film);
      MediaStreamInfo? stream;
      try {
        stream = VideoFormatRegistry.ReadStreams(data).FirstOrDefault(SnowVideoDecoder.Accepts);
      } catch (Exception) {
        continue;
      }

      if (stream == null)
        continue;
      ++seen;
      var format = _FFmpegFormatOf(film);
      var (decoded, output, _) = FFmpegOracle.TryDecodeUnscaled(film, format ?? "yuv420p");
      if (decoded) {
        _CompareWithFFmpeg(film, format!);
        continue;
      }

      var decoder = SnowVideoDecoder.Create(stream);
      Assert.That(
        () => {
          foreach (var packet in VideoFormatRegistry.ReadPackets(data).Where(p => p.StreamIndex == stream.Index))
            decoder.TryDecode(packet, out _);
        },
        Throws.InstanceOf<InvalidDataException>().Or.InstanceOf<NotSupportedException>(),
        $"{Path.GetFileName(film)}: FFmpeg refuses it ({output}), so must this decoder");
    }

    if (seen == 0)
      Assert.Inconclusive("No Snow films in SNOW_SAMPLES.");
  }

  private static void _CompareWithFFmpeg(string path, string pixelFormat) {
    var (decoded, output, theirs) = FFmpegOracle.TryDecodeUnscaled(path, pixelFormat);
    Assert.That(decoded, Is.True, output);

    var data = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(data).Single(static s => s.Kind == MediaStreamKind.Video);
    var decoder = SnowVideoDecoder.Create(stream);
    var ours = new List<byte>();
    foreach (var packet in VideoFormatRegistry.ReadPackets(data).Where(p => p.StreamIndex == stream.Index))
      if (decoder.TryDecode(packet, out var picture))
        ours.AddRange(picture.PixelData);

    Assert.That(ours.Count, Is.EqualTo(theirs.Length), "decoded bytes");
    var at = 0;
    while (at < theirs.Length && ours[at] == theirs[at])
      ++at;
    Assert.That(at, Is.EqualTo(theirs.Length), "the first byte at which this decode differs from FFmpeg's");
  }

  private static string? _FFmpegFormatOf(string path) {
    var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(probe))
      return null;
    var start = new ProcessStartInfo(probe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in new[] { "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=pix_fmt", "-of", "csv=p=0", path })
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var text = process.StandardOutput.ReadToEnd().Trim();
    process.WaitForExit(30_000);
    return text.Length == 0 ? null : text;
  }

  private static void _Run(string[] arguments) {
    var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    process.StandardOutput.ReadToEnd();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("FFmpeg timed out encoding Snow.");
    }

    if (process.ExitCode != 0 && error.Result.Contains("Unknown encoder", StringComparison.Ordinal))
      Assert.Inconclusive("This FFmpeg build has no Snow encoder.");
    Assert.That(process.ExitCode, Is.Zero, error.Result);
  }
}
