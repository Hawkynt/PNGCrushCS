using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compare every displayed RGB sample from the real Cyberia corpus after native container integration.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class C93RealSampleOracleTests {
  [Test]
  [Explicit("Point C93_SAMPLES at the FFmpeg cyberia-c93 sample directory; requires native container #1293.")]
  public void EveryPictureMatchesFFmpeg() {
    var directory = Environment.GetEnvironmentVariable("C93_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set C93_SAMPLES to a directory of real .c93 files.");
    FFmpegOracle.RequireAvailable();
    var films = Directory.GetFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(path => string.Equals(Path.GetExtension(path), ".c93", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(films, Is.Not.Empty);
    foreach (var film in films) {
      var expected = new List<byte>();
      var count = 0;
      foreach (var frame in VideoFormatRegistry.DecodeFrames(File.ReadAllBytes(film))) {
        expected.AddRange(frame.Image.ToRgb24());
        ++count;
      }
      Assert.That(count, Is.GreaterThan(0), film);
      var (decoded, detail, actual) = FFmpegOracle.TryDecodePictures(film, 320, 192, count, "c93");
      Assert.That(decoded, Is.True, detail);
      Assert.That(actual, Is.EqualTo(expected.ToArray()), film);
    }
  }
}
