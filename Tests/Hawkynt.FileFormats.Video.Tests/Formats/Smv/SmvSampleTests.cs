using System;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Smv;

[TestFixture]
public sealed class SmvSampleTests {

  [Test]
  [Category("Conformance")]
  public void PublicSamples_MatchFfmpegWithinRgbRoundingTolerance() {
    var directory = Environment.GetEnvironmentVariable("SMV_SAMPLES");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("Set SMV_SAMPLES to a directory of public SMV samples.");
    FFmpegOracle.RequireAvailable();
    var paths = Directory.GetFiles(directory!, "*.smv");
    Assert.That(paths, Is.Not.Empty);
    foreach (var path in paths) {
      var bytes = File.ReadAllBytes(path);
      var stream = VideoFormatRegistry.ReadStreams(bytes).Single(s => s.Kind == MediaStreamKind.Video);
      var count = checked((int)stream.DeclaredFrameCount!.Value);
      var group = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(stream.CodecPrivateData.Span);
      var (ok, detail, reference) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24", maxFrames: checked(count + group));
      Assert.That(ok, Is.True, detail);
      var frameBytes = checked(stream.Width * stream.Height * 3);
      Assert.That(reference.Length % frameBytes, Is.Zero, path);
      // FFmpeg can expose the padded pictures of the final coded JPEG; our count is the visible count.
      Assert.That(reference.Length / frameBytes, Is.InRange(count, checked(count + group - 1)), path);
      var ordinal = 0;
      foreach (var frame in VideoFormatRegistry.DecodeFrames(bytes)) {
        var rgb = frame.Image.ToRgb24();
        Assert.That(rgb.Length, Is.EqualTo(frameBytes));
        long error = 0;
        for (var i = 0; i < rgb.Length; ++i)
          error += Math.Abs(rgb[i] - reference[ordinal * frameBytes + i]);
        Assert.That((double)error / frameBytes, Is.LessThanOrEqualTo(8), $"{path}: frame {ordinal}, RGB mean absolute error");
        ++ordinal;
      }
      Assert.That(ordinal, Is.EqualTo(count), path);
    }
  }
}
