using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// Shared steps for comparing one codec's pictures with FFmpeg's: finding an opt-in sample, reading its
/// packets, letting FFmpeg decode a film to raw planes, and FFmpeg's <c>framecrc</c> checksum.
/// </summary>
internal static class CodecSampleOracle {

  /// <summary>The path of <paramref name="file"/> in the folder <paramref name="variable"/> names; inconclusive when either is missing.</summary>
  public static string Sample(string variable, string file) {
    var root = Environment.GetEnvironmentVariable(variable);
    var path = string.IsNullOrWhiteSpace(root) ? null : Path.Combine(root, file);
    if (path == null || !File.Exists(path))
      Assert.Inconclusive($"Put {file} in the folder {variable} names.");
    return path!;
  }

  /// <summary>The first video stream <paramref name="accepts"/> takes, and up to <paramref name="limit"/> of its packets.</summary>
  public static (MediaStreamInfo Stream, List<CodedPacket> Packets) Read(string path, Func<MediaStreamInfo, bool> accepts, int limit) {
    var bytes = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(bytes).First(s => s.Kind == MediaStreamKind.Video && accepts(s));
    var packets = VideoFormatRegistry.ReadPackets(bytes, stream.Index).Where(static p => p.Data.Length != 0).Take(limit).ToList();
    return (stream, packets);
  }

  /// <summary>
  /// Has FFmpeg decode <paramref name="path"/> to <paramref name="pixelFormat"/> and requires its pictures
  /// to be <paramref name="ours"/>, byte for byte; reports where the first difference lies. With
  /// <paramref name="uncropped"/> FFmpeg keeps the whole picture instead of cutting it to the film's
  /// QuickTime clean aperture, which a codec reader does not apply. With <paramref name="tolerateDiagnostics"/>
  /// FFmpeg may complain about what lies beyond the pictures compared, as it does about a cut-short film.
  /// </summary>
  public static void RequireFFmpegAgrees(string path, string pixelFormat, IReadOnlyList<byte[]> ours, bool withoutSimd = false, bool uncropped = false,
    bool tolerateDiagnostics = false) {
    FFmpegOracle.RequireAvailable();
    var (decoded, detail, theirs) = FFmpegOracle.TryDecodeUnscaled(path, pixelFormat, ours.Count, tolerateDiagnostics, withoutSimd, uncropped);
    Assert.That(decoded, Is.True, detail);
    var at = 0;
    for (var picture = 0; picture < ours.Count; ++picture) {
      var mine = ours[picture];
      Assert.That(theirs.Length, Is.GreaterThanOrEqualTo(at + mine.Length), $"FFmpeg produced fewer than {ours.Count} pictures");
      var first = 0;
      while (first < mine.Length && mine[first] == theirs[at + first])
        ++first;
      Assert.That(first, Is.EqualTo(mine.Length), $"picture {picture} differs from FFmpeg's at byte {first} of {mine.Length}");
      at += mine.Length;
    }
    Assert.That(theirs.Length, Is.EqualTo(at), "FFmpeg produced more picture bytes than the pictures decoded here");
    TestContext.Out.WriteLine($"{Path.GetFileName(path)}: {ours.Count} pictures identical to FFmpeg's ({pixelFormat})");
  }

  /// <summary>
  /// Skips a comparison when the installed FFmpeg is a release that still has a decoding bug this package
  /// follows upstream in fixing: <paramref name="lastAffected"/> is the newest release without the fix.
  /// A build from git, whose banner names no release, is taken to have it.
  /// </summary>
  public static void RequireFFmpegFix(int major, int minor, string lastAffected, string fix) {
    FFmpegOracle.RequireAvailable();
    var match = System.Text.RegularExpressions.Regex.Match(FFmpegOracle.Banner, @"version n?(\d+)\.(\d+)");
    if (!match.Success)
      return;
    var found = int.Parse(match.Groups[1].Value) * 1000 + int.Parse(match.Groups[2].Value);
    if (found <= major * 1000 + minor)
      Assert.Ignore($"{FFmpegOracle.Banner}: releases up to {lastAffected} predate FFmpeg's {fix}; point FFMPEG at a newer build.");
  }

  /// <summary>Writes a film to a temporary file, hands it to <paramref name="check"/>, and removes it.</summary>
  public static void WithFile(byte[] film, string extension, Action<string> check) {
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + extension);
    try {
      File.WriteAllBytes(path, film);
      check(path);
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>FFmpeg's <c>framecrc</c> checksum: Adler-32 started from zero.</summary>
  public static uint FrameCrc(ReadOnlySpan<byte> data) {
    uint a = 0, b = 0;
    foreach (var value in data) {
      a = (a + value) % 65521;
      b = (b + a) % 65521;
    }
    return (b << 16) | a;
  }

  /// <summary>A video stream description for tests.</summary>
  public static MediaStreamInfo Stream(int width, int height, string fourCc) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters(fourCc),
    Handler = CodecTag.FromCharacters(fourCc),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  /// <summary>A gradient with mild noise: smooth enough for lossy codecs, busy enough to exercise them.</summary>
  public static RawImage Gradient(int width, int height, int seed, bool alpha = false) {
    var random = new Random(seed);
    var pixels = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 4;
      pixels[at] = (byte)Math.Clamp(x * 255 / width + random.Next(-3, 4), 0, 255);
      pixels[at + 1] = (byte)Math.Clamp(y * 255 / height + random.Next(-3, 4), 0, 255);
      pixels[at + 2] = (byte)Math.Clamp(128 + (x - y) * 2 + random.Next(-3, 4), 0, 255);
      pixels[at + 3] = alpha ? (byte)(x < width / 2 ? Math.Min(40 + y * 3, 255) : 255) : (byte)255;
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = pixels };
  }

  /// <summary>Peak signal-to-noise ratio of two equally long byte arrays.</summary>
  public static double Psnr(byte[] a, byte[] b) {
    var mse = a.Zip(b, static (x, y) => (double)(x - y) * (x - y)).Average();
    return mse == 0 ? 99 : 10 * Math.Log10(255.0 * 255.0 / mse);
  }
}
