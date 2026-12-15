using System;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cfdf;

/// <summary>Compare complete CFDF films against a separately built Librempeg executable.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class CfdfRealSampleOracleTests {

  [Test]
  [Explicit("Set CFDF_SAMPLES to a directory of original movie files and FFMPEG to Librempeg's ffmpeg.")]
  public void EveryMoviePictureMatchesLibrempeg() {
    var root = Environment.GetEnvironmentVariable("CFDF_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set CFDF_SAMPLES to a directory of original CFDF movie files.");
    FFmpegOracle.RequireAvailable();
    var files = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(path => Path.GetExtension(path).Equals(".mov", StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(path).Equals(".move", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var data = File.ReadAllBytes(path);
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Cfdf), path);
      var stream = VideoFormatRegistry.ReadStreams(data).Single(s => s.Kind == MediaStreamKind.Video);
      var count = VideoFormatRegistry.ReadPackets(data, stream.Index).Count();
      Assert.That(count, Is.GreaterThan(0), path);
      Assert.That((long)stream.Width * stream.Height * 3 * count, Is.LessThanOrEqualTo(1_000_000_000L),
        "Use clips small enough for a bounded oracle comparison.");
      var (decoded, detail, expected) = FFmpegOracle.TryDecodePictures(path, stream.Width, stream.Height, count,
        stream.CodecId == "cfdf_d5_video" ? "cfdf_d5" : "cfdf");
      Assert.That(decoded, Is.True, $"{path}: {detail}");
      var frameBytes = checked(stream.Width * stream.Height * 3);
      var index = 0;
      foreach (var frame in VideoFormatRegistry.DecodeFrames(data, stream.Index)) {
        Assert.That(index, Is.LessThan(count), path);
        Assert.That(frame.Image.ToRgb24().AsSpan().SequenceEqual(expected.AsSpan(index * frameBytes, frameBytes)),
          Is.True, $"{path}: picture {index}");
        ++index;
      }
      Assert.That(index, Is.EqualTo(count), path);
      Array.Clear(data, 0, 16);
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Unknown), $"{path}: damaged signature");
    }
  }
}
