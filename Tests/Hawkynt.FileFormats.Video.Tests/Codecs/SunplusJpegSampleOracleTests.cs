using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
[Category("Conformance")]
public sealed class SunplusJpegSampleOracleTests {
  [Test]
  [Explicit("Set SP5X_SAMPLES to a directory with SP54 AVI files, including sp5x_problem.avi from samples.ffmpeg.org/V-codecs/SP5x.")]
  public void RealSp54PicturesAgreeWithFFmpegAtNativeSampling() {
    var directory = Environment.GetEnvironmentVariable("SP5X_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set SP5X_SAMPLES to a directory of Sunplus JPEG AVI samples.");
    FFmpegOracle.RequireAvailable();

    var paths = Directory.GetFiles(directory!, "*.avi", SearchOption.AllDirectories);
    Assert.That(paths, Is.Not.Empty);
    foreach (var path in paths) {
      var frames = VideoFormatRegistry.DecodeFrames(File.ReadAllBytes(path)).Select(f => f.Image).ToArray();
      Assert.That(frames, Is.Not.Empty, path);
      var first = frames[0];
      var width = first.Width;
      var height = first.Height;
      var frameBytes = checked(width * height + 2 * ((width + 1) / 2) * ((height + 1) / 2));
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames.Length, "yuvj420p", frameBytes);
      Assert.That(decoded, Is.True, detail);
      for (var i = 0; i < frames.Length; ++i) {
        Assert.That(frames[i].Format, Is.EqualTo(PixelFormat.Yuv420P8));
        Assert.That(frames[i].PixelData.Length, Is.EqualTo(frameBytes));
        var error = 0;
        for (var sample = 0; sample < frameBytes; ++sample)
          error = Math.Max(error, Math.Abs(frames[i].PixelData[sample] - pictures[i * frameBytes + sample]));
        // Different conforming integer IDCTs need not agree bit-exactly; measured at most 1 on both films.
        Assert.That(error, Is.LessThanOrEqualTo(1), $"{path}: native sample error in frame {i}");
      }
    }
  }
}
