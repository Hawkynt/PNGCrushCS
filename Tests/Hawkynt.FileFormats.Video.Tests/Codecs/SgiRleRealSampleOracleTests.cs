using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
[Category("Conformance")]
public sealed class SgiRleRealSampleOracleTests {
  [TestCase("mag.qt")]
  [TestCase("teapot.qt")]
  [Explicit("Set SGIRLE_SAMPLES to the directory of SGI RLE clips from samples.ffmpeg.org/V-codecs/rle1/.")]
  public void EveryPictureMatchesNativeBgr8(string name) {
    var directory = Environment.GetEnvironmentVariable("SGIRLE_SAMPLES");
    if (string.IsNullOrEmpty(directory))
      Assert.Inconclusive("Set SGIRLE_SAMPLES to the sample directory.");
    FFmpegOracle.RequireAvailable();
    var path = Path.Combine(directory!, name);
    Assert.That(File.Exists(path), Is.True, path);
    var frames = VideoFormatRegistry.DecodeFrames(new FileInfo(path)).Select(f => f.Image).ToArray();
    Assert.That(frames, Is.Not.Empty);
    var (decoded, detail, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "bgr8");
    Assert.That(decoded, Is.True, detail);
    Assert.That(pictures, Is.EqualTo(frames.SelectMany(f => f.PixelData).ToArray()));
  }
}
