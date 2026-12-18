using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Swf;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Swf;

/// <summary>Every video stream of every film in a local SWF corpus against FFmpeg's decode of the same stream.</summary>
/// <remarks>
/// Pictures are compared in the decoder's own format, so no colour conversion stands between the two.
/// FFmpeg numbers the streams of a SWF in the order it meets their definitions; a stream here is paired
/// with FFmpeg's first not yet paired video stream of the same codec. YUV pictures and Screen Video must
/// be identical; pictures decoded to RGB from YUV codecs are held to <see cref="_MIN_PSNR"/> dB.
/// </remarks>
[TestFixture]
[Category("ExternalTool")]
[Category("Regression")]
public sealed class SwfRealSampleOracleTests {

  private const double _MIN_PSNR = 40;

  [Test]
  public void EveryVideoStreamMatchesFFmpeg() {
    var directory = Environment.GetEnvironmentVariable("SWF_SAMPLE_DIR");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set SWF_SAMPLE_DIR to the extracted FFmpeg SWF sample corpus.");
    FFmpegOracle.RequireAvailable();
    var files = Directory.GetFiles(directory!, "*.swf", SearchOption.AllDirectories).OrderBy(static f => f, StringComparer.Ordinal).ToArray();
    Assert.That(files, Is.Not.Empty);

    var failures = new List<string>();
    var compared = 0;
    foreach (var file in files) {
      var name = Path.GetRelativePath(directory!, file);
      var data = File.ReadAllBytes(file);
      if (VideoFormatRegistry.Detect(data) != VideoFormat.Swf) {
        failures.Add($"{name}: not detected as SWF");
        continue;
      }

      IReadOnlyList<MediaStreamInfo> streams;
      try {
        streams = SwfContainer.Streams(SwfContainer.FromBytes(data));
      } catch (Exception ex) {
        failures.Add($"{name}: refused ({ex.Message})");
        continue;
      }

      var theirs = _VideoStreams(file);
      foreach (var stream in streams.Where(static s => s.Kind == MediaStreamKind.Video)) {
        var codec = _FFmpegName(stream.Codec);
        var ordinal = Array.FindIndex(theirs, t => t == codec);
        if (ordinal < 0) {
          TestContext.Out.WriteLine($"{name} stream {stream.Index} ({stream.Codec}): FFmpeg exposes no {codec} stream");
          continue;
        }
        theirs[ordinal] = "";

        var line = _Compare(name, file, data, stream, ordinal, codec);
        TestContext.Out.WriteLine(line.Text);
        if (!line.Passed)
          failures.Add(line.Text);
        ++compared;
      }
    }

    Assert.That(compared, Is.GreaterThan(0), "No video sample was compared.");
    Assert.That(failures, Is.Empty, string.Join("\n", failures));
  }

  private static (bool Passed, string Text) _Compare(string name, string file, byte[] data, MediaStreamInfo stream, int ordinal, string codec) {
    var prefix = $"{name} stream {stream.Index} ({stream.Codec})";
    if (!VideoFormatRegistry.CanDecode(stream))
      return (false, $"{prefix}: no decoder here");

    List<RawImage> ours;
    try {
      ours = VideoFormatRegistry.DecodeFrames(data, stream.Index).Select(static f => f.Image).ToList();
    } catch (Exception ex) {
      return (false, $"{prefix}: decode refused ({ex.Message})");
    }
    if (ours.Count == 0)
      return (false, $"{prefix}: no pictures decoded here");

    // A YUV picture is compared in its own planes and must be identical. A picture that comes out
    // as RGB here (Spark, JPEG) is compared with FFmpeg's RGB, which went through a different chroma
    // upsampling and colour conversion, so it is held to a PSNR; Screen Video is RGB on both sides
    // and must be identical. JPEG3 alpha is premultiplied back, as FFmpeg leaves the colours.
    var native = ours[0].Format == PixelFormat.Yuv420P8;
    var exact = native || codec is "flashsv" or "flashsv2";
    var format = native ? "yuv420p" : "rgb24";
    var comparable = native ? ours.Select(static p => p.PixelData).ToList() : ours.Select(_PremultipliedRgb).ToList();
    var (decoded, detail, pictures) = _Decode(file, ordinal, format, ours[0].Width, ours[0].Height);
    if (!decoded)
      return (false, $"{prefix}: ffmpeg would not decode it: {detail}");

    var at = 0;
    var worst = 0;
    var lowest = double.PositiveInfinity;
    for (var i = 0; i < comparable.Count; ++i) {
      var picture = comparable[i];
      if (at + picture.Length > pictures.Length)
        return (false, $"{prefix}: {ours.Count} pictures here, ffmpeg's bytes end in picture {i} ({format})");
      var squares = 0.0;
      for (var j = 0; j < picture.Length; ++j) {
        var difference = picture[j] - pictures[at + j];
        worst = Math.Max(worst, Math.Abs(difference));
        squares += difference * difference;
      }
      var psnr = squares == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255 * picture.Length / squares);
      lowest = Math.Min(lowest, psnr);
      if (exact ? worst != 0 : psnr < _MIN_PSNR)
        return (false, $"{prefix}: picture {i} of {ours.Count} differs from ffmpeg's by up to {worst}, {psnr:0.0} dB ({format}, {ours[i].Width}x{ours[i].Height})");
      at += picture.Length;
    }

    var agreement = worst == 0 ? "identical to" : $"within {worst} ({lowest:0.0} dB or better) of";
    return at == pictures.Length
      ? (true, $"{prefix}: {ours.Count} pictures {agreement} ffmpeg's ({format})")
      : (false, $"{prefix}: {ours.Count} pictures match, ffmpeg has {(pictures.Length - at) / (double)comparable[0].Length:0.##} pictures more ({format})");
  }

  private static string _FFmpegName(CodecTag codec) {
    foreach (var (tag, name) in new[] { ("FLV1", "flv1"), ("FSV1", "flashsv"), ("FSV2", "flashsv2"), ("VP6F", "vp6f"), ("VP6A", "vp6a"), ("MJPG", "mjpeg") })
      if (codec == CodecTag.FromCharacters(tag))
        return name;
    return codec.ToString();
  }

  private static byte[] _PremultipliedRgb(RawImage picture) {
    if (picture.Format != PixelFormat.Rgba32)
      return picture.ToRgb24();
    var rgb = new byte[picture.Width * picture.Height * 3];
    for (var i = 0; i < picture.Width * picture.Height; ++i)
      for (var c = 0; c < 3; ++c)
        rgb[i * 3 + c] = (byte)((picture.PixelData[i * 4 + c] * picture.PixelData[i * 4 + 3] + 127) / 255);
    return rgb;
  }

  private static string[] _VideoStreams(string file) {
    var (_, output) = _Run(Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe"),
      "-v", "error", "-select_streams", "v", "-show_entries", "stream=codec_name", "-of", "csv=p=0", file);
    return System.Text.Encoding.UTF8.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
  }

  // Flash crops VP6 to the size DefineVideoStream states, which FFmpeg's SWF reader does not do.
  private static (bool Decoded, string Detail, byte[] Pictures) _Decode(string file, int ordinal, string format, int width, int height) {
    var (code, output, errors) = _RunWithErrors(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-flags", "+bitexact",
      "-i", file, "-map", $"0:v:{ordinal}", "-fps_mode", "passthrough", "-noautoscale", "-vf", $"crop={width}:{height}:0:0",
      "-c:v", "rawvideo", "-pix_fmt", format, "-f", "rawvideo", "-");
    return code == 0 && output.Length != 0 ? (true, errors, output) : (false, $"exit {code}: {errors}", []);
  }

  private static (int Code, byte[] Output) _Run(string executable, params string[] arguments) {
    var (code, output, _) = _RunWithErrors(executable, arguments);
    return (code, output);
  }

  private static (int Code, byte[] Output, string Errors) _RunWithErrors(string executable, params string[] arguments) {
    var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var errors = process.StandardError.ReadToEndAsync();
    using var output = new MemoryStream();
    process.StandardOutput.BaseStream.CopyTo(output);
    process.WaitForExit();
    return (process.ExitCode, output.ToArray(), errors.GetAwaiter().GetResult());
  }
}
